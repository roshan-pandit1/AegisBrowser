using AegisBrowser.Core;

var count = 0;
void Check(bool value)
{
    if (!value) throw new InvalidOperationException($"Proxy state check {count + 1} failed.");
    count++;
}

var profile = Guid.NewGuid();
var cefCapabilities = ExperimentalProxyCapabilities.ForEngine(BrowserEngine.CefSharp);
var webCapabilities = ExperimentalProxyCapabilities.ForEngine(BrowserEngine.WebView2MainExperimental);
Check(cefCapabilities.BuildingBlocks.HasFlag(ExperimentalProxyCapability.HttpPreferenceConstruction));
Check(cefCapabilities.BuildingBlocks.HasFlag(ExperimentalProxyCapability.UnauthenticatedSocks5PreferenceConstruction));
Check(cefCapabilities.Evidence == ExperimentalProxyEvidence.CefFixtureOnly && !cefCapabilities.ProtectedBrowsingAuthorized);
Check(webCapabilities.BuildingBlocks == ExperimentalProxyCapability.None && webCapabilities.Evidence == ExperimentalProxyEvidence.NotEstablished && !webCapabilities.ProtectedBrowsingAuthorized);
Check(ExperimentalProxyCapabilities.ForEngine(BrowserEngine.WebView2Qualification) == webCapabilities);
try { ExperimentalProxyCapabilities.ForEngine((BrowserEngine)int.MaxValue); throw new InvalidOperationException("Invalid engine accepted."); }
catch (ArgumentOutOfRangeException) { Check(true); }
var tracker = new ExperimentalProxyStateTracker(profile);
Check(tracker.Snapshot().ProfileId == profile);
Check(tracker.Snapshot().State == ExperimentalProxyState.Unconfigured);
Check(!tracker.Snapshot().HasObservedGateway);
try { _ = new ExperimentalProxyStateTracker(Guid.Empty); throw new InvalidOperationException("Missing identity accepted."); }
catch (ArgumentException) { Check(true); }

var absent = tracker.Begin(null, false);
Check(absent.State == ExperimentalProxyState.Blocked && absent.Reason == ExperimentalProxyReason.MissingConfiguration);
Check(!tracker.GatewayReady(absent.Generation));
var invalid = tracker.Begin(new(ProxyProtocol.Http, "127.0.0.1", 0, false, null, "", true), false);
Check(invalid.State == ExperimentalProxyState.Blocked && invalid.Reason == ExperimentalProxyReason.InvalidConfiguration);
var direct = tracker.Begin(new(ProxyProtocol.Direct, "", 0, false, null, "", false), false);
Check(direct.State == ExperimentalProxyState.Blocked && direct.Reason == ExperimentalProxyReason.DirectNotAllowed);
var credential = tracker.Begin(new(ProxyProtocol.Socks5, "127.0.0.1", 1234, true, Guid.NewGuid(), "", true), false);
Check(credential.State == ExperimentalProxyState.Blocked && credential.Reason == ExperimentalProxyReason.MissingCredential);

var draft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", 1234, false, null, "", true);
var first = tracker.Begin(draft, false);
Check(first.State == ExperimentalProxyState.Connecting && first.Generation != credential.Generation);
Check(!tracker.GatewayReady(credential.Generation));
Check(tracker.GatewayReady(first.Generation));
Check(tracker.Snapshot().HasObservedGateway);
Check(!tracker.GatewayReady(first.Generation));
var replacement = tracker.Begin(draft with { Port = 1235 }, false);
Check(!tracker.Snapshot().HasObservedGateway && replacement.State == ExperimentalProxyState.Connecting);
Check(!tracker.GatewayReady(first.Generation));
Check(!tracker.GatewayFailed(first.Generation, ExperimentalProxyReason.Timeout));
Check(tracker.GatewayReady(replacement.Generation));
Check(tracker.GatewayFailed(replacement.Generation, ExperimentalProxyReason.ConnectionLost, degraded: true));
Check(tracker.Snapshot().State == ExperimentalProxyState.Degraded && !tracker.Snapshot().HasObservedGateway);
Check(!tracker.GatewayReady(replacement.Generation));
var reconnect = tracker.Begin(draft, false);
Check(tracker.GatewayFailed(reconnect.Generation, ExperimentalProxyReason.AuthenticationFailed));
Check(tracker.Snapshot().State == ExperimentalProxyState.Failed && !tracker.Snapshot().HasObservedGateway);
Check(!tracker.GatewayReady(reconnect.Generation));
try { tracker.GatewayFailed(reconnect.Generation, ExperimentalProxyReason.None); throw new InvalidOperationException("Invalid failure accepted."); }
catch (ArgumentOutOfRangeException) { Check(true); }
var last = tracker.Begin(draft, false);
Check(tracker.GatewayReady(last.Generation));
var disconnect = tracker.Disconnect();
Check(disconnect.State == ExperimentalProxyState.Disconnecting && !disconnect.HasObservedGateway);
Check(!tracker.GatewayReady(last.Generation));
Check(!tracker.GatewayFailed(last.Generation, ExperimentalProxyReason.GatewayStopped));
Check(!tracker.Disconnected(last.Generation));
Check(tracker.Disconnected(disconnect.Generation));
Check(tracker.Snapshot().State == ExperimentalProxyState.Blocked && tracker.Snapshot().Reason == ExperimentalProxyReason.Disconnected);

// Independent profiles never share their state or generation.
var other = new ExperimentalProxyStateTracker(Guid.NewGuid());
var otherAttempt = other.Begin(draft, false);
var ownAttempt = tracker.Begin(draft, false);
Check(!tracker.GatewayReady(otherAttempt.Generation));
Check(other.GatewayReady(otherAttempt.Generation));
Check(tracker.Snapshot().Generation == ownAttempt.Generation && !tracker.Snapshot().HasObservedGateway && other.Snapshot().HasObservedGateway);

// A replaced generation cannot become current, regardless of callback timing.
for (var i = 0; i < 100; i++)
{
    var old = tracker.Begin(draft, false);
    using var gate = new ManualResetEventSlim();
    var late = Task.Run(() => { gate.Wait(); return tracker.GatewayReady(old.Generation); });
    var next = tracker.Begin(draft, false);
    gate.Set();
    Check(!late.GetAwaiter().GetResult());
    Check(tracker.Snapshot().Generation == next.Generation && !tracker.Snapshot().HasObservedGateway);
}
Console.WriteLine($"PROXY_STATE_CHECKS={count}");
