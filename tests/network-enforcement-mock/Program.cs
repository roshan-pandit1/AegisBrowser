using AegisBrowser.Core;

var checks = 0;
void Check(bool value, string name)
{
    if (!value) throw new InvalidOperationException("FAIL " + name);
    checks++;
}
void Reject(Action action, string name)
{
    try { action(); }
    catch (ArgumentException) { checks++; return; }
    throw new InvalidOperationException("FAIL " + name);
}

var browser = new EnforcementProcessClaim(101, 1001, Guid.NewGuid(), Path.GetFullPath("browser.exe"), "browser-container-claim");
var gateway = new EnforcementProcessClaim(102, 1002, Guid.NewGuid(), Path.GetFullPath("gateway.exe"), "gateway-container-claim");
var policy = new NetworkAuthorizationPolicy(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
    browser, gateway, new("127.0.0.1", 12001, EnforcementTransport.Tcp), new("127.0.0.1", 12002, EnforcementTransport.Tcp));
var plan = NetworkFilterPlan.Create(policy);
Check(plan.Rules.Count == 10, "eight scoped TCP/UDP deny rules and two explicit permits");
foreach (var subject in Enum.GetValues<EnforcementPrincipal>())
foreach (var family in Enum.GetValues<EnforcementAddressFamily>())
foreach (var transport in Enum.GetValues<EnforcementTransport>())
    Check(plan.Rules.Count(r => r.Principal == subject && r.Family == family && r.Transport == transport && r.Disposition == EnforcementDisposition.Deny && r.RemoteEndpoint is null) == 1, "deny for principal/family/transport");
Check(plan.Rules.Single(r => r.Principal == EnforcementPrincipal.Browser && r.Disposition == EnforcementDisposition.Permit).RemoteEndpoint == policy.GatewayEndpoint, "browser gateway only");
Check(plan.Rules.Single(r => r.Principal == EnforcementPrincipal.Gateway && r.Disposition == EnforcementDisposition.Permit).RemoteEndpoint == policy.UpstreamEndpoint, "gateway upstream only");
Reject(() => NetworkFilterPlan.Create(policy with { Browser = browser with { Pid = gateway.Pid } }), "shared pid");
Reject(() => NetworkFilterPlan.Create(policy with { Browser = browser with { IsolationScope = gateway.IsolationScope } }), "shared scope");
Reject(() => NetworkFilterPlan.Create(policy with { Browser = browser with { InstanceId = gateway.InstanceId } }), "shared instance");
Reject(() => NetworkFilterPlan.Create(policy with { ProfileId = Guid.Empty }), "empty profile");
Reject(() => NetworkFilterPlan.Create(null!), "null policy rejected");
Reject(() => NetworkFilterPlan.Create(policy with { GatewayEndpoint = new("192.0.2.1", 1, EnforcementTransport.Tcp) }), "non-loopback gateway");
Reject(() => NetworkFilterPlan.Create(policy with { GatewayEndpoint = new("::1", 1, EnforcementTransport.Udp) }), "gateway udp");
Reject(() => NetworkFilterPlan.Create(policy with { UpstreamEndpoint = new("::1", 1, EnforcementTransport.Udp) }), "upstream udp");
Reject(() => new EnforcementEndpoint("example.test", 80, EnforcementTransport.Tcp), "hostname");
Reject(() => new EnforcementEndpoint("::ffff:127.0.0.1", 80, EnforcementTransport.Tcp), "mapped ipv6");
Reject(() => new EnforcementEndpoint("::1", 0, EnforcementTransport.Tcp), "invalid port");
Reject(() => new EnforcementEndpoint("224.0.0.1", 443, EnforcementTransport.Tcp), "multicast target");
var v6 = policy with { GatewayEndpoint = new("::1", 12001, EnforcementTransport.Tcp), UpstreamEndpoint = new("::1", 12002, EnforcementTransport.Tcp) };
Check(NetworkFilterPlan.Create(v6).Rules.Count(r => r.Disposition == EnforcementDisposition.Permit && r.Family == EnforcementAddressFamily.IPv6) == 2, "ipv6 literals");

var mock = new MockBackend(); var machine = new NetworkKillSwitch(mock);
Check(machine.Snapshot().State == KillSwitchState.Unarmed && !machine.Snapshot().AuthorizesProtectedBrowser, "initial fail closed");
Check(machine.BeginConnection(policy.ProxyGeneration, true, true).State == KillSwitchState.Unarmed, "no start before prepare");
Check(machine.Prepare(policy).State == KillSwitchState.Armed && mock.Trace.SequenceEqual(["apply:first", "verify"]), "install and verify before armed");
Check(!machine.Snapshot().AuthorizesProtectedBrowser && machine.Snapshot().ReservationMustBeRetained, "mock never authorizes protected browser");
Check(machine.BeginConnection(Guid.NewGuid(), true, true).State == KillSwitchState.Armed, "stale connection ignored");
Check(machine.BeginConnection(policy.ProxyGeneration, false, true).State == KillSwitchState.Blocked, "invalid config blocked");
var second = policy with { ProxyGeneration = Guid.NewGuid(), UpstreamEndpoint = new("127.0.0.1", 12003, EnforcementTransport.Tcp) };
Check(machine.Reconfigure(second).State == KillSwitchState.Armed && mock.Trace.TakeLast(2).SequenceEqual(["apply:replace", "verify"]), "replacement continuous restrictions contract");
Check(machine.BeginConnection(second.ProxyGeneration, true, false).State == KillSwitchState.Blocked, "missing credentials blocked");
var third = second with { ProxyGeneration = Guid.NewGuid() };
Check(machine.Reconfigure(third).State == KillSwitchState.Armed, "explicit recovery reconfigure");
Check(machine.BeginConnection(third.ProxyGeneration, true, true).State == KillSwitchState.Connecting, "connecting");
Check(machine.ConnectionObserved(second.ProxyGeneration).State == KillSwitchState.Connecting, "stale ready ignored");
Check(machine.ConnectionObserved(third.ProxyGeneration).State == KillSwitchState.Connected, "connection observation");
Check(!machine.Snapshot().AuthorizesProtectedBrowser, "connection does not qualify enforcement");
Check(machine.GatewayFailed(second.ProxyGeneration).State == KillSwitchState.Connected, "stale failure ignored");
Check(machine.GatewayFailed(third.ProxyGeneration, true).State == KillSwitchState.Degraded && machine.Snapshot().EnforcementMayExist, "gateway failure retains enforcement");
Check(machine.Reconfigure(second).State == KillSwitchState.Blocked, "reused generation rejected");
Check(machine.BeginShutdown().State == KillSwitchState.ShuttingDown, "shutdown begins");
var countBefore = mock.Trace.Count;
Check(machine.CompleteShutdown(false, true).ReservationMustBeRetained && mock.Trace.Count == countBefore, "live process prevents removal");
Check(machine.CompleteShutdown(true, false).ReservationMustBeRetained && mock.Trace.Count == countBefore, "owned work prevents removal");
Check(machine.CompleteShutdown(true, true).State == KillSwitchState.Unarmed && mock.Trace[^1] == "remove", "remove only after observations");
Check(!machine.Snapshot().ReservationMustBeRetained, "reservation release eligibility after completed removal");
var callsBeforeReusedPrepare = mock.Trace.Count;
Check(machine.Prepare(policy).State == KillSwitchState.Blocked && mock.Trace.Count == callsBeforeReusedPrepare, "old generation cannot be reused after shutdown");

var earlyFailure = new NetworkKillSwitch(new MockBackend()); earlyFailure.Prepare(policy);
Check(earlyFailure.GatewayFailed(policy.ProxyGeneration).State == KillSwitchState.Blocked, "gateway loss while armed blocks connection");
Check(earlyFailure.BeginConnection(policy.ProxyGeneration, true, true).State == KillSwitchState.Blocked, "connection cannot begin after armed gateway loss");

var failInstall = new NetworkKillSwitch(new MockBackend { ApplyResult = EnforcementApplyOutcome.Indeterminate });
Check(failInstall.Prepare(policy).State == KillSwitchState.EnforcementFailed && failInstall.Snapshot().ReservationMustBeRetained, "partial install failed");
failInstall.BeginShutdown();
Check(failInstall.CompleteShutdown(true, true).State == KillSwitchState.EnforcementFailed, "unknown ownership cannot be removed");
var failVerify = new NetworkKillSwitch(new MockBackend { Verification = false });
Check(failVerify.Prepare(policy).State == KillSwitchState.EnforcementFailed && failVerify.Snapshot().EnforcementMayExist, "verify failure");
failVerify.BeginShutdown(); Check(failVerify.CompleteShutdown(true, true).ReservationMustBeRetained, "verification failure retains ownership");
var noChange = new NetworkKillSwitch(new MockBackend { ApplyResult = EnforcementApplyOutcome.NoChange });
Check(noChange.Prepare(policy).State == KillSwitchState.Blocked && !noChange.Snapshot().BackendVerificationObserved, "no install never armed");
var missing = new NetworkKillSwitch(new MockBackend());
Check(missing.Prepare(null!).State == KillSwitchState.Blocked && !missing.Snapshot().AuthorizesProtectedBrowser, "null prepare blocked");
var ownerBackend = new MockBackend(); var owner = new NetworkKillSwitch(ownerBackend); owner.Prepare(policy);
Check(owner.EnforcementOwnerFailed().State == KillSwitchState.EnforcementFailed && !owner.Snapshot().BackendVerificationObserved, "owner crash is unknown not fail closed claim");
owner.BeginShutdown(); Check(owner.CompleteShutdown(true, true).ReservationMustBeRetained && !ownerBackend.Trace.Contains("remove"), "owner failure holds reservation and no cleanup");
var childBackend = new MockBackend(); var child = new NetworkKillSwitch(childBackend); child.Prepare(policy);
Check(child.ProcessIdentityChanged().State == KillSwitchState.EnforcementFailed, "unexpected process fails enforcement");
child.BeginShutdown(); Check(child.CompleteShutdown(true, true).ReservationMustBeRetained, "process mismatch keeps reservation");
var removalBackend = new MockBackend { Removal = EnforcementRemovalOutcome.Indeterminate }; var removal = new NetworkKillSwitch(removalBackend); removal.Prepare(policy); removal.BeginShutdown();
Check(removal.CompleteShutdown(true, true).State == KillSwitchState.EnforcementFailed && removal.Snapshot().ReservationMustBeRetained, "indeterminate removal");
var replBackend = new MockBackend(); var repl = new NetworkKillSwitch(replBackend); repl.Prepare(policy);
replBackend.ApplyResult = EnforcementApplyOutcome.Indeterminate;
Check(repl.Reconfigure(second).State == KillSwitchState.EnforcementFailed, "partial replacement failed");
repl.BeginShutdown(); Check(repl.CompleteShutdown(true, true).ReservationMustBeRetained && !replBackend.Trace.Contains("remove"), "partial replacement does not remove unknown filters");
var wrongBackend = new MockBackend(); var wrong = new NetworkKillSwitch(wrongBackend); wrong.Prepare(policy);
Check(wrong.Reconfigure(second with { Browser = browser with { CreationTimeUtcTicks = browser.CreationTimeUtcTicks + 1 } }).State == KillSwitchState.Blocked && wrongBackend.Trace.Count == 2, "changed browser process identity rejected before backend");
var unrelatedBackend = new MockBackend(); var unrelated = new NetworkKillSwitch(unrelatedBackend); unrelated.Prepare(policy);
Check(unrelated.Reconfigure(second with { ProfileId = Guid.NewGuid() }).State == KillSwitchState.Blocked && unrelatedBackend.Trace.Count == 2, "unrelated profile rejected before backend");
var concurrentBackend = new MockBackend(); var concurrent = new NetworkKillSwitch(concurrentBackend); concurrent.Prepare(policy);
Parallel.For(0, 128, _ => concurrent.BeginConnection(policy.ProxyGeneration, true, true));
Check(concurrent.Snapshot().State == KillSwitchState.Connecting && concurrentBackend.Trace.Count == 2, "concurrent connection is serialized");
Parallel.For(0, 128, _ => concurrent.ConnectionObserved(policy.ProxyGeneration));
Check(concurrent.Snapshot().State == KillSwitchState.Connected, "concurrent completions are serialized");
Parallel.For(0, 128, _ => { concurrent.BeginShutdown(); concurrent.CompleteShutdown(false, true); });
Check(concurrent.Snapshot().State == KillSwitchState.ShuttingDown && concurrent.Snapshot().ReservationMustBeRetained && !concurrentBackend.Trace.Contains("remove"), "concurrent incomplete shutdown retains restrictions");
Console.WriteLine($"NETWORK_ENFORCEMENT_MOCK_CHECKS={checks}");

sealed class MockBackend : INetworkEnforcementBackend
{
    public readonly List<string> Trace = [];
    public EnforcementApplyOutcome ApplyResult = EnforcementApplyOutcome.Applied;
    public bool Verification = true;
    public EnforcementRemovalOutcome Removal = EnforcementRemovalOutcome.RemovedAndVerified;
    public EnforcementApplyOutcome Apply(NetworkFilterPlan proposed, NetworkFilterPlan? previous)
    { Trace.Add(previous is null ? "apply:first" : "apply:replace"); return ApplyResult; }
    public bool Verify(NetworkFilterPlan plan) { Trace.Add("verify"); return Verification; }
    public EnforcementRemovalOutcome RemoveOwned(NetworkFilterPlan plan) { Trace.Add("remove"); return Removal; }
}
