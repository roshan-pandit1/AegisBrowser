using AegisBrowser.Core;

var checks = 0;
void Check(bool value, string name)
{
    if (!value) throw new InvalidOperationException("FAIL " + name);
    checks++;
}
var browser = new EnforcementProcessClaim(101, 1001, Guid.NewGuid(), Path.GetFullPath("browser.exe"), "synthetic-browser-claim");
var gateway = new EnforcementProcessClaim(102, 1002, Guid.NewGuid(), Path.GetFullPath("gateway.exe"), "synthetic-gateway-claim");
var policy = new NetworkAuthorizationPolicy(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
    browser, gateway, new("127.0.0.1", 32001, EnforcementTransport.Tcp), new("127.0.0.1", 32002, EnforcementTransport.Tcp));
var plan = NetworkFilterPlan.Create(policy);
var backend = new NativeWfpResearchBackend();
var preview = backend.Preview(plan);
Check(preview.Blocks.Count == 4, "only four partial native blocks");
foreach (var family in Enum.GetValues<EnforcementAddressFamily>())
foreach (var protocol in Enum.GetValues<EnforcementTransport>())
    Check(preview.Blocks.Count(b => b.Family == family && b.Transport == protocol) == 1, "each family/transport exactly once");
Check(preview.ProfileId == policy.ProfileId && preview.BrowserSessionId == policy.BrowserSessionId &&
      preview.ProxyGeneration == policy.ProxyGeneration && preview.FilterOwnerId == policy.FilterOwnerId &&
      preview.OwnerInstanceId == policy.OwnerInstanceId && preview.BrowserClaim == browser, "identity claims preserved");
Check(!preview.HasGatewayPermit && !preview.EstablishesAuthenticatedScope && !preview.CanAuthorizeProtectedBrowser, "no capability overclaim");
Check(backend.Apply(plan, null) == EnforcementApplyOutcome.NoChange, "apply has no effect");
Check(backend.Apply(plan, plan) == EnforcementApplyOutcome.NoChange, "replacement has no effect");
Check(!backend.Verify(plan), "cannot verify native policy");
Check(backend.RemoveOwned(plan) == EnforcementRemovalOutcome.Indeterminate, "cannot delete policy");
var machine = new NetworkKillSwitch(backend);
var result = machine.Prepare(policy);
Check(result.State == KillSwitchState.Blocked && !result.BackendVerificationObserved &&
      !result.AuthorizesProtectedBrowser && result.ReservationMustBeRetained, "actual coordinator stays blocked");
Check(machine.BeginConnection(policy.ProxyGeneration, true, true).State == KillSwitchState.Blocked, "cannot connect");
try { backend.Preview(null!); throw new InvalidOperationException("FAIL null plan"); }
catch (ArgumentNullException) { checks++; }
Console.WriteLine($"NATIVE_WFP_ADAPTER_CHECKS={checks}");
