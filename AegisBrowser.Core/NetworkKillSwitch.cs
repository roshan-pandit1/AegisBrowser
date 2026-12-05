namespace AegisBrowser.Core;

public enum KillSwitchState
{
    Unarmed, Preparing, Armed, Connecting, Connected, Degraded, Blocked,
    Recovering, ShuttingDown, EnforcementFailed
}

public enum EnforcementApplyOutcome { Applied, NoChange, Indeterminate }
public enum EnforcementRemovalOutcome { RemovedAndVerified, Indeterminate }

// An adapter implements its own transaction, ownership and verification; it
// must never treat a PID or executable name as sufficient session isolation.
// Applied on replacement means the previous denial was continuously retained.
// An exception or indeterminate result is not a successful rollback.
public interface INetworkEnforcementBackend
{
    EnforcementApplyOutcome Apply(NetworkFilterPlan proposed, NetworkFilterPlan? previous);
    bool Verify(NetworkFilterPlan plan);
    EnforcementRemovalOutcome RemoveOwned(NetworkFilterPlan plan);
}

public readonly record struct KillSwitchSnapshot(KillSwitchState State, Guid ProfileId,
    Guid SessionId, Guid Generation, bool BackendVerificationObserved,
    bool EnforcementMayExist, bool ReservationMustBeRetained, string Reason)
{
    // A simulated backend or a positive Verify result is not an OS-enforcement
    // qualification. This development state machine cannot authorize protected
    // browsing; existing fail-closed startup guards remain the authority.
    public bool AuthorizesProtectedBrowser => false;
}

/// <summary>
/// Coordinates proposed authorization and teardown, without activating a WFP
/// backend itself. The caller must serialize independent OS/process evidence;
/// event parameters are observations, not authenticated security assertions.
/// If the owner dies, dynamic filters may disappear: the only honest state is
/// EnforcementFailed, with profile reservation/recovery still required.
/// Backend calls are synchronous under the coordinator lock; a stalled backend
/// can delay owner-failure and shutdown processing. This is a mock-oriented
/// development limitation, not a service failure/liveness boundary.
/// </summary>
public sealed class NetworkKillSwitch
{
    private readonly object gate = new();
    private readonly INetworkEnforcementBackend backend;
    private readonly HashSet<Guid> generations = new();
    private NetworkFilterPlan? current;
    private KillSwitchState state = KillSwitchState.Unarmed;
    private bool verified, mayExist, retain, ownershipUncertain;
    private string reason = "Unarmed";

    public NetworkKillSwitch(INetworkEnforcementBackend backend) =>
        this.backend = backend ?? throw new ArgumentNullException(nameof(backend));

    public KillSwitchSnapshot Snapshot() { lock (gate) return Current(); }

    public KillSwitchSnapshot Prepare(NetworkAuthorizationPolicy policy)
    {
        lock (gate)
        {
            if (state != KillSwitchState.Unarmed) return Current();
            state = KillSwitchState.Preparing; reason = "Preparing";
            NetworkFilterPlan proposed;
            try { proposed = NetworkFilterPlan.Create(policy); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            { state = KillSwitchState.Blocked; reason = "Invalid policy"; retain = true; return Current(); }
            if (!generations.Add(proposed.Policy.ProxyGeneration))
            { state = KillSwitchState.Blocked; retain = true; reason = "Reused proxy generation"; return Current(); }
            current = proposed; retain = true;
            return Apply(proposed, null);
        }
    }

    private KillSwitchSnapshot Apply(NetworkFilterPlan next, NetworkFilterPlan? previous)
    {
        try
        {
            var outcome = backend.Apply(next, previous);
            if (outcome != EnforcementApplyOutcome.Applied)
            {
                // NoChange only promises this call did not mutate the backend;
                // existing restrictions, if any, must remain owned and retained.
                mayExist = previous is not null || outcome != EnforcementApplyOutcome.NoChange;
                ownershipUncertain |= outcome != EnforcementApplyOutcome.NoChange;
                verified = false;
                state = outcome == EnforcementApplyOutcome.NoChange ? KillSwitchState.Blocked : KillSwitchState.EnforcementFailed;
                reason = outcome == EnforcementApplyOutcome.NoChange ? "Enforcement was not installed" : "Enforcement state is indeterminate";
                return Current();
            }
            mayExist = true;
            // Retain the new ownership identity even if verification fails.
            current = next;
            if (!backend.Verify(next)) { ownershipUncertain = true; return Fail("Enforcement verification failed"); }
            verified = true; state = KillSwitchState.Armed; reason = "Backend verification observed";
            return Current();
        }
        catch (Exception) { mayExist = true; ownershipUncertain = true; return Fail("Enforcement operation failed"); }
    }

    public KillSwitchSnapshot BeginConnection(Guid generation, bool validConfiguration, bool credentialAvailable)
    {
        lock (gate)
        {
            if (!Matches(generation) || state != KillSwitchState.Armed) return Current();
            if (!validConfiguration || !credentialAvailable)
            { state = KillSwitchState.Blocked; reason = "Proxy configuration or credential unavailable"; return Current(); }
            state = KillSwitchState.Connecting; reason = "Connecting"; return Current();
        }
    }

    public KillSwitchSnapshot ConnectionObserved(Guid generation)
    {
        lock (gate)
        {
            if (!Matches(generation) || state != KillSwitchState.Connecting || !verified) return Current();
            state = KillSwitchState.Connected; reason = "Connection observation only"; return Current();
        }
    }

    public KillSwitchSnapshot GatewayFailed(Guid generation, bool degraded = false)
    {
        lock (gate)
        {
            if (!Matches(generation) || state is not (KillSwitchState.Armed or KillSwitchState.Connecting or KillSwitchState.Connected or KillSwitchState.Degraded)) return Current();
            state = degraded ? KillSwitchState.Degraded : KillSwitchState.Blocked;
            reason = "Gateway unavailable"; return Current();
        }
    }

    public KillSwitchSnapshot Reconfigure(NetworkAuthorizationPolicy policy)
    {
        lock (gate)
        {
            if (current is null || !verified || state is not (KillSwitchState.Armed or KillSwitchState.Connected or KillSwitchState.Blocked or KillSwitchState.Degraded)) return Current();
            var previous = current;
            NetworkFilterPlan proposed;
            try { proposed = NetworkFilterPlan.Create(policy); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            { state = KillSwitchState.Blocked; reason = "Invalid replacement policy"; return Current(); }
            var old = previous.Policy; var next = proposed.Policy;
            if (next.ProfileId != old.ProfileId || next.BrowserSessionId != old.BrowserSessionId ||
                next.FilterOwnerId != old.FilterOwnerId || next.OwnerInstanceId != old.OwnerInstanceId ||
                next.Browser != old.Browser || generations.Contains(next.ProxyGeneration))
            { state = KillSwitchState.Blocked; reason = "Stale or mismatched replacement identity"; return Current(); }
            generations.Add(next.ProxyGeneration);
            state = KillSwitchState.Recovering; reason = "Reconfiguring while restrictions remain required";
            return Apply(proposed, previous);
        }
    }

    public KillSwitchSnapshot ProcessIdentityChanged()
    { lock (gate) { mayExist = true; ownershipUncertain = true; return Fail("Process identity or descendant scope changed"); } }

    public KillSwitchSnapshot EnforcementOwnerFailed()
    { lock (gate) { mayExist = true; retain = true; ownershipUncertain = true; return Fail("Enforcement owner unavailable; effective filters unknown"); } }

    public KillSwitchSnapshot BeginShutdown()
    {
        lock (gate)
        {
            if (state == KillSwitchState.Unarmed) return Current();
            state = KillSwitchState.ShuttingDown; retain = true; reason = "Waiting for owned work and processes to exit";
            return Current();
        }
    }

    // The booleans are supplied observations, not a mechanism to prove process
    // exit or ownership. A production caller needs an independent supervisor.
    public KillSwitchSnapshot CompleteShutdown(bool processesExited, bool ownedWorkCompleted)
    {
        lock (gate)
        {
            if (state != KillSwitchState.ShuttingDown) return Current();
            if (!processesExited || !ownedWorkCompleted)
            { reason = "Shutdown incomplete; reservation and restrictions retained"; retain = true; return Current(); }
            if (ownershipUncertain || (current is null && mayExist))
                return Fail("Unknown filter ownership prevents removal");
            try
            {
                if (mayExist && backend.RemoveOwned(current!) != EnforcementRemovalOutcome.RemovedAndVerified)
                { ownershipUncertain = true; return Fail("Filter removal is indeterminate"); }
                mayExist = false; verified = false; retain = false; current = null;
                state = KillSwitchState.Unarmed; reason = "Shutdown completed"; return Current();
            }
            catch (Exception) { ownershipUncertain = true; return Fail("Filter removal failed"); }
        }
    }

    private bool Matches(Guid generation) => current is not null && generation != Guid.Empty && current.Policy.ProxyGeneration == generation;
    private KillSwitchSnapshot Fail(string message)
    { verified = false; retain = true; state = KillSwitchState.EnforcementFailed; reason = message; return Current(); }
    private KillSwitchSnapshot Current() => new(state, current?.Policy.ProfileId ?? Guid.Empty,
        current?.Policy.BrowserSessionId ?? Guid.Empty, current?.Policy.ProxyGeneration ?? Guid.Empty,
        verified, mayExist, retain, reason);
}
