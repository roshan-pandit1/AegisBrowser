namespace AegisBrowser.Core;

/// <summary>
/// Contract for an independently protected, durable compare-and-advance anchor.
/// This interface supplies no storage or trust: a production implementation
/// would require a separately secured owner, rollback protection and recovery.
/// A false result or exception is indeterminate, never authorization.
/// </summary>
public interface IEnforcementJournalAnchorStore
{
    bool IsCurrent(EnforcementJournalAnchor expected);
    bool TryAdvance(EnforcementJournalAnchor expected, EnforcementJournalAnchor next);
}

// These are caller-supplied observations, not authenticated process or WFP
// evidence. They are consumed solely by the in-memory simulated backend.
public interface ISimulatedRecoveryWitness
{
    bool ProcessTreeExitedAndScopeMatches(EnforcementOwnershipIdentity identity);
    bool ExactOwnedObjectsObserved(EnforcementJournalSnapshot snapshot);
}

/// <summary>
/// In-memory test double. It performs no OS or WFP operation and cannot be
/// replaced with a native driver through this seam. The configured outcomes
/// deliberately do not attest to actual packet enforcement or ownership.
/// </summary>
public sealed class SimulatedJournalDriver
{
    private NetworkFilterPlan? applied;
    public SimulatedJournalDriver(bool applySucceeds = true, bool verificationSucceeds = true, bool removalSucceeds = true)
    { ApplySucceeds = applySucceeds; VerificationSucceeds = verificationSucceeds; RemovalSucceeds = removalSucceeds; }
    public bool ApplySucceeds { get; }
    public bool VerificationSucceeds { get; }
    public bool RemovalSucceeds { get; }
    public int ApplyCalls { get; private set; }
    public int VerifyCalls { get; private set; }
    public int RemovalCalls { get; private set; }
    internal bool Apply(NetworkFilterPlan plan)
    { ApplyCalls++; if (!ApplySucceeds || applied is not null) return false; applied = plan; return true; }
    internal bool Verify(NetworkFilterPlan plan)
    { VerifyCalls++; return VerificationSucceeds && ReferenceEquals(applied, plan); }
    internal bool Remove(NetworkFilterPlan plan)
    { RemovalCalls++; if (!RemovalSucceeds || !ReferenceEquals(applied, plan)) return false; applied = null; return true; }
    internal bool IsAbsent() { VerifyCalls++; return applied is null; }
}

/// <summary>
/// Simulation-only coordinator between NetworkKillSwitch and the durable
/// ownership journal. It does not activate or remove native WFP filters. Before
/// each simulated mutation it writes and flushes the matching intent and asks
/// a caller-supplied store to advance an independent anchor. Any failed write,
/// anchor update, verification, ownership claim or unknown outcome is latched
/// indeterminate. A journal flush is not independently verified power-loss
/// durability, and process/owner/anchor claims are not OS identity evidence.
/// No instance of this class can authorize a protected browser.
/// </summary>
public sealed class JournaledResearchBackend : INetworkEnforcementBackend
{
    private readonly object gate = new();
    private readonly EnforcementOwnershipJournal journal;
    private readonly IEnforcementJournalAnchorStore anchors;
    private readonly ISimulatedRecoveryWitness witness;
    private readonly SimulatedJournalDriver driver;
    private bool uncertain;
    private NetworkFilterPlan? installed;
    private readonly ulong[] simulatedIds;

    public JournaledResearchBackend(EnforcementOwnershipJournal journal, IEnforcementJournalAnchorStore anchors,
        ISimulatedRecoveryWitness witness, SimulatedJournalDriver driver, ulong[] simulatedRuntimeIds)
    {
        this.journal = journal ?? throw new ArgumentNullException(nameof(journal));
        this.anchors = anchors ?? throw new ArgumentNullException(nameof(anchors));
        this.witness = witness ?? throw new ArgumentNullException(nameof(witness));
        this.driver = driver ?? throw new ArgumentNullException(nameof(driver));
        if (simulatedRuntimeIds is null || simulatedRuntimeIds.Length != 4 ||
            simulatedRuntimeIds.Any(id => id == 0) || simulatedRuntimeIds.Distinct().Count() != 4)
            throw new ArgumentException("Four distinct nonzero simulated IDs are required.", nameof(simulatedRuntimeIds));
        simulatedIds = (ulong[])simulatedRuntimeIds.Clone();
    }

    public EnforcementApplyOutcome Apply(NetworkFilterPlan proposed, NetworkFilterPlan? previous)
    {
        lock (gate)
        {
            if (uncertain) return EnforcementApplyOutcome.Indeterminate;
            if (previous is not null) return EnforcementApplyOutcome.NoChange; // Replacement is not implemented.
            try
            {
                var initial = journal.Snapshot;
                if (initial.Phase != OwnershipPhase.Prepared || !Matches(proposed, initial.Identity) || !Current(initial))
                    return FailApply();
                if (!AppendAnchored(initial, OwnershipPhase.InstallIntent)) return FailApply();
                if (!driver.Apply(proposed) || !driver.Verify(proposed))
                { RecordUncertain(OwnershipPhase.InstallUncertain); return FailApply(); }
                var intent = journal.Snapshot;
                if (!AppendAnchored(intent, OwnershipPhase.Installed, simulatedIds)) return FailApply();
                installed = proposed;
                return EnforcementApplyOutcome.Applied;
            }
            catch (Exception) { return FailApply(); }
        }
    }

    public bool Verify(NetworkFilterPlan plan)
    {
        lock (gate)
        {
            if (uncertain) return false;
            try
            {
                var snapshot = journal.Snapshot;
                bool ok = snapshot.Phase == OwnershipPhase.Installed && ReferenceEquals(installed, plan) &&
                    Matches(plan, snapshot.Identity) && Current(snapshot) && driver.Verify(plan);
                if (!ok) uncertain = true;
                return ok;
            }
            catch (Exception) { uncertain = true; return false; }
        }
    }

    public EnforcementRemovalOutcome RemoveOwned(NetworkFilterPlan plan)
    {
        lock (gate)
        {
            if (uncertain) return EnforcementRemovalOutcome.Indeterminate;
            try
            {
                var snapshot = journal.Snapshot;
                if (snapshot.Phase != OwnershipPhase.Installed || !ReferenceEquals(installed, plan) ||
                    !Matches(plan, snapshot.Identity) || !Current(snapshot) || !driver.Verify(plan) ||
                    !witness.ProcessTreeExitedAndScopeMatches(snapshot.Identity) || !witness.ExactOwnedObjectsObserved(snapshot))
                    return FailRemoval();
                if (!AppendAnchored(snapshot, OwnershipPhase.RemovalIntent, simulatedIds)) return FailRemoval();
                if (!driver.Remove(plan) || !driver.IsAbsent())
                { RecordUncertain(OwnershipPhase.RemovalUncertain, simulatedIds); return FailRemoval(); }
                var intent = journal.Snapshot;
                if (!AppendAnchored(intent, OwnershipPhase.Removed, simulatedIds)) return FailRemoval();
                installed = null;
                return EnforcementRemovalOutcome.RemovedAndVerified;
            }
            catch (Exception) { return FailRemoval(); }
        }
    }

    private bool AppendAnchored(EnforcementJournalSnapshot previous, OwnershipPhase phase, ulong[]? ids = null)
    {
        var prior = new EnforcementJournalAnchor(previous.Sequence, previous.HeadSha256);
        if (!anchors.IsCurrent(prior)) return false;
        var next = ids is null ? journal.Append(phase) : journal.Append(phase, ids[0], ids[1], ids[2], ids[3]);
        return anchors.TryAdvance(prior, new(next.Sequence, next.HeadSha256));
    }

    private void RecordUncertain(OwnershipPhase phase, ulong[]? ids = null)
    {
        try { _ = AppendAnchored(journal.Snapshot, phase, ids); }
        catch (Exception) { }
    }

    private bool Current(EnforcementJournalSnapshot value) => anchors.IsCurrent(new(value.Sequence, value.HeadSha256));
    private EnforcementApplyOutcome FailApply() { uncertain = true; return EnforcementApplyOutcome.Indeterminate; }
    private EnforcementRemovalOutcome FailRemoval() { uncertain = true; return EnforcementRemovalOutcome.Indeterminate; }

    private static bool Matches(NetworkFilterPlan? plan, EnforcementOwnershipIdentity identity)
    {
        if (plan is null) return false;
        var p = plan.Policy;
        return p.ProfileId == identity.ProfileId && p.BrowserSessionId == identity.SessionId &&
            p.ProxyGeneration == identity.Generation && p.FilterOwnerId == identity.OwnerId &&
            p.OwnerInstanceId == identity.OwnerInstanceId && p.Browser.InstanceId == identity.BrowserInstanceId &&
            p.Browser.Pid == identity.BrowserPid && p.Browser.CreationTimeUtcTicks == identity.BrowserCreationUtcTicks &&
            string.Equals(p.Browser.ExecutablePath, identity.BrowserExecutablePath, StringComparison.Ordinal) &&
            string.Equals(p.Browser.IsolationScope, identity.PackageSid, StringComparison.Ordinal) &&
            p.Gateway == identity.GatewayProcess && p.GatewayEndpoint == identity.GatewayEndpoint &&
            p.UpstreamEndpoint == identity.UpstreamEndpoint;
    }
}
