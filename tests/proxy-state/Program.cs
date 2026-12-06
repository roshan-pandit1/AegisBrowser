using AegisBrowser.Core;

var count = 0;
void Check(bool value)
{
    if (!value) throw new InvalidOperationException($"Proxy state check {count + 1} failed.");
    count++;
}

var profile = Guid.NewGuid();
var standardCapabilities = ExperimentalProxyCapabilities.ForEngine(BrowserEngine.WebView2);
var webCapabilities = ExperimentalProxyCapabilities.ForEngine(BrowserEngine.WebView2MainExperimental);
Check(standardCapabilities.BuildingBlocks == ExperimentalProxyCapability.None && standardCapabilities.Evidence == ExperimentalProxyEvidence.NotEstablished && !standardCapabilities.ProtectedBrowsingAuthorized);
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
// Quick-paste proxy parser unit checks (formats, protocol auto-detection, colon/underscore passwords, redaction).
Check(ProxyQuickPaste.TryParse("  proxy.example:8080  ", out var qpHttp, out _) &&
      qpHttp is { Protocol: ProxyProtocol.Http, Host: "proxy.example", Port: 8080, Credentials: null } &&
      qpHttp.ToString() == "[quick-paste proxy redacted]");
Check(ProxyQuickPaste.TryParse("secure.example:1001", out var qpHttps, out _) &&
      qpHttps is { Protocol: ProxyProtocol.Https, Host: "secure.example", Port: 1001, Credentials: null });
Check(ProxyQuickPaste.TryParse("socks-a.example:1002", out var qpSocks1002, out _) &&
      qpSocks1002 is { Protocol: ProxyProtocol.Socks5, Port: 1002 });
Check(ProxyQuickPaste.TryParse("socks-b.example:1080", out var qpSocks1080, out _) &&
      qpSocks1080 is { Protocol: ProxyProtocol.Socks5, Port: 1080 });
Check(ProxyQuickPaste.TryParse("gate.example:1080:user_01:p@ss_word:with:colons_99", out var qpFourPart, out _) &&
      qpFourPart is { Protocol: ProxyProtocol.Socks5, Host: "gate.example", Port: 1080 } &&
      qpFourPart.Credentials is { Username: "user_01", Password: "p@ss_word:with:colons_99" } &&
      !qpFourPart.ToString().Contains("user_01", StringComparison.Ordinal) &&
      !qpFourPart.ToString().Contains("colons_99", StringComparison.Ordinal));
Check(ProxyQuickPaste.TryParse("acct_1:s3c:r3t_!@192.0.2.55:3128", out var qpAtFormat, out _) &&
      qpAtFormat is { Protocol: ProxyProtocol.Http, Host: "192.0.2.55", Port: 3128 } &&
      qpAtFormat.Credentials is { Username: "acct_1", Password: "s3c:r3t_!" });
Check(ProxyQuickPaste.TryParse("socks5h://u_name:p:w_d@127.0.0.1:9050", out var qpSocks5hUrl, out _) &&
      qpSocks5hUrl is { Protocol: ProxyProtocol.Socks5, Host: "127.0.0.1", Port: 9050 } &&
      qpSocks5hUrl.Credentials is { Username: "u_name", Password: "p:w_d" });
Check(ProxyQuickPaste.TryParse("socks5://[2001:db8::1]:9050", out var qpIpv6Url, out _) &&
      qpIpv6Url is { Protocol: ProxyProtocol.Socks5, Host: "2001:db8::1", Port: 9050, Credentials: null });
Check(ProxyQuickPaste.TryParse("[::1]:1001:ipv6_u:ipv6:p_w", out var qpIpv6Trailing, out _) &&
      qpIpv6Trailing is { Protocol: ProxyProtocol.Https, Host: "::1", Port: 1001 } &&
      qpIpv6Trailing.Credentials is { Username: "ipv6_u", Password: "ipv6:p_w" });
Check(ProxyQuickPaste.TryParse("http://override.example:1080", out var qpExplicitHttp, out _) &&
      qpExplicitHttp is { Protocol: ProxyProtocol.Http, Host: "override.example", Port: 1080 });
Check(!ProxyQuickPaste.TryParse("socks4://unsupported.example:1080", out _, out var badSchemeErr) &&
      badSchemeErr.Contains("Unsupported scheme", StringComparison.Ordinal));
Check(!ProxyQuickPaste.TryParse("proxy.example:8080:onlyuser:", out _, out _));
Check(!ProxyQuickPaste.TryParse("http://proxy.example:8080/path", out _, out _));

Console.WriteLine($"PROXY_STATE_CHECKS={count}");
