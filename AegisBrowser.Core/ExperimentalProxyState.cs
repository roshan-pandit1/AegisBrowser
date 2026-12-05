namespace AegisBrowser.Core;

// This state tracks observations of an experimental gateway. It is not a
// security boundary, a process-wide network switch, or startup authorization.
public enum ExperimentalProxyState
{
    Unconfigured, Connecting, Connected, Degraded, Failed, Blocked, Disconnecting
}

public enum ExperimentalProxyReason
{
    None, MissingConfiguration, InvalidConfiguration, DirectNotAllowed,
    MissingCredential, GatewayUnavailable, AuthenticationFailed, Timeout,
    ConnectionLost, GatewayStopped, Disconnected
}

public readonly record struct ExperimentalProxySnapshot(Guid ProfileId, Guid Generation,
    ExperimentalProxyState State, ExperimentalProxyReason Reason)
{
    // This is an observation supplied by the caller, not proof of a route or
    // permission to start protected browsing.
    public bool HasObservedGateway => State == ExperimentalProxyState.Connected;
}

/// <summary>
/// Serializes state for one profile. Generation changes on every attempted
/// configuration and on shutdown, so late results from older gateways cannot
/// mark a replacement as connected. No endpoint, URL or credential is stored.
/// </summary>
public sealed class ExperimentalProxyStateTracker
{
    private readonly object sync = new();
    private readonly Guid profileId;
    private Guid generation;
    private ExperimentalProxyState state = ExperimentalProxyState.Unconfigured;
    private ExperimentalProxyReason reason;

    public ExperimentalProxyStateTracker(Guid profileId)
    {
        if (profileId == Guid.Empty) throw new ArgumentException("A profile identity is required.", nameof(profileId));
        this.profileId = profileId;
    }

    public ExperimentalProxySnapshot Snapshot()
    {
        lock (sync) return Current();
    }

    public ExperimentalProxySnapshot Begin(ProxyDraft? draft, bool credentialAvailable)
    {
        lock (sync)
        {
            generation = Guid.NewGuid();
            if (draft is null) return Set(ExperimentalProxyState.Blocked, ExperimentalProxyReason.MissingConfiguration);
            try { ProxyValidation.Validate(draft); }
            catch (ArgumentException) { return Set(ExperimentalProxyState.Blocked, ExperimentalProxyReason.InvalidConfiguration); }
            if (draft.Protocol == ProxyProtocol.Direct)
                return Set(ExperimentalProxyState.Blocked, ExperimentalProxyReason.DirectNotAllowed);
            if (draft.AuthenticationRequired && !credentialAvailable)
                return Set(ExperimentalProxyState.Blocked, ExperimentalProxyReason.MissingCredential);
            return Set(ExperimentalProxyState.Connecting, ExperimentalProxyReason.None);
        }
    }

    public bool GatewayReady(Guid expectedGeneration)
    {
        lock (sync)
        {
            if (expectedGeneration != generation || state != ExperimentalProxyState.Connecting) return false;
            Set(ExperimentalProxyState.Connected, ExperimentalProxyReason.None);
            return true;
        }
    }

    public bool GatewayFailed(Guid expectedGeneration, ExperimentalProxyReason failure, bool degraded = false)
    {
        if (failure is not (ExperimentalProxyReason.GatewayUnavailable or ExperimentalProxyReason.AuthenticationFailed
            or ExperimentalProxyReason.Timeout or ExperimentalProxyReason.ConnectionLost or ExperimentalProxyReason.GatewayStopped))
            throw new ArgumentOutOfRangeException(nameof(failure));
        lock (sync)
        {
            if (expectedGeneration != generation || state is not (ExperimentalProxyState.Connecting or ExperimentalProxyState.Connected)) return false;
            // Failed and degraded states never claim an observed live gateway.
            Set(degraded ? ExperimentalProxyState.Degraded : ExperimentalProxyState.Failed, failure);
            return true;
        }
    }

    public ExperimentalProxySnapshot Disconnect()
    {
        lock (sync)
        {
            generation = Guid.NewGuid();
            return Set(ExperimentalProxyState.Disconnecting, ExperimentalProxyReason.None);
        }
    }

    public bool Disconnected(Guid expectedGeneration)
    {
        lock (sync)
        {
            if (expectedGeneration != generation || state != ExperimentalProxyState.Disconnecting) return false;
            Set(ExperimentalProxyState.Blocked, ExperimentalProxyReason.Disconnected);
            return true;
        }
    }

    private ExperimentalProxySnapshot Set(ExperimentalProxyState value, ExperimentalProxyReason why)
    {
        state = value;
        reason = why;
        return Current();
    }

    private ExperimentalProxySnapshot Current() => new(profileId, generation, state, reason);
}
