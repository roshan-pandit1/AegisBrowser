using AegisBrowser.Core;

namespace AegisBrowser;

// This adapter exposes the actual capability of the current synthetic
// MainForm. The gateway runs in the application process and WebView2 process
// membership is not authenticated by the application. No filter backend is
// connected, and neither a running gateway nor a navigation gate establishes
// OS-enforced routing. Profile/session identities here are observations only.
internal sealed class DevelopmentNetworkBoundary
{
    private readonly Guid profileId;
    private readonly NetworkKillSwitch coordinator = new(new NativeWfpResearchBackend());

    internal DevelopmentNetworkBoundary(Guid profileId)
    {
        if (profileId == Guid.Empty) throw new ArgumentException("A synthetic profile identity is required.", nameof(profileId));
        this.profileId = profileId;
    }

    internal DevelopmentBoundaryObservation Observe(Guid gatewayGeneration, bool gatewayRunning)
    {
        var status = coordinator.Snapshot();
        return new(profileId, gatewayGeneration, gatewayRunning, status.State,
            GatewaySharesApplicationProcess: true, OsEnforcementEstablished: false,
            AuthorizesProtectedProfile: false);
    }

    // The research adapter has no activation path. NoChange is not an
    // authenticated enforcement observation and cannot authorize a profile.
}

internal readonly record struct DevelopmentBoundaryObservation(Guid ProfileId, Guid GatewayGeneration,
    bool GatewayRunning, KillSwitchState State, bool GatewaySharesApplicationProcess,
    bool OsEnforcementEstablished, bool AuthorizesProtectedProfile)
{
    internal string StatusText => "OS network enforcement unavailable";
}
