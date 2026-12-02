namespace AegisBrowser.Core;

// A source-level projection of the dormant native deny-only research scope.
// Scope and process fields are caller-supplied claims, not validated token,
// AppContainer SID, child-process or WFP evidence.
public readonly record struct NativeWfpBlockProjection(
    EnforcementAddressFamily Family, EnforcementTransport Transport);

public sealed record NativeWfpResearchPreview(Guid ProfileId, Guid BrowserSessionId,
    Guid ProxyGeneration, Guid FilterOwnerId, Guid OwnerInstanceId,
    EnforcementProcessClaim BrowserClaim, IReadOnlyList<NativeWfpBlockProjection> Blocks)
{
    // The native research class only has TCP/UDP blocks; it cannot safely
    // authorize an endpoint or claim full process coverage or other transports.
    public bool HasGatewayPermit => false;
    public bool EstablishesAuthenticatedScope => false;
    public bool CanAuthorizeProtectedBrowser => false;
}

/// <summary>
/// Non-activating seam between the managed coordinator and the dormant native
/// deny-only research source. It previews four browser-side blocks but cannot
/// install, verify or delete a native WFP object. Real transport requires a
/// separately authorized controller, verified process-bound SID, ownership
/// ledger and permit/arbitration design; it must not reuse this refusal as an
/// enforcement result. No handle or PID alone authenticates a browser session.
/// </summary>
public sealed class NativeWfpResearchBackend : INetworkEnforcementBackend
{
    public NativeWfpResearchPreview Preview(NetworkFilterPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        plan.Policy.Validate();
        var blocks = plan.Rules.Where(rule => rule.Principal == EnforcementPrincipal.Browser &&
                rule.Disposition == EnforcementDisposition.Deny && rule.RemoteEndpoint is null)
            .Select(rule => new NativeWfpBlockProjection(rule.Family, rule.Transport)).ToArray();
        var expected = from family in Enum.GetValues<EnforcementAddressFamily>()
                       from transport in Enum.GetValues<EnforcementTransport>()
                       select new NativeWfpBlockProjection(family, transport);
        if (blocks.Length != 4 || !blocks.ToHashSet().SetEquals(expected))
            throw new InvalidOperationException("The partial native research scope is invalid.");
        return new(plan.Policy.ProfileId, plan.Policy.BrowserSessionId, plan.Policy.ProxyGeneration,
            plan.Policy.FilterOwnerId, plan.Policy.OwnerInstanceId, plan.Policy.Browser,
            Array.AsReadOnly(blocks));
    }

    // This adapter deliberately performs no native operation. Existing state,
    // if any, must not be removed or reported verified by this implementation.
    public EnforcementApplyOutcome Apply(NetworkFilterPlan proposed, NetworkFilterPlan? previous)
    {
        _ = Preview(proposed);
        return EnforcementApplyOutcome.NoChange;
    }

    public bool Verify(NetworkFilterPlan plan) => false;
    public EnforcementRemovalOutcome RemoveOwned(NetworkFilterPlan plan) => EnforcementRemovalOutcome.Indeterminate;
}
