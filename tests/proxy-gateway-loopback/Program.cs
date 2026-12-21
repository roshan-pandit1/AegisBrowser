using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using AegisBrowser.Core;

// Controlled loopback-only fixtures. Counts and source ports are independent
// observations; no application traffic, headers or credentials are logged.
var deadline = TimeSpan.FromSeconds(10);
if (args.Length == 1 && args[0] == "--socks-fixture-selftest")
{
    await CheckMultiSocksFixture();
    return;
}
if (args.Length == 1 && args[0] == "--proxy-settings-ui")
{
    await StandardProfileProxyTests.RunProxySettingsUiOnlyAsync();
    return;
}
if (args.Length == 1 && args[0] == "--probe-fp")
{
    await WebView2FingerprintRuntimeProbe.RunAsync();
    return;
}
if (args.Length == 1 && args[0] == "--session-hygiene-only")
{
    var shChecks = 0;
    await WebView2HardeningAndRegionalQaTests.RunSessionHygieneOnlyAsync((ok, desc) =>
    {
        if (!ok) throw new InvalidOperationException("FAIL: " + desc);
        shChecks++;
        Console.WriteLine($"PASS {desc}");
    });
    Console.WriteLine($"SESSION_HYGIENE_ONLY_CHECKS={shChecks}");
    return;
}
if (args.Length == 1 && args[0] == "--survey-router-only")
{
    var srChecks = 0;
    await WebView2HardeningAndRegionalQaTests.RunSurveyRouterOnlyAsync((ok, desc) =>
    {
        if (!ok) throw new InvalidOperationException("FAIL: " + desc);
        srChecks++;
        Console.WriteLine($"PASS {desc}");
    });
    Console.WriteLine($"SURVEY_ROUTER_ONLY_CHECKS={srChecks}");
    return;
}
if (args.Length == 1 && args[0] == "--webview2-hardening")
{
    var wvChecks = 0;
    await WebView2HardeningAndRegionalQaTests.RunAllAsync((ok, desc) =>
    {
        if (!ok) throw new InvalidOperationException("FAIL: " + desc);
        wvChecks++;
        Console.WriteLine($"PASS {desc}");
    });
    Console.WriteLine($"WEBVIEW2_HARDENING_CHECKS={wvChecks}");
    return;
}
if (args.Length == 2 && args[0] == "--mainform")
{
    await RunMainForm(args[1], false);
    return;
}
if (args.Length == 2 && args[0] == "--switch")
{
    await RunMainForm(args[1], true);
    return;
}
if (args.Length == 2 && args[0] == "--switch-unavailable")
{
    await RunMainForm(args[1], true, unavailableReplacement: true);
    return;
}
if (args.Length == 2 && args[0] == "--settings")
{
    await RunSettings(args[1]);
    return;
}
if (args.Length == 2 && args[0] == "--settings-socks5")
{
    await RunSettings(args[1], useSocks: true);
    return;
}
if (args.Length == 2 && args[0] == "--settings-socks5-invalid")
{
    await RunSettings(args[1], useSocks: true, rejectCredentials: true);
    return;
}
if (args.Length == 2 && args[0] == "--settings-ipv6")
{
    await RunSettings(args[1], useIpv6Upstream: true);
    return;
}
if (args.Length == 2 && args[0] == "--settings-ipv6-all")
{
    await RunSettings(args[1], useIpv6GatewayAndDestination: true);
    return;
}
if (args.Length != 0) throw new ArgumentException("Usage: [--mainform|--switch|--switch-unavailable|--settings|--settings-socks5|--settings-socks5-invalid|--settings-ipv6|--settings-ipv6-all <absolute executable path>]");
await using var origin = new OriginFixture();
await using var proxy = new ForwardingFixture(origin.Port);
var settings = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", proxy.Port, false, null, "fixture", true);
var destination = new IPEndPoint(IPAddress.Loopback, origin.Port);
await using var gateway = LoopbackProxyGateway.Start(settings, [destination]);
var checks = 0;
void Check(bool value, string description)
{
    if (!value) throw new Exception("FAIL: " + description);
    checks++;
    Console.WriteLine($"PASS {description} utc={DateTimeOffset.UtcNow:O}");
}

Check(ExperimentalProxyLoopbackOptions.Address(null).Equals(IPAddress.Loopback), "default fixture family remains IPv4");
Check(ExperimentalProxyLoopbackOptions.Address("1").Equals(IPAddress.IPv6Loopback), "explicit fixture IPv6 opt-in");
foreach (var invalid in new[] { "", "0", "true", "::1", "127.0.0.1" })
{
    bool rejected = false;
    try { _ = ExperimentalProxyLoopbackOptions.Address(invalid); } catch (ArgumentException) { rejected = true; }
    Check(rejected, "unrecognized fixture family option rejected");
}
foreach (var invalid in new[] { IPAddress.Any, IPAddress.IPv6Any, IPAddress.Parse("192.0.2.1"), IPAddress.Parse("::ffff:127.0.0.1") })
{
    bool rejected = false;
    try { await using var unused = LoopbackProxyGateway.Start(settings, [destination], listenAddress: invalid); }
    catch (ArgumentException) { rejected = true; }
    Check(rejected, "non-exact listener address rejected");
}

// Exercise the standard developer route with independently observed mock endpoints.
foreach (var host in new[] { "localhost", "proxy.example.invalid" })
{
    var rejected = false;
    try { await using var unused = LoopbackProxyGateway.StartDeveloper(new Uri($"http://{host}:8080")); }
    catch (ArgumentException) { rejected = true; }
    Check(rejected, "developer upstream hostnames are rejected without DNS resolution");
}
Environment.SetEnvironmentVariable("AEGIS_TEST_PROXY_AUTH", "do-not-print-test-secret");
try
{
    using var invalidCredentials = ExperimentalProxyLoopbackOptions.DeveloperCredentials("AEGIS_TEST_PROXY_AUTH");
    throw new InvalidOperationException("Invalid credentials were accepted.");
}
catch (ArgumentException error)
{
    Check(!error.ToString().Contains("do-not-print-test-secret", StringComparison.Ordinal), "credential errors do not expose environment contents");
}
Environment.SetEnvironmentVariable("AEGIS_TEST_PROXY_AUTH", "u:p");
using (var developerSecret = ExperimentalProxyLoopbackOptions.DeveloperCredentials("AEGIS_TEST_PROXY_AUTH"))
{
    foreach (var isConnect in new[] { false, true })
    {
        await using var target = new OriginFixture();
        await using var upstream = new ForwardingFixture(target.Port, requireAuthentication: true);
        await using var developer = LoopbackProxyGateway.StartDeveloper(new Uri($"http://127.0.0.1:{upstream.Port}"), developerSecret);
        using var client = new TcpClient();
        await client.ConnectAsync(developer.Endpoint.Address, developer.Endpoint.Port).WaitAsync(deadline);
        if (isConnect)
        {
            await Write(client.GetStream(), $"CONNECT 127.0.0.1:{target.Port} HTTP/1.1\r\nHost: 127.0.0.1:{target.Port}\r\nProxy-Authorization: Basic client-secret\r\nProxy-Connection: keep-alive\r\n\r\n");
            Check((await ReadHeader(client.GetStream()).WaitAsync(deadline)).StartsWith("HTTP/1.1 200"), "developer authenticated HTTP CONNECT");
            await Write(client.GetStream(), "GET /tunnel HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
        }
        else await Write(client.GetStream(), $"GET http://127.0.0.1:{target.Port}/forward HTTP/1.1\r\nHost: 127.0.0.1:{target.Port}\r\nConnection: close\r\nProxy-Authorization: Basic client-secret\r\nProxy-Connection: keep-alive\r\n\r\n");
        Check((await ReadHeader(client.GetStream()).WaitAsync(deadline)).StartsWith("HTTP/1.1 200"), "developer authenticated HTTP response");
        await target.WaitForCount(1).WaitAsync(deadline);
        Check(upstream.AcceptedAuthenticationCount == 1 && !upstream.ProxyConnectionHeaderSeen && !target.SensitiveHeaderSeen, "developer HTTP credentials reach proxy only");
    }
    foreach (var scheme in new[] { "socks5", "socks5h" })
    foreach (var isConnect in new[] { false, true })
    {
        await using var target = new OriginFixture();
        await using var upstream = new SocksFixture(target.Port, SocksMode.ValidAuthentication, acceptControlledHostname: true);
        await using var developer = LoopbackProxyGateway.StartDeveloper(new Uri($"{scheme}://127.0.0.1:{upstream.Port}"), developerSecret);
        using var client = new TcpClient();
        await client.ConnectAsync(developer.Endpoint.Address, developer.Endpoint.Port).WaitAsync(deadline);
        var host = LoopbackProxyGateway.ControlledFixtureHostname;
        if (isConnect)
        {
            await Write(client.GetStream(), $"CONNECT {host}:{target.Port} HTTP/1.1\r\nHost: {host}:{target.Port}\r\nProxy-Authorization: Basic client-secret\r\nProxy-Connection: keep-alive\r\n\r\n");
            Check((await ReadHeader(client.GetStream()).WaitAsync(deadline)).StartsWith("HTTP/1.1 200"), "developer SOCKS CONNECT established");
            await Write(client.GetStream(), "GET /tunnel HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
        }
        else await Write(client.GetStream(), $"GET http://{host}:{target.Port}/forward HTTP/1.1\r\nHost: {host}:{target.Port}\r\nConnection: close\r\nProxy-Authorization: Basic client-secret\r\nProxy-Connection: keep-alive\r\n\r\n");
        Check((await ReadHeader(client.GetStream()).WaitAsync(deadline)).StartsWith("HTTP/1.1 200"), "developer SOCKS response");
        await target.WaitForCount(1).WaitAsync(deadline);
        Check(upstream.SawControlledHostname && upstream.ConnectCount == 1 && !target.SensitiveHeaderSeen,
            "developer SOCKS authenticates and sends hostname to upstream without origin credentials");
    }
    // Chunk trailers are forwarded separately from the request header.
    var trailerListener = new TcpListener(IPAddress.Loopback, 0);
    trailerListener.Start();
    try
    {
        var port = ((IPEndPoint)trailerListener.LocalEndpoint).Port;
        await using var developer = LoopbackProxyGateway.StartDeveloper(new Uri($"http://127.0.0.1:{port}"), developerSecret);
        using var client = new TcpClient();
        await client.ConnectAsync(developer.Endpoint.Address, developer.Endpoint.Port).WaitAsync(deadline);
        var accepting = trailerListener.AcceptTcpClientAsync();
        await Write(client.GetStream(), "POST http://example.invalid/upload HTTP/1.1\r\nHost: example.invalid\r\nTransfer-Encoding: chunked\r\n\r\n1\r\nx\r\n0\r\nProxy-Authorization: trailer-secret\r\nProxy-Connection: keep-alive\r\nX-Trace: preserved\r\n\r\n");
        using var peer = await accepting.WaitAsync(deadline);
        _ = await ReadHeader(peer.GetStream()).WaitAsync(deadline);
        var body = await ReadHeader(peer.GetStream()).WaitAsync(deadline);
        Check(body.Contains("X-Trace: preserved", StringComparison.Ordinal) &&
            !body.Contains("trailer-secret", StringComparison.Ordinal) &&
            !body.Contains("Proxy-Connection", StringComparison.OrdinalIgnoreCase),
            "proxy fields in chunk trailers are removed while other trailers are preserved");
        await Write(peer.GetStream(), "HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n");
        Check((await ReadHeader(client.GetStream()).WaitAsync(deadline)).StartsWith("HTTP/1.1 200", StringComparison.Ordinal),
            "chunked request with filtered trailers completes");
    }
    finally { trailerListener.Stop(); }
    // Rejected credentials must never cause a direct connection to the origin.
    using var rejectedSecret = new Socks5FixtureCredentials("u"u8.ToArray(), "bad"u8.ToArray());
    foreach (var isConnect in new[] { false, true })
    {
        await using var target = new OriginFixture();
        await using var upstream = new ForwardingFixture(target.Port, requireAuthentication: true);
        await using var developer = LoopbackProxyGateway.StartDeveloper(new Uri($"http://127.0.0.1:{upstream.Port}"), rejectedSecret);
        using var client = new TcpClient();
        await client.ConnectAsync(developer.Endpoint.Address, developer.Endpoint.Port).WaitAsync(deadline);
        var request = isConnect ? $"CONNECT 127.0.0.1:{target.Port}" : $"GET http://127.0.0.1:{target.Port}/forward";
        await Write(client.GetStream(), $"{request} HTTP/1.1\r\nHost: 127.0.0.1:{target.Port}\r\n\r\n");
        var response = await ReadHeader(client.GetStream()).WaitAsync(deadline);
        Check(response.StartsWith("HTTP/1.1 502", StringComparison.Ordinal) &&
            upstream.RejectedAuthenticationCount == 1 && target.Count == 0 && !response.Contains("bad", StringComparison.Ordinal),
            "developer HTTP rejects invalid credentials without reaching the origin or exposing credentials");
    }
    // Informational responses must not hide a following proxy challenge.
    foreach (var isConnect in new[] { false, true })
    {
        await using var target = new OriginFixture();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            await using var developer = LoopbackProxyGateway.StartDeveloper(new Uri($"http://127.0.0.1:{port}"), developerSecret);
            using var client = new TcpClient();
            await client.ConnectAsync(developer.Endpoint.Address, developer.Endpoint.Port).WaitAsync(deadline);
            var accepting = listener.AcceptTcpClientAsync();
            var request = isConnect ? $"CONNECT 127.0.0.1:{target.Port}" : $"GET http://127.0.0.1:{target.Port}/forward";
            await Write(client.GetStream(), $"{request} HTTP/1.1\r\nHost: 127.0.0.1:{target.Port}\r\n\r\n");
            using var peer = await accepting.WaitAsync(deadline);
            _ = await ReadHeader(peer.GetStream()).WaitAsync(deadline);
            await Write(peer.GetStream(), "HTTP/1.1 100 Continue\r\n\r\nHTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=fixture\r\nContent-Length: 0\r\n\r\n");
            using var received = new MemoryStream();
            await client.GetStream().CopyToAsync(received).WaitAsync(deadline);
            var response = Encoding.ASCII.GetString(received.ToArray());
            Check(response.Contains("HTTP/1.1 502", StringComparison.Ordinal) &&
                !response.Contains("407", StringComparison.Ordinal) &&
                !response.Contains("Proxy-Authenticate", StringComparison.OrdinalIgnoreCase) && target.Count == 0,
                "developer HTTP suppresses a proxy challenge after an informational response");
        }
        finally { listener.Stop(); }
    }
    foreach (var isConnect in new[] { false, true })
    {
        await using var target = new OriginFixture();
        await using var upstream = new SocksFixture(target.Port, SocksMode.ValidAuthentication, acceptControlledHostname: true);
        await using var developer = LoopbackProxyGateway.StartDeveloper(new Uri($"socks5h://127.0.0.1:{upstream.Port}"), rejectedSecret);
        using var client = new TcpClient();
        await client.ConnectAsync(developer.Endpoint.Address, developer.Endpoint.Port).WaitAsync(deadline);
        var host = LoopbackProxyGateway.ControlledFixtureHostname;
        var request = isConnect ? $"CONNECT {host}:{target.Port}" : $"GET http://{host}:{target.Port}/forward";
        await Write(client.GetStream(), $"{request} HTTP/1.1\r\nHost: {host}:{target.Port}\r\n\r\n");
        var response = await ReadHeader(client.GetStream()).WaitAsync(deadline);
        Check(response.StartsWith("HTTP/1.1 502", StringComparison.Ordinal) && upstream.ConnectCount == 0 &&
            target.Count == 0 && !response.Contains("bad", StringComparison.Ordinal),
            "developer SOCKS rejects invalid credentials without reaching the origin or exposing credentials");
    }
}
Environment.SetEnvironmentVariable("AEGIS_TEST_PROXY_AUTH", null);

// Positive direct canary demonstrates that the origin recognizes a connection
// that was not opened by the upstream fixture.
using (var direct = new TcpClient())
{
    await direct.ConnectAsync(IPAddress.Loopback, origin.Port).WaitAsync(deadline);
    var directPort = ((IPEndPoint)direct.Client.LocalEndPoint!).Port;
    await Write(direct.GetStream(), "GET /canary HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
    var response = await ReadHeader(direct.GetStream()).WaitAsync(deadline);
    await origin.WaitForCount(1).WaitAsync(deadline);
    Check(response.StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "direct canary response");
    Check(origin.SourcePorts.Contains(directPort) && !proxy.SourcePorts.Contains(directPort), "direct canary observed independently");
}

using (var client = new TcpClient())
{
    await client.ConnectAsync(gateway.Endpoint.Address, gateway.Endpoint.Port).WaitAsync(deadline);
    await Write(client.GetStream(), $"GET http://127.0.0.1:{origin.Port}/forward HTTP/1.1\r\nHost: 127.0.0.1:{origin.Port}\r\nConnection: close\r\n\r\n");
    var response = await ReadHeader(client.GetStream()).WaitAsync(deadline);
    await origin.WaitForCount(2).WaitAsync(deadline);
    Check(response.StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "forward response");
    Check(proxy.ForwardCount == 1 && origin.SourcePorts.Intersect(proxy.SourcePorts).Any(), "forward proxy and origin observations match");
}

using (var client = new TcpClient())
{
    await client.ConnectAsync(gateway.Endpoint.Address, gateway.Endpoint.Port).WaitAsync(deadline);
    await Write(client.GetStream(), $"CONNECT 127.0.0.1:{origin.Port} HTTP/1.1\r\nHost: 127.0.0.1:{origin.Port}\r\n\r\n");
    var connect = await ReadHeader(client.GetStream()).WaitAsync(deadline);
    Check(connect.StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "CONNECT accepted by upstream");
    await Write(client.GetStream(), "GET /tunnel HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
    var response = await ReadHeader(client.GetStream()).WaitAsync(deadline);
    await origin.WaitForCount(3).WaitAsync(deadline);
    Check(response.StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "CONNECT byte tunnel delivered");
    Check(proxy.ConnectCount == 1 && origin.SourcePorts.Count(p => proxy.SourcePorts.Contains(p)) == 2, "CONNECT proxy and origin observations match");
}

var upstreamCountBeforeMalformed = proxy.ForwardCount + proxy.ConnectCount;
var originCountBeforeMalformed = origin.Count;
using (var unexpected = new TcpClient())
{
    await unexpected.ConnectAsync(gateway.Endpoint.Address, gateway.Endpoint.Port).WaitAsync(deadline);
    await Write(unexpected.GetStream(), $"GET http://127.0.0.1:{origin.Port}/unexpected HTTP/1.1\r\nHost: 127.0.0.1:{origin.Port}\r\n\r\n");
    Check((await ReadHeader(unexpected.GetStream()).WaitAsync(deadline)).StartsWith("HTTP/1.1 403", StringComparison.Ordinal),
        "unexpected fixture resource rejected without crashing observer");
    Check(proxy.UnexpectedRequestCount == 1 && origin.Count == originCountBeforeMalformed,
        "unexpected fixture resource counted without destination receipt");
}
using (var client = new TcpClient())
{
    await client.ConnectAsync(gateway.Endpoint.Address, gateway.Endpoint.Port).WaitAsync(deadline);
    await Write(client.GetStream(), $"CONNECT 127.1:{origin.Port} HTTP/1.1\r\nHost: 127.1:{origin.Port}\r\n\r\n");
    var response = await ReadHeaderOrEof(client.GetStream()).WaitAsync(deadline);
    Check(!response.StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "ambiguous CONNECT target rejected");
    Check(proxy.ForwardCount + proxy.ConnectCount == upstreamCountBeforeMalformed && origin.Count == originCountBeforeMalformed,
        "ambiguous target reached neither fixture endpoint");
}

foreach (var extra in new[] {
    "Content-Length: 0\r\nTransfer-Encoding: chunked\r\n",
    "Content-Length: 0\r\nContent-Length: 1\r\n",
    "Transfer-Encoding: chunked\r\n",
    "Proxy-Authorization: Basic c3ludGhldGljOnN5bnRoZXRpYw==\r\n",
    "Host: duplicate.invalid\r\n"
})
{
    using var malformed = new TcpClient();
    await malformed.ConnectAsync(gateway.Endpoint.Address, gateway.Endpoint.Port).WaitAsync(deadline);
    await Write(malformed.GetStream(), $"GET http://127.0.0.1:{origin.Port}/forward HTTP/1.1\r\nHost: 127.0.0.1:{origin.Port}\r\n{extra}\r\n");
    Check(!(await ReadHeaderOrEof(malformed.GetStream()).WaitAsync(deadline)).StartsWith("HTTP/1.1 200", StringComparison.Ordinal),
        "ambiguous or credential-bearing client header rejected");
}
Check(proxy.ForwardCount + proxy.ConnectCount == upstreamCountBeforeMalformed && origin.Count == originCountBeforeMalformed,
    "malformed client headers reached neither upstream nor destination");

// Dispose the actual upstream before the request; retain the known destination
// counter, so a gateway response alone is never used as a routing observation.
await proxy.StopAsync();
var before = origin.Count;
using (var client = new TcpClient())
{
    await client.ConnectAsync(gateway.Endpoint.Address, gateway.Endpoint.Port).WaitAsync(deadline);
    await Write(client.GetStream(), $"GET http://127.0.0.1:{origin.Port}/offline HTTP/1.1\r\nHost: 127.0.0.1:{origin.Port}\r\nConnection: close\r\n\r\n");
    var response = await ReadHeaderOrEof(client.GetStream()).WaitAsync(deadline);
    Check(!response.StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "offline upstream does not succeed");
    Check(origin.Count == before, "offline upstream produced no origin receipt before request completion");
}

foreach (var mode in new[] { SocksMode.NoAuthentication, SocksMode.ValidAuthentication, SocksMode.RejectAuthentication, SocksMode.MalformedResponse })
{
    await using var socks = new SocksFixture(origin.Port, mode);
    var authenticated = mode is SocksMode.ValidAuthentication or SocksMode.RejectAuthentication;
    var draft = new ProxyDraft(ProxyProtocol.Socks5, "127.0.0.1", socks.Port, authenticated,
        authenticated ? Guid.NewGuid() : null, "fixture", true);
    using var credentials = authenticated ? new Socks5FixtureCredentials("u"u8.ToArray(), "p"u8.ToArray()) : null;
    await using var socksGateway = LoopbackProxyGateway.Start(draft, [destination], credentials: credentials);
    var originBefore = origin.Count;
    using var client = new TcpClient();
    await client.ConnectAsync(socksGateway.Endpoint.Address, socksGateway.Endpoint.Port).WaitAsync(deadline);
    await Write(client.GetStream(), $"GET http://127.0.0.1:{origin.Port}/socks HTTP/1.1\r\nHost: 127.0.0.1:{origin.Port}\r\nConnection: close\r\n\r\n");
    var response = await ReadHeaderOrEof(client.GetStream()).WaitAsync(deadline);
    if (mode is SocksMode.NoAuthentication or SocksMode.ValidAuthentication)
    {
        await origin.WaitForCount(originBefore + 1).WaitAsync(deadline);
        Check(response.StartsWith("HTTP/1.1 200", StringComparison.Ordinal), $"SOCKS5 {mode} response");
        Check(socks.ConnectCount == 1 && origin.SourcePorts.Intersect(socks.SourcePorts).Any(), $"SOCKS5 {mode} upstream and origin evidence");
    }
    else
    {
        Check(!response.StartsWith("HTTP/1.1 200", StringComparison.Ordinal), $"SOCKS5 {mode} fails");
        Check(origin.Count == originBefore && socks.ConnectCount == 0, $"SOCKS5 {mode} has no origin receipt before request completion");
        if (mode == SocksMode.RejectAuthentication)
            Check(socksGateway.LastFailure == LoopbackProxyGateway.Failure.AuthenticationRejected, "SOCKS5 authentication exchange rejection observed");
    }
}

foreach (var valid in new[] { true, false })
{
    await using var authOrigin = new OriginFixture();
    await using var authProxy = new ForwardingFixture(authOrigin.Port, requireAuthentication: true);
    var draft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", authProxy.Port, true, Guid.NewGuid(), "fixture", true);
    using var credentials = new Socks5FixtureCredentials("u"u8.ToArray(), valid ? "p"u8.ToArray() : "wrong"u8.ToArray());
    await using var authGateway = LoopbackProxyGateway.Start(draft, [new IPEndPoint(IPAddress.Loopback, authOrigin.Port)], credentials: credentials);
    using var client = new TcpClient();
    await client.ConnectAsync(authGateway.Endpoint.Address, authGateway.Endpoint.Port).WaitAsync(deadline);
    await Write(client.GetStream(), $"GET http://127.0.0.1:{authOrigin.Port}/forward HTTP/1.1\r\nHost: 127.0.0.1:{authOrigin.Port}\r\nConnection: close\r\n\r\n");
    var response = await ReadHeaderOrEof(client.GetStream()).WaitAsync(deadline);
    if (valid)
    {
        await authOrigin.WaitForCount(1).WaitAsync(deadline);
        Check(response.StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "HTTP Basic accepted");
        Check(authProxy.AcceptedAuthenticationCount == 1 && authOrigin.SourcePorts.Intersect(authProxy.SourcePorts).Any(), "HTTP Basic upstream and destination independently matched");
        Check(!authOrigin.SensitiveHeaderSeen, "HTTP proxy credential not observed at destination");
    }
    else
    {
        Check(!response.StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "HTTP Basic rejection fails visibly");
        Check(authProxy.RejectedAuthenticationCount == 1 && authOrigin.Count == 0, "HTTP Basic rejection independently observed; no destination receipt through completion");
        Check(authGateway.LastFailure == LoopbackProxyGateway.Failure.Http407Observed, "HTTP 407 recorded without attributing its origin");
    }
}

// The destination can itself produce 407. The gateway must not claim that a
// forward-response 407 authenticates the proxy or identifies its origin.
await using (var challengeOrigin = new OriginFixture(reply407: true))
await using (var challengeProxy = new ForwardingFixture(challengeOrigin.Port))
{
    var challengeDestination = new IPEndPoint(IPAddress.Loopback, challengeOrigin.Port);
    var challengeDraft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", challengeProxy.Port, false, null, "fixture", true);
    await using var challengeGateway = LoopbackProxyGateway.Start(challengeDraft, [challengeDestination]);
    using var client = new TcpClient();
    await client.ConnectAsync(challengeGateway.Endpoint.Address, challengeGateway.Endpoint.Port).WaitAsync(deadline);
    await Write(client.GetStream(), $"GET http://127.0.0.1:{challengeOrigin.Port}/forward HTTP/1.1\r\nHost: 127.0.0.1:{challengeOrigin.Port}\r\nConnection: close\r\n\r\n");
    Check((await ReadHeaderOrEof(client.GetStream()).WaitAsync(deadline)).StartsWith("HTTP/1.1 502", StringComparison.Ordinal), "origin 407 fails closed");
    await challengeOrigin.WaitForCount(1).WaitAsync(deadline);
    Check(challengeProxy.ForwardCount == 1 && challengeOrigin.Count == 1 && challengeGateway.LastFailure == LoopbackProxyGateway.Failure.Http407Observed,
        "destination-originated 407 is an unattributed HTTP observation");
}

await using (var tunnelOrigin = new OriginFixture())
await using (var tunnelProxy = new ForwardingFixture(tunnelOrigin.Port, requireAuthentication: true))
{
    var draft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", tunnelProxy.Port, true, Guid.NewGuid(), "fixture", true);
    using var credentials = new Socks5FixtureCredentials("u"u8.ToArray(), "p"u8.ToArray());
    await using var authGateway = LoopbackProxyGateway.Start(draft, [new IPEndPoint(IPAddress.Loopback, tunnelOrigin.Port)], credentials: credentials);
    using var client = new TcpClient();
    await client.ConnectAsync(authGateway.Endpoint.Address, authGateway.Endpoint.Port).WaitAsync(deadline);
    await Write(client.GetStream(), $"CONNECT 127.0.0.1:{tunnelOrigin.Port} HTTP/1.1\r\nHost: 127.0.0.1:{tunnelOrigin.Port}\r\n\r\n");
    var response = await ReadHeader(client.GetStream()).WaitAsync(deadline);
    Check(response.StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "authenticated HTTP CONNECT accepted");
    await Write(client.GetStream(), "GET /tunnel HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
    response = await ReadHeader(client.GetStream()).WaitAsync(deadline);
    await tunnelOrigin.WaitForCount(1).WaitAsync(deadline);
    Check(response.StartsWith("HTTP/1.1 200", StringComparison.Ordinal) && tunnelProxy.AcceptedAuthenticationCount == 1 &&
        tunnelOrigin.SourcePorts.Intersect(tunnelProxy.SourcePorts).Count() == 1 && !tunnelOrigin.SensitiveHeaderSeen,
        "authenticated CONNECT matched upstream and destination without credential header at destination");
}

// A retained credential cannot be reused for a different profile, endpoint or
// saved revision. No sockets are opened for rejected bindings.
{
    var now = DateTimeOffset.UtcNow;
    var draft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", 12345, true, Guid.NewGuid(), "fixture", true);
    var configuration = new ProxyConfiguration(Guid.NewGuid(), Guid.NewGuid(), draft, 1, 1, now, now);
    using var credentials = new ProxyBoundCredentials(configuration, "u"u8.ToArray(), "p"u8.ToArray());
    foreach (var changed in new[]
    {
        configuration with { ProfileId = Guid.NewGuid() },
        configuration with { Revision = 2 },
        configuration with { Settings = draft with { Port = 12346 } },
        configuration with { Settings = draft with { CredentialId = Guid.NewGuid() } }
    })
    {
        var rejected = false;
        try { await using var unexpected = LoopbackProxyGateway.StartBound(changed, [new IPEndPoint(IPAddress.Loopback, 12347)], credentials); }
        catch (ArgumentException) { rejected = true; }
        Check(rejected, "mismatched proxy credential binding rejected");
    }
}

// Concurrent clients exercise distinct gateway connections. The origin and
// upstream both count each route; no browser or OS containment is implied.
await using (var concurrentOrigin = new OriginFixture())
await using (var concurrentProxy = new ForwardingFixture(concurrentOrigin.Port))
{
    var draft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", concurrentProxy.Port, false, null, "fixture", true);
    await using var concurrentGateway = LoopbackProxyGateway.Start(draft, [new IPEndPoint(IPAddress.Loopback, concurrentOrigin.Port)]);
    var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
    {
        using var client = new TcpClient();
        await client.ConnectAsync(concurrentGateway.Endpoint.Address, concurrentGateway.Endpoint.Port).WaitAsync(deadline);
        await Write(client.GetStream(), $"GET http://127.0.0.1:{concurrentOrigin.Port}/forward HTTP/1.1\r\nHost: 127.0.0.1:{concurrentOrigin.Port}\r\nConnection: close\r\n\r\n");
        return await ReadHeaderOrEof(client.GetStream()).WaitAsync(deadline);
    }));
    await concurrentOrigin.WaitForCount(4).WaitAsync(deadline);
    Check(responses.All(r => r.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)), "four concurrent gateway requests complete");
    Check(concurrentProxy.ForwardCount == 4 && concurrentOrigin.SourcePorts.Intersect(concurrentProxy.SourcePorts).Count() == 4,
        "four concurrent upstream and destination observations match");
}

OriginFixture? ipv6Origin = null;
try { ipv6Origin = new OriginFixture(IPAddress.IPv6Loopback); }
catch (SocketException) { Console.WriteLine("NOT_RUN IPv6 loopback listener unavailable; retry on an IPv6-enabled test host."); }
if (ipv6Origin is not null)
{
    await using (ipv6Origin)
    await using (var ipv6Proxy = new ForwardingFixture(ipv6Origin.Port, targetAddress: IPAddress.IPv6Loopback))
    {
        var draft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", ipv6Proxy.Port, false, null, "fixture", true);
        await using var ipv6Gateway = LoopbackProxyGateway.Start(draft, [new IPEndPoint(IPAddress.IPv6Loopback, ipv6Origin.Port)]);
        using var client = new TcpClient();
        await client.ConnectAsync(ipv6Gateway.Endpoint.Address, ipv6Gateway.Endpoint.Port).WaitAsync(deadline);
        await Write(client.GetStream(), $"GET http://[::1]:{ipv6Origin.Port}/forward HTTP/1.1\r\nHost: [::1]:{ipv6Origin.Port}\r\nConnection: close\r\n\r\n");
        var response = await ReadHeaderOrEof(client.GetStream()).WaitAsync(deadline);
        await ipv6Origin.WaitForCount(1).WaitAsync(deadline);
        Check(response.StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "IPv6 destination response");
        Check(ipv6Proxy.ForwardCount == 1 && ipv6Origin.SourcePorts.Intersect(ipv6Proxy.SourcePorts).Any(),
            "IPv6 destination and upstream independently matched");
        await using var ipv6Listener = LoopbackProxyGateway.Start(draft, [new IPEndPoint(IPAddress.IPv6Loopback, ipv6Origin.Port)], listenAddress: IPAddress.IPv6Loopback);
        using var v6Client = new TcpClient(AddressFamily.InterNetworkV6);
        await v6Client.ConnectAsync(ipv6Listener.Endpoint.Address, ipv6Listener.Endpoint.Port).WaitAsync(deadline);
        await Write(v6Client.GetStream(), $"GET http://[::1]:{ipv6Origin.Port}/forward HTTP/1.1\r\nHost: [::1]:{ipv6Origin.Port}\r\nConnection: close\r\n\r\n");
        var v6Response = await ReadHeaderOrEof(v6Client.GetStream()).WaitAsync(deadline);
        await ipv6Origin.WaitForCount(2).WaitAsync(deadline);
        Check(ipv6Listener.Endpoint.Address.Equals(IPAddress.IPv6Loopback) && v6Response.StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "IPv6 gateway listener reaches approved IPv6 destination");
        Check(ipv6Proxy.ForwardCount == 2 && ipv6Origin.SourcePorts.Intersect(ipv6Proxy.SourcePorts).Count() == 2, "IPv6 gateway route independently observed");
    }
}

// This reserved hostname is enabled only for a single approved fixture port.
// The test-owned upstream maps it directly to loopback and performs no DNS.
await using (var hostOrigin = new OriginFixture())
await using (var hostProxy = new ForwardingFixture(hostOrigin.Port, acceptControlledHostname: true))
{
    var hostDraft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", hostProxy.Port, false, null, "controlled hostname", true);
    var endpoint = new IPEndPoint(IPAddress.Loopback, hostOrigin.Port);
    await using var hostGateway = LoopbackProxyGateway.Start(hostDraft, [endpoint], controlledHostnamePort: hostOrigin.Port);
    using (var client = new TcpClient())
    {
        await client.ConnectAsync(hostGateway.Endpoint.Address, hostGateway.Endpoint.Port).WaitAsync(deadline);
        await Write(client.GetStream(), $"GET http://{LoopbackProxyGateway.ControlledFixtureHostname}:{hostOrigin.Port}/forward HTTP/1.1\r\nHost: {LoopbackProxyGateway.ControlledFixtureHostname}:{hostOrigin.Port}\r\n\r\n");
        Check((await ReadHeader(client.GetStream()).WaitAsync(deadline)).StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "controlled hostname HTTP forward succeeds");
    }
    await hostOrigin.WaitForCount(1).WaitAsync(deadline);
    Check(hostProxy.HostnameForwardCount == 1 && hostOrigin.SourcePorts.Intersect(hostProxy.SourcePorts).Count() == 1,
        "hostname passed intact to HTTP upstream and destination independently observed");
    using (var client = new TcpClient())
    {
        await client.ConnectAsync(hostGateway.Endpoint.Address, hostGateway.Endpoint.Port).WaitAsync(deadline);
        await Write(client.GetStream(), $"CONNECT {LoopbackProxyGateway.ControlledFixtureHostname}:{hostOrigin.Port} HTTP/1.1\r\nHost: {LoopbackProxyGateway.ControlledFixtureHostname}:{hostOrigin.Port}\r\n\r\n");
        Check((await ReadHeader(client.GetStream()).WaitAsync(deadline)).StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "controlled hostname CONNECT succeeds");
        await Write(client.GetStream(), "GET /tunnel HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
        Check((await ReadHeader(client.GetStream()).WaitAsync(deadline)).StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "controlled hostname CONNECT tunnel delivered");
    }
    await hostOrigin.WaitForCount(2).WaitAsync(deadline);
    Check(hostProxy.HostnameConnectCount == 1 && hostOrigin.SourcePorts.Intersect(hostProxy.SourcePorts).Count() == 2,
        "hostname passed intact to CONNECT upstream and destination independently observed");
    using (var client = new TcpClient())
    {
        await client.ConnectAsync(hostGateway.Endpoint.Address, hostGateway.Endpoint.Port).WaitAsync(deadline);
        await Write(client.GetStream(), $"GET http://not-approved.invalid:{hostOrigin.Port}/forward HTTP/1.1\r\nHost: not-approved.invalid:{hostOrigin.Port}\r\n\r\n");
        Check(!(await ReadHeaderOrEof(client.GetStream()).WaitAsync(deadline)).StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "unapproved hostname rejected");
    }
    Check(hostOrigin.Count == 2 && hostProxy.ForwardCount == 1 && hostProxy.ConnectCount == 1, "unapproved hostname never forwarded");
    await using var defaultGateway = LoopbackProxyGateway.Start(hostDraft, [endpoint]);
    using (var client = new TcpClient())
    {
        await client.ConnectAsync(defaultGateway.Endpoint.Address, defaultGateway.Endpoint.Port).WaitAsync(deadline);
        await Write(client.GetStream(), $"GET http://{LoopbackProxyGateway.ControlledFixtureHostname}:{hostOrigin.Port}/forward HTTP/1.1\r\nHost: {LoopbackProxyGateway.ControlledFixtureHostname}:{hostOrigin.Port}\r\n\r\n");
        Check(!(await ReadHeaderOrEof(client.GetStream()).WaitAsync(deadline)).StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "controlled hostname is opt-in");
    }
}

await using (var hostOrigin = new OriginFixture())
await using (var hostSocks = new SocksFixture(hostOrigin.Port, SocksMode.ValidAuthentication, acceptControlledHostname: true))
{
    var draft = new ProxyDraft(ProxyProtocol.Socks5, "127.0.0.1", hostSocks.Port, true, Guid.NewGuid(), "controlled hostname", true);
    using var secret = new Socks5FixtureCredentials("u"u8.ToArray(), "p"u8.ToArray());
    await using var hostGateway = LoopbackProxyGateway.Start(draft, [new IPEndPoint(IPAddress.Loopback, hostOrigin.Port)], credentials: secret, controlledHostnamePort: hostOrigin.Port);
    using var client = new TcpClient();
    await client.ConnectAsync(hostGateway.Endpoint.Address, hostGateway.Endpoint.Port).WaitAsync(deadline);
    await Write(client.GetStream(), $"GET http://{LoopbackProxyGateway.ControlledFixtureHostname}:{hostOrigin.Port}/forward HTTP/1.1\r\nHost: {LoopbackProxyGateway.ControlledFixtureHostname}:{hostOrigin.Port}\r\n\r\n");
    Check((await ReadHeader(client.GetStream()).WaitAsync(deadline)).StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "authenticated SOCKS5 controlled hostname succeeds");
    await hostOrigin.WaitForCount(1).WaitAsync(deadline);
    Check(hostSocks.SawControlledHostname && hostOrigin.SourcePorts.Intersect(hostSocks.SourcePorts).Count() == 1,
        "SOCKS5 domain address and independent destination receipt observed");
}

// A test-owned upstream accepts but does not respond. This exercises the
// handshake deadline without external network traffic or DNS.
{
    var stalled = new TcpListener(IPAddress.Loopback, 0);
    stalled.Start();
    try
    {
        var port = ((IPEndPoint)stalled.LocalEndpoint).Port;
        var draft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", port, false, null, "stall fixture", true);
        await using var limited = LoopbackProxyGateway.Start(draft, [new IPEndPoint(IPAddress.Loopback, 12347)], connectTimeout: TimeSpan.FromMilliseconds(300));
        using var client = new TcpClient();
        await client.ConnectAsync(limited.Endpoint.Address, limited.Endpoint.Port).WaitAsync(deadline);
        await Write(client.GetStream(), "GET http://127.0.0.1:12347/ HTTP/1.1\r\nHost: 127.0.0.1:12347\r\n\r\n");
        using var upstream = await stalled.AcceptTcpClientAsync().WaitAsync(deadline);
        var reply = await ReadHeaderOrEof(client.GetStream()).WaitAsync(deadline);
        Check(reply.StartsWith("HTTP/1.1 502", StringComparison.Ordinal) && limited.LastFailure == LoopbackProxyGateway.Failure.Timeout,
            "stalled upstream handshake times out with explicit failure");
    }
    finally { stalled.Stop(); }
}

// Dispose while a handshake is outstanding: shutdown cancels it rather than
// waiting for the normal deadline. No forceful cleanup of other processes.
{
    var stalled = new TcpListener(IPAddress.Loopback, 0);
    stalled.Start();
    try
    {
        var port = ((IPEndPoint)stalled.LocalEndpoint).Port;
        var draft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", port, false, null, "shutdown fixture", true);
        var closing = LoopbackProxyGateway.Start(draft, [new IPEndPoint(IPAddress.Loopback, 12347)]);
        using var client = new TcpClient();
        await client.ConnectAsync(closing.Endpoint.Address, closing.Endpoint.Port).WaitAsync(deadline);
        await Write(client.GetStream(), "GET http://127.0.0.1:12347/ HTTP/1.1\r\nHost: 127.0.0.1:12347\r\n\r\n");
        using var upstream = await stalled.AcceptTcpClientAsync().WaitAsync(deadline);
        await closing.DisposeAsync().AsTask().WaitAsync(deadline);
        Check(!closing.IsRunning, "shutdown with active upstream handshake completes");
        await closing.DisposeAsync().AsTask().WaitAsync(deadline);
        Check(!closing.IsRunning, "repeated gateway shutdown remains idempotent");
    }
    finally { stalled.Stop(); }
}

// Two independent gateway instances use distinct upstream listeners,
// credentials and destinations. This does not establish browser profile or
// process isolation; it tests only these routing contexts.
await using (var originA = new OriginFixture())
await using (var originB = new OriginFixture())
await using (var proxyA = new ForwardingFixture(originA.Port, requireAuthentication: true, expectedUserPassword: "a:one"))
await using (var proxyB = new ForwardingFixture(originB.Port, requireAuthentication: true, expectedUserPassword: "b:two"))
{
    using var secretA = new Socks5FixtureCredentials("a"u8.ToArray(), "one"u8.ToArray());
    using var secretB = new Socks5FixtureCredentials("b"u8.ToArray(), "two"u8.ToArray());
    var draftA = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", proxyA.Port, true, Guid.NewGuid(), "fixture A", true);
    var draftB = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", proxyB.Port, true, Guid.NewGuid(), "fixture B", true);
    await using var gatewayA = LoopbackProxyGateway.Start(draftA, [new IPEndPoint(IPAddress.Loopback, originA.Port)], credentials: secretA);
    await using var gatewayB = LoopbackProxyGateway.Start(draftB, [new IPEndPoint(IPAddress.Loopback, originB.Port)], credentials: secretB);
    async Task<string> Send(LoopbackProxyGateway instance, int targetPort)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(instance.Endpoint.Address, instance.Endpoint.Port).WaitAsync(deadline);
        await Write(client.GetStream(), $"GET http://127.0.0.1:{targetPort}/forward HTTP/1.1\r\nHost: 127.0.0.1:{targetPort}\r\nConnection: close\r\n\r\n");
        return await ReadHeaderOrEof(client.GetStream()).WaitAsync(deadline);
    }
    var responses = await Task.WhenAll(Send(gatewayA, originA.Port), Send(gatewayB, originB.Port));
    await Task.WhenAll(originA.WaitForCount(1), originB.WaitForCount(1)).WaitAsync(deadline);
    Check(responses.All(r => r.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)), "two independent gateway contexts delivered");
    Check(proxyA.AcceptedAuthenticationCount == 1 && proxyB.AcceptedAuthenticationCount == 1 &&
          originA.SourcePorts.Intersect(proxyA.SourcePorts).Count() == 1 && originB.SourcePorts.Intersect(proxyB.SourcePorts).Count() == 1 &&
          !originA.SensitiveHeaderSeen && !originB.SensitiveHeaderSeen,
        "independent upstream credentials and destination observations matched");
    var crossed = await Task.WhenAll(Send(gatewayA, originB.Port), Send(gatewayB, originA.Port));
    Check(crossed.All(r => !r.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)) && originA.Count == 1 && originB.Count == 1 &&
          proxyA.ForwardCount == 1 && proxyB.ForwardCount == 1, "cross-context destinations rejected before upstream forwarding");
}

await StandardProfileProxyTests.RunAllAsync(Check);
await WebView2HardeningAndRegionalQaTests.RunAllAsync(Check);

Console.WriteLine($"GATEWAY_LOOPBACK_CHECKS={checks}");

static Task Write(Stream stream, string text) => stream.WriteAsync(Encoding.ASCII.GetBytes(text)).AsTask();
static async Task<string> ReadHeaderOrEof(Stream stream)
{
    var bytes = new List<byte>();
    var single = new byte[1];
    while (bytes.Count < 16384)
    {
        if (await stream.ReadAsync(single) == 0) break;
        bytes.Add(single[0]);
        var n = bytes.Count;
        if (n >= 4 && bytes[n - 4] == 13 && bytes[n - 3] == 10 && bytes[n - 2] == 13 && bytes[n - 1] == 10) break;
    }
    return Encoding.ASCII.GetString(bytes.ToArray());
}
static async Task<string> ReadHeader(Stream stream)
{
    var result = await ReadHeaderOrEof(stream);
    if (!result.EndsWith("\r\n\r\n", StringComparison.Ordinal)) throw new IOException("Incomplete fixture header.");
    return result;
}

static async Task CheckMultiSocksFixture()
{
    var deadline = TimeSpan.FromSeconds(10);
    await using var destination = new OriginFixture();
    await using var upstream = new MultiSocksFixture(destination.Port);
    for (var index = 0; index < 2; index++)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, upstream.Port).WaitAsync(deadline);
        var stream = client.GetStream();
        await stream.WriteAsync(new byte[] { 5, 1, 2 });
        var method = new byte[2]; await stream.ReadExactlyAsync(method).AsTask().WaitAsync(deadline);
        if (!method.AsSpan().SequenceEqual(new byte[] { 5, 2 })) throw new IOException("SOCKS method mismatch.");
        await stream.WriteAsync(new byte[] { 1, 1, (byte)'u', 1, (byte)'p' });
        var auth = new byte[2]; await stream.ReadExactlyAsync(auth).AsTask().WaitAsync(deadline);
        if (!auth.AsSpan().SequenceEqual(new byte[] { 1, 0 })) throw new IOException("SOCKS authentication failed.");
        await stream.WriteAsync(new byte[] { 5, 1, 0, 1, 127, 0, 0, 1, (byte)(destination.Port >> 8), (byte)destination.Port });
        var response = new byte[10]; await stream.ReadExactlyAsync(response).AsTask().WaitAsync(deadline);
        if (response[0] != 5 || response[1] != 0) throw new IOException("SOCKS connection failed.");
        await Write(stream, "GET /forward HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
        if (!(await ReadHeader(stream).WaitAsync(deadline)).StartsWith("HTTP/1.1 200", StringComparison.Ordinal)) throw new IOException("SOCKS destination response failed.");
        await destination.WaitForCount(index + 1).WaitAsync(deadline);
    }
    if (upstream.AcceptedAuthenticationCount != 2 || destination.SourcePorts.Intersect(upstream.SourcePorts).Count() != 2 || destination.SensitiveHeaderSeen)
        throw new InvalidOperationException("Independent multi-connection SOCKS observations failed.");
    using (var wrongCredentials = new TcpClient())
    {
        await wrongCredentials.ConnectAsync(IPAddress.Loopback, upstream.Port).WaitAsync(deadline);
        var stream = wrongCredentials.GetStream();
        await stream.WriteAsync(new byte[] { 5, 1, 2 });
        var method = new byte[2]; await stream.ReadExactlyAsync(method).AsTask().WaitAsync(deadline);
        await stream.WriteAsync(new byte[] { 1, 1, (byte)'u', 1, (byte)'x' });
        var auth = new byte[2]; await stream.ReadExactlyAsync(auth).AsTask().WaitAsync(deadline);
        if (!method.AsSpan().SequenceEqual(new byte[] { 5, 2 }) || !auth.AsSpan().SequenceEqual(new byte[] { 1, 1 }))
            throw new InvalidOperationException("Wrong synthetic password was not rejected.");
    }
    using (var wrongDestination = new TcpClient())
    {
        await wrongDestination.ConnectAsync(IPAddress.Loopback, upstream.Port).WaitAsync(deadline);
        var stream = wrongDestination.GetStream();
        await stream.WriteAsync(new byte[] { 5, 1, 2 });
        var method = new byte[2]; await stream.ReadExactlyAsync(method).AsTask().WaitAsync(deadline);
        await stream.WriteAsync(new byte[] { 1, 1, (byte)'u', 1, (byte)'p' });
        var auth = new byte[2]; await stream.ReadExactlyAsync(auth).AsTask().WaitAsync(deadline);
        await stream.WriteAsync(new byte[] { 5, 1, 0, 1, 127, 0, 0, 2, (byte)(destination.Port >> 8), (byte)destination.Port });
        var reply = new byte[10]; await stream.ReadExactlyAsync(reply).AsTask().WaitAsync(deadline);
        if (!method.AsSpan().SequenceEqual(new byte[] { 5, 2 }) || !auth.AsSpan().SequenceEqual(new byte[] { 1, 0 }) || reply[0] != 5 || reply[1] == 0)
            throw new InvalidOperationException("Unapproved synthetic destination was not rejected.");
    }
    if (destination.Count != 2 || upstream.SourcePorts.Length != 2) throw new InvalidOperationException("Rejected traffic reached the destination.");
    Console.WriteLine("MULTI_SOCKS_FIXTURE_CHECKS=4");
}

static async Task RunMainForm(string executable, bool switchTest, bool unavailableReplacement = false)
{
    if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable)) throw new ArgumentException("An existing absolute application executable is required.");
    var deadline = TimeSpan.FromSeconds(30);
    await using var origin = new OriginFixture();
    await using var proxy = new ForwardingFixture(origin.Port);
    await using var alternateProxy = switchTest ? new ForwardingFixture(origin.Port) : null;
    using (var canary = new TcpClient())
    {
        await canary.ConnectAsync(IPAddress.Loopback, origin.Port).WaitAsync(deadline);
        var source = ((IPEndPoint)canary.Client.LocalEndPoint!).Port;
        await Write(canary.GetStream(), "GET /canary HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
        await ReadHeader(canary.GetStream()).WaitAsync(deadline);
        if (!origin.SourcePorts.Contains(source) || proxy.SourcePorts.Contains(source)) throw new Exception("Direct-route canary not independently observed.");
        Console.WriteLine($"PASS direct-route canary utc={DateTimeOffset.UtcNow:O}");
    }
    var start = new ProcessStartInfo(executable) { UseShellExecute = false };
    var profileId = Guid.NewGuid();
    var profilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AegisBrowser-WebView2-Experimental", profileId.ToString("N"));
    if (Directory.Exists(profilePath) || File.Exists(profilePath)) throw new InvalidOperationException("Synthetic profile collision.");
    start.ArgumentList.Add("--engine=webview2-main");
    start.ArgumentList.Add("--qualification-profile=" + profileId.ToString("D"));
    start.Environment["AEGIS_EXPERIMENTAL_PROXY_UPSTREAM_PORT"] = proxy.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
    start.Environment["AEGIS_EXPERIMENTAL_PROXY_DESTINATION_PORT"] = origin.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
    if (alternateProxy is not null)
        start.Environment["AEGIS_EXPERIMENTAL_PROXY_ALTERNATE_UPSTREAM_PORT"] = alternateProxy.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
    using var changed = new AutoResetEvent(false);
    AutomationEventHandler opened = (_, _) => changed.Set();
    StructureChangedEventHandler structure = (_, _) => changed.Set();
    AutomationPropertyChangedEventHandler property = (_, _) => changed.Set();
    Automation.AddAutomationEventHandler(WindowPattern.WindowOpenedEvent, AutomationElement.RootElement, TreeScope.Children, opened);
    Automation.AddStructureChangedEventHandler(AutomationElement.RootElement, TreeScope.Subtree, structure);
    Automation.AddAutomationPropertyChangedEventHandler(AutomationElement.RootElement, TreeScope.Subtree, property, AutomationElement.NameProperty);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Application process did not start.");
    Console.WriteLine($"OBSERVED application pid={process.Id} startUtc={process.StartTime.ToUniversalTime():O} syntheticProfile={profileId:D}");
    AutomationElement? window = null;
    try
    {
        await WaitUntil(() =>
        {
            process.Refresh();
            if (process.MainWindowHandle == IntPtr.Zero) return false;
            window = AutomationElement.FromHandle(process.MainWindowHandle);
            return window is not null && window.Current.ProcessId == process.Id &&
                Find(window, "Qualification one", ControlType.Document) is not null;
        });
        await origin.WaitForCount(2).WaitAsync(deadline);
        if (proxy.ForwardCount < 1 || origin.SourcePorts.Intersect(proxy.SourcePorts).Count() < 1)
            throw new InvalidOperationException("Initial gateway probe was not independently observed.");
        Console.WriteLine($"PASS startup gateway fixture response independently observed utc={DateTimeOffset.UtcNow:O}");
        var initialProxyCount = proxy.ForwardCount;
        var initialOriginCount = origin.Count;
        var more = Find(window!, "More browser actions", ControlType.Button) ?? throw new InvalidOperationException("More button unavailable.");
        ((InvokePattern)more.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        AutomationElement? item = null;
        await WaitUntil(() =>
        {
            item = Find(AutomationElement.RootElement, "Experimental loopback proxy test", ControlType.MenuItem);
            return item is not null && item.Current.ProcessId == process.Id && item.Current.IsEnabled;
        });
        ((InvokePattern)item!.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        await origin.WaitForCount(initialOriginCount + 1).WaitAsync(deadline);
        if (proxy.ForwardCount <= initialProxyCount || origin.SourcePorts.Count(p => proxy.SourcePorts.Contains(p)) <= initialProxyCount)
            throw new InvalidOperationException("Independent proxy and destination evidence does not match.");
        Console.WriteLine($"PASS integrated MainForm HTTP route, upstream and destination independently observed utc={DateTimeOffset.UtcNow:O}");
        await WaitUntil(() => HasStatus(window!, "Proxy fixture HTTP status: 200"));
        if (unavailableReplacement && alternateProxy is not null)
        {
            // Close only the test-owned alternate fixture and confirm its
            // loopback port refuses connections before asking the application
            // to switch. A different response is inconclusive, not a pass.
            await alternateProxy.StopAsync();
            using (var unavailableCanary = new TcpClient())
            {
                try
                {
                    await unavailableCanary.ConnectAsync(IPAddress.Loopback, alternateProxy.Port).WaitAsync(deadline);
                    throw new InvalidOperationException("Replacement port unexpectedly accepts connections.");
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused) { }
            }
            Console.WriteLine($"PASS replacement fixture loopback connection refused utc={DateTimeOffset.UtcNow:O}");
            var beforeSwitchProxyCount = proxy.ForwardCount;
            var beforeSwitchOriginCount = origin.Count;
            await InvokeMenu("Switch experimental loopback proxy");
            await WaitUntil(() => HasStatus(window!, "Proxy switch blocked: replacement fixture is unavailable."));
            if (Find(window!, "Qualification one", ControlType.Document) is not null)
                throw new InvalidOperationException("A synthetic document remains after the blocked transition.");
            await InvokeMenu("Experimental loopback proxy test");
            await Task.Delay(TimeSpan.FromSeconds(2));
            if (origin.Count != beforeSwitchOriginCount || proxy.ForwardCount != beforeSwitchProxyCount)
                throw new InvalidOperationException("A request was observed after the blocked transition.");
            Console.WriteLine($"PASS replacement unavailable: blocked status, no synthetic document or fixture receipt after navigation request utc={DateTimeOffset.UtcNow:O}");
        }
        else if (alternateProxy is not null)
        {
            var firstProxyCount = proxy.ForwardCount;
            var beforeSwitchOriginCount = origin.Count;
            // The fixture response is empty and the UIA tab can be transiently
            // absent. Require the fresh synthetic document after switching and
            // independent observations on the alternate route instead.
            await InvokeMenu("Switch experimental loopback proxy");
            await WaitUntil(() => Find(window!, "Qualification one", ControlType.Document) is not null);
            await origin.WaitForCount(beforeSwitchOriginCount + 1).WaitAsync(deadline); // Switch health check through alternate upstream.
            await InvokeMenu("Experimental loopback proxy test");
            await origin.WaitForCount(beforeSwitchOriginCount + 2).WaitAsync(deadline);
            if (proxy.ForwardCount != firstProxyCount || alternateProxy.ForwardCount < 2 ||
                origin.SourcePorts.Intersect(alternateProxy.SourcePorts).Count() < 2)
                throw new InvalidOperationException("Switch route did not independently match alternate proxy and destination.");
            await WaitUntil(() => HasStatus(window!, "Proxy fixture HTTP status: 200"));
            Console.WriteLine($"PASS integrated MainForm switch A to B independently observed utc={DateTimeOffset.UtcNow:O}");
            // The remaining offline check targets the active alternate upstream.
            await alternateProxy.StopAsync();
        }
        else await proxy.StopAsync();
        if (!unavailableReplacement)
        {
            var beforeOffline = origin.Count;
            ((InvokePattern)more.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            item = null;
            await WaitUntil(() =>
            {
                item = Find(AutomationElement.RootElement, "Experimental loopback proxy test", ControlType.MenuItem);
                return item is not null && item.Current.ProcessId == process.Id && item.Current.IsEnabled;
            });
            ((InvokePattern)item!.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            await WaitUntil(() => HasStatus(window!, "Proxy fixture HTTP status: 502") || HasStatus(window!, "Proxy fixture navigation failed:"));
            if (origin.Count != beforeOffline) throw new InvalidOperationException("Origin received an unexpected request while the upstream was offline.");
            Console.WriteLine($"PASS integrated MainForm upstream unavailable visibly failed; no destination receipt through navigation completion utc={DateTimeOffset.UtcNow:O}");
        }
        if (!process.CloseMainWindow()) throw new InvalidOperationException("Normal application close was not requested.");
        await process.WaitForExitAsync().WaitAsync(deadline);
        if (process.ExitCode != 0) throw new InvalidOperationException("Application exited with an error.");
        Console.WriteLine($"PASS integrated MainForm normal shutdown exit=0 utc={DateTimeOffset.UtcNow:O}");
        using var lockProbe = new FileStream(Path.Combine(profilePath, ".profile.lock"), FileMode.Open, FileAccess.Read, FileShare.None);
        Console.WriteLine($"PASS integrated MainForm profile lock available after process exit (OS release is also possible) utc={DateTimeOffset.UtcNow:O}");
    }
    finally
    {
        Automation.RemoveAutomationEventHandler(WindowPattern.WindowOpenedEvent, AutomationElement.RootElement, opened);
        Automation.RemoveStructureChangedEventHandler(AutomationElement.RootElement, structure);
        Automation.RemoveAutomationPropertyChangedEventHandler(AutomationElement.RootElement, property);
        if (!process.HasExited) Console.WriteLine($"INCONCLUSIVE application pid={process.Id} left running after observation failure; no additional close or termination requested. Loopback fixtures stop when this observer exits.");
    }

    async Task WaitUntil(Func<bool> predicate)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            if (process.HasExited) throw new InvalidOperationException("Application exited before the expected UI event.");
            if (await Task.Run(predicate).WaitAsync(TimeSpan.FromSeconds(10))) return;
            var remaining = deadline - watch.Elapsed;
            if (remaining <= TimeSpan.Zero || !await Task.Run(() => changed.WaitOne(remaining))) throw new TimeoutException("Expected UI event was not observed.");
        }
    }
    async Task InvokeMenu(string name)
    {
        var more = Find(window!, "More browser actions", ControlType.Button) ?? throw new InvalidOperationException("More button unavailable.");
        ((InvokePattern)more.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        AutomationElement? item = null;
        await WaitUntil(() =>
        {
            item = Find(AutomationElement.RootElement, name, ControlType.MenuItem);
            return item is not null && item.Current.ProcessId == process.Id && item.Current.IsEnabled;
        });
        ((InvokePattern)item!.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }
    static AutomationElement? Find(AutomationElement parent, string name, ControlType type) =>
        parent.FindFirst(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.NameProperty, name),
            new PropertyCondition(AutomationElement.ControlTypeProperty, type)));
    static bool HasStatus(AutomationElement parent, string prefix)
    {
        foreach (AutomationElement item in parent.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)))
        {
            try { if ((item.Current.Name ?? "").StartsWith(prefix, StringComparison.Ordinal)) return true; }
            catch (ElementNotAvailableException) { /* UI tree changed while it was being observed. */ }
        }
        return false;
    }
}

static async Task RunSettings(string executable, bool useSocks = false, bool useIpv6Upstream = false, bool rejectCredentials = false, bool useIpv6GatewayAndDestination = false)
{
    if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable)) throw new ArgumentException("An existing absolute application executable is required.");
    if (useSocks && useIpv6Upstream) throw new ArgumentException("Select one fixture mode.");
    var deadline = TimeSpan.FromSeconds(40);
    var destinationAddress = useIpv6GatewayAndDestination ? IPAddress.IPv6Loopback : IPAddress.Loopback;
    await using var origin = new OriginFixture(destinationAddress, markResponses: true);
    await using var proxy = useSocks ? null : new ForwardingFixture(origin.Port, requireAuthentication: true,
        targetAddress: destinationAddress, listenAddress: useIpv6Upstream ? IPAddress.IPv6Loopback : IPAddress.Loopback);
    await using var socks = useSocks ? new MultiSocksFixture(origin.Port) : null;
    int upstreamPort = socks?.Port ?? proxy!.Port;
    int AuthenticatedCount() => socks?.AcceptedAuthenticationCount ?? proxy!.AcceptedAuthenticationCount;
    int[] UpstreamSourcePorts() => socks?.SourcePorts ?? proxy!.SourcePorts;
    using (var canary = new TcpClient(destinationAddress.AddressFamily))
    {
        await canary.ConnectAsync(destinationAddress, origin.Port).WaitAsync(deadline);
        var source = ((IPEndPoint)canary.Client.LocalEndPoint!).Port;
        await Write(canary.GetStream(), "GET /canary HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
        await ReadHeader(canary.GetStream()).WaitAsync(deadline);
        if (!origin.SourcePorts.Contains(source) || UpstreamSourcePorts().Contains(source)) throw new InvalidOperationException("Direct-route canary was not independently observed.");
        Console.WriteLine($"PASS settings direct-route canary utc={DateTimeOffset.UtcNow:O}");
    }
    var profileId = Guid.NewGuid();
    var profilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AegisBrowser-WebView2-Experimental", profileId.ToString("N"));
    if (Directory.Exists(profilePath) || File.Exists(profilePath)) throw new InvalidOperationException("Synthetic profile collision.");
    var start = new ProcessStartInfo(executable) { UseShellExecute = false };
    start.ArgumentList.Add("--engine=webview2-main");
    start.ArgumentList.Add("--qualification-profile=" + profileId.ToString("D"));
    start.Environment["AEGIS_EXPERIMENTAL_PROXY_DESTINATION_PORT"] = origin.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
    if (useIpv6GatewayAndDestination)
    {
        start.Environment["AEGIS_EXPERIMENTAL_PROXY_GATEWAY_IPV6"] = "1";
        start.Environment["AEGIS_EXPERIMENTAL_PROXY_DESTINATION_IPV6"] = "1";
    }
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Application process did not start.");
    Console.WriteLine($"OBSERVED settings application pid={process.Id} startUtc={process.StartTime.ToUniversalTime():O} syntheticProfile={profileId:D}");
    AutomationElement? window = null;
    AutomationElement? dialog = null;
    var uiaUncertain = false;
    try
    {
        await WaitUntil("initial document", () =>
        {
            process.Refresh();
            if (process.MainWindowHandle == IntPtr.Zero) return false;
            window = AutomationElement.FromHandle(process.MainWindowHandle);
            return window is not null && window.Current.ProcessId == process.Id && Find(window, "Qualification one", ControlType.Document) is not null;
        });
        await OpenSettings();
        await UiActionAsync("populate synthetic settings", () =>
        {
            if (useSocks)
            {
                var protocol = Find(dialog!, "Proxy type", ControlType.ComboBox) ?? throw new InvalidOperationException("Proxy type unavailable.");
                ((ExpandCollapsePattern)protocol.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand();
                var option = Find(AutomationElement.RootElement, "SOCKS5", ControlType.ListItem) ?? throw new InvalidOperationException("SOCKS5 choice unavailable.");
                if (option.Current.ProcessId != process.Id) throw new InvalidOperationException("Unexpected SOCKS5 choice owner.");
                ((SelectionItemPattern)option.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            }
            var host = Find(dialog!, "Proxy hostname or IP", ControlType.Edit) ?? throw new InvalidOperationException("Proxy host input unavailable.");
            ((ValuePattern)host.GetCurrentPattern(ValuePattern.Pattern)).SetValue(useIpv6Upstream ? "::1" : "127.0.0.1");
            var port = Find(dialog!, "Proxy port", ControlType.Spinner) ?? throw new InvalidOperationException("Proxy port input unavailable.");
            if (port.TryGetCurrentPattern(RangeValuePattern.Pattern, out var range))
                ((RangeValuePattern)range).SetValue(upstreamPort);
            else
            {
                var edit = port.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit))
                    ?? throw new InvalidOperationException("Proxy port editor unavailable.");
                ((ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern)).SetValue(upstreamPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            var auth = Find(dialog!, "Proxy requires authentication", ControlType.CheckBox) ?? throw new InvalidOperationException("Proxy authentication option unavailable.");
            var toggle = (TogglePattern)auth.GetCurrentPattern(TogglePattern.Pattern);
            if (toggle.Current.ToggleState != ToggleState.On) toggle.Toggle();
            var user = Find(dialog!, "New proxy username", ControlType.Edit) ?? throw new InvalidOperationException("Synthetic username input unavailable.");
            var password = Find(dialog!, "New proxy password", ControlType.Edit) ?? throw new InvalidOperationException("Synthetic password input unavailable.");
            ((ValuePattern)user.GetCurrentPattern(ValuePattern.Pattern)).SetValue("u");
            ((ValuePattern)password.GetCurrentPattern(ValuePattern.Pattern)).SetValue(rejectCredentials ? "q" : "p");
        });
        await InvokeButtonAsync(dialog!, "Save proxy configuration");
        await WaitUntil("saved configuration", () => Find(dialog!, "Test proxy connection", ControlType.Button)?.Current.IsEnabled == true);
        Console.WriteLine($"PASS settings saved authenticated synthetic proxy utc={DateTimeOffset.UtcNow:O}");
        if (rejectCredentials)
        {
            var before = origin.Count;
            await InvokeButtonAsync(dialog!, "Test proxy connection");
            await WaitUntil("rejected test", () => socks!.RejectedAuthenticationCount >= 1 && Find(dialog!, "Apply proxy", ControlType.Button)?.Current.IsEnabled == true);
            await InvokeButtonAsync(dialog!, "Apply proxy");
            await WaitUntil("rejected apply", () => socks!.RejectedAuthenticationCount >= 2 && Find(dialog!, "Apply proxy", ControlType.Button)?.Current.IsEnabled == true);
            await Task.Delay(TimeSpan.FromSeconds(2));
            if (origin.Count != before || socks!.AcceptedAuthenticationCount != 0 ||
                Find(window!, "Qualification one", ControlType.Document) is not null)
                throw new InvalidOperationException("Invalid authentication did not remain in the expected blocked state.");
            Console.WriteLine("PASS synthetic SOCKS authentication rejected for Test and Apply; no fixture destination receipt or synthetic document during the bounded observation");
            await InvokeButtonAsync(dialog!, "Close proxy settings"); dialog = null;
            if (!await RequestNormalCloseAsync()) throw new InvalidOperationException("Normal application close was not requested.");
            await process.WaitForExitAsync().WaitAsync(deadline);
            if (process.ExitCode != 0) throw new InvalidOperationException("Application exited with an error.");
            Console.WriteLine("PASS invalid-auth application exited normally with code zero");
            return;
        }
        await InvokeButtonAsync(dialog!, "Test proxy connection");
        await origin.WaitForCount(2).WaitAsync(deadline);
        await WaitUntil("test route settled", () => AuthenticatedCount() == 1 && Find(dialog!, "Apply proxy", ControlType.Button)?.Current.IsEnabled == true);
        if (origin.SourcePorts.Intersect(UpstreamSourcePorts()).Count() != 1 || origin.SensitiveHeaderSeen)
            throw new InvalidOperationException("Test route or credential redaction was not independently observed.");
        Console.WriteLine($"PASS settings Test via authenticated upstream and independent destination utc={DateTimeOffset.UtcNow:O}");
        await InvokeButtonAsync(dialog!, "Apply proxy");
        await origin.WaitForCount(3).WaitAsync(deadline);
        await WaitUntil("applied browser", () => AuthenticatedCount() == 2 && Find(dialog!, "Apply proxy", ControlType.Button)?.Current.IsEnabled == true &&
            Find(window!, "Qualification one", ControlType.Document) is not null);
        if (origin.SourcePorts.Intersect(UpstreamSourcePorts()).Count() != 2 || origin.SensitiveHeaderSeen)
            throw new InvalidOperationException("Apply health route was not independently observed.");
        Console.WriteLine($"PASS settings Apply recreated browser after authenticated fixture health observation utc={DateTimeOffset.UtcNow:O}");
        await InvokeButtonAsync(dialog!, "Close proxy settings"); dialog = null;
        var priorMarkers = origin.Responses.Select(item => item.Marker).ToHashSet(StringComparer.Ordinal);
        await InvokeMenu("Experimental loopback proxy test");
        await origin.WaitForCount(4).WaitAsync(deadline);
        await WaitUntil("browser route", () => AuthenticatedCount() == 3);
        await WaitUntil("browser fixture status", () => HasStatus(window!, "Proxy fixture HTTP status: 200"));
        await WaitUntil("fixture marker visible", () =>
        {
            var candidates = origin.Responses.Where(item => !priorMarkers.Contains(item.Marker) && UpstreamSourcePorts().Contains(item.SourcePort))
                .Select(item => item.Marker).ToHashSet(StringComparer.Ordinal);
            return candidates.Count != 0 && window!.FindAll(TreeScope.Descendants, Condition.TrueCondition)
                .Cast<AutomationElement>().Any(item => candidates.Contains(item.Current.Name ?? ""));
        });
        if (origin.SourcePorts.Intersect(UpstreamSourcePorts()).Count() != 3 || origin.SensitiveHeaderSeen)
            throw new InvalidOperationException("Browser route or Proxy-Authorization header check was not independently observed.");
        if (useIpv6Upstream && proxy!.Ipv6LoopbackAcceptedCount < 3)
            throw new InvalidOperationException("Expected IPv6 loopback upstream connections were not observed.");
        if (useIpv6Upstream)
            Console.WriteLine("PASS authenticated HTTP fixture accepted three IPv6 loopback upstream connections; origin remained IPv4 loopback");
        Console.WriteLine($"PASS browser displayed a fresh fixture response marker matched to an authenticated upstream source port and destination receipt; no destination Proxy-Authorization header was observed (marker does not authenticate ownership) utc={DateTimeOffset.UtcNow:O}");
        await OpenSettings();
        await InvokeButtonAsync(dialog!, "Disconnect proxy");
        await WaitUntil("disconnected browser", () => Find(dialog!, "Disconnect proxy", ControlType.Button)?.Current.IsEnabled == true &&
            Find(window!, "Qualification one", ControlType.Document) is null);
        Console.WriteLine($"PASS settings Disconnect closed browser controls utc={DateTimeOffset.UtcNow:O}");
        await InvokeButtonAsync(dialog!, "Close proxy settings"); dialog = null;
        if (!await RequestNormalCloseAsync()) throw new InvalidOperationException("Normal application close was not requested.");
        await process.WaitForExitAsync().WaitAsync(deadline);
        if (process.ExitCode != 0) throw new InvalidOperationException("Application exited with an error.");
        using var lockProbe = new FileStream(Path.Combine(profilePath, ".profile.lock"), FileMode.Open, FileAccess.Read, FileShare.None);
        using var reservationProbe = new FileStream(Path.Combine(profilePath, ".qualification-reservation.lock"), FileMode.Open, FileAccess.Read, FileShare.None);
        Console.WriteLine($"PASS settings normal application exit=0 and profile locks available after process exit (OS release is also possible) utc={DateTimeOffset.UtcNow:O}");
    }
    finally
    {
        if (!process.HasExited) Console.WriteLine($"INCONCLUSIVE settings process pid={process.Id} left running after observation failure; no additional close or termination requested. Loopback fixtures stop when this observer exits.");
    }

    async Task<T> UiAsync<T>(string step, Func<T> operation)
    {
        if (uiaUncertain) throw new InvalidOperationException("A previous UI Automation operation is still uncertain.");
        Console.WriteLine($"UIA_STEP {step}");
        try { return await Task.Run(operation).WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException)
        {
            uiaUncertain = true;
            Console.WriteLine($"INCONCLUSIVE UIA deadline elapsed at {step}; operation may complete later.");
            throw;
        }
    }
    async Task UiActionAsync(string step, Action operation) => await UiAsync(step, () => { operation(); return true; });
    async Task<bool> RequestNormalCloseAsync()
    {
        process.Refresh();
        if (process.HasExited) return true;
        try { if (await Task.Run(process.CloseMainWindow).WaitAsync(TimeSpan.FromSeconds(5))) return true; }
        catch (TimeoutException) { uiaUncertain = true; Console.WriteLine("INCONCLUSIVE normal close request may still be pending."); throw; }
        if (window is null) return false;
        await UiActionAsync("normal main window close", () => ((WindowPattern)window.GetCurrentPattern(WindowPattern.Pattern)).Close());
        return true;
    }
    async Task WaitUntil(string step, Func<bool> predicate)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            if (process.HasExited) throw new InvalidOperationException("Application exited before the expected UI event.");
            try { if (await UiAsync(step, predicate)) return; }
            catch (ElementNotAvailableException) { }
            if (watch.Elapsed >= deadline) throw new TimeoutException("Expected UI state was not observed.");
            await Task.Delay(250);
        }
    }
    async Task InvokeMenu(string name)
    {
        await InvokeButtonAsync(window!, "More browser actions");
        AutomationElement? item = null;
        await WaitUntil("menu " + name, () =>
        {
            item = Find(AutomationElement.RootElement, name, ControlType.MenuItem);
            return item is not null && item.Current.ProcessId == process.Id && item.Current.IsEnabled;
        });
        await UiActionAsync("invoke menu " + name, () => ((InvokePattern)item!.GetCurrentPattern(InvokePattern.Pattern)).Invoke());
    }
    async Task OpenSettings()
    {
        await InvokeMenu("Synthetic proxy settings");
        await WaitUntil("settings dialog", () =>
        {
            var condition = new AndCondition(new PropertyCondition(AutomationElement.NameProperty, "Synthetic profile proxy settings"),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window),
                new PropertyCondition(AutomationElement.ProcessIdProperty, process.Id));
            dialog = AutomationElement.RootElement.FindFirst(TreeScope.Descendants, condition);
            return dialog is not null;
        });
    }
    Task InvokeButtonAsync(AutomationElement parent, string name) => UiActionAsync("invoke button " + name, () =>
    {
        var button = Find(parent, name, ControlType.Button) ?? throw new InvalidOperationException("Expected button unavailable.");
        ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    });
    static AutomationElement? Find(AutomationElement parent, string name, ControlType type) =>
        parent.FindFirst(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.NameProperty, name),
            new PropertyCondition(AutomationElement.ControlTypeProperty, type)));
    static bool HasStatus(AutomationElement parent, string prefix)
    {
        foreach (AutomationElement item in parent.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)))
        {
            try { if ((item.Current.Name ?? "").StartsWith(prefix, StringComparison.Ordinal)) return true; }
            catch (ElementNotAvailableException) { }
        }
        return false;
    }
}

sealed class OriginFixture : IAsyncDisposable
{
    private readonly TcpListener listener;
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentQueue<int> ports = new();
    private readonly System.Threading.Channels.Channel<int> events = System.Threading.Channels.Channel.CreateUnbounded<int>();
    private readonly Task loop;
    private readonly bool reply407;
    private readonly bool markResponses;
    private readonly ConcurrentQueue<(string Marker, int SourcePort)> responses = new();
    private int sensitiveHeaderSeen;
    public int Port { get; }
    public int Count => ports.Count;
    public int[] SourcePorts => ports.ToArray();
    public (string Marker, int SourcePort)[] Responses => responses.ToArray();
    public bool SensitiveHeaderSeen => Volatile.Read(ref sensitiveHeaderSeen) != 0;
    public OriginFixture(IPAddress? address = null, bool reply407 = false, bool markResponses = false)
    {
        this.reply407 = reply407;
        this.markResponses = markResponses;
        var bindAddress = address ?? IPAddress.Loopback;
        listener = new TcpListener(bindAddress, 0);
        if (bindAddress.AddressFamily == AddressFamily.InterNetworkV6) listener.Server.DualMode = false;
        listener.Start(); Port = ((IPEndPoint)listener.LocalEndpoint).Port; loop = Run();
    }
    private async Task Run()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var client = await listener.AcceptTcpClientAsync(stop.Token);
                int port = ((IPEndPoint)client.Client.RemoteEndPoint!).Port;
                var request = await ReadRequest(client.GetStream(), stop.Token);
                if (request.Contains("\r\nProxy-Authorization:", StringComparison.OrdinalIgnoreCase) ||
                    request.Contains("\r\nProxy-Connection:", StringComparison.OrdinalIgnoreCase)) Interlocked.Exchange(ref sensitiveHeaderSeen, 1);
                ports.Enqueue(port);
                events.Writer.TryWrite(port);
                Console.WriteLine($"ORIGIN_EVENT accepted utc={DateTimeOffset.UtcNow:O} sourcePort={port}");
                if (markResponses && !reply407)
                {
                    var marker = "AegisProxy-" + Guid.NewGuid().ToString("N")[..16];
                    var body = Encoding.ASCII.GetBytes($"<!doctype html><title>{marker}</title><p>{marker}</p>");
                    var header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=us-ascii\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                    responses.Enqueue((marker, port));
                    try
                    {
                        await client.GetStream().WriteAsync(header.Concat(body).ToArray(), stop.Token);
                    }
                    catch (IOException) { /* A health probe may close after reading the header. */ }
                }
                else
                {
                    var response = reply407 ? "HTTP/1.1 407 Proxy Authentication Required\r\nContent-Length: 0\r\nConnection: close\r\n\r\n" : "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                    await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(response), stop.Token);
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (stop.IsCancellationRequested) { }
        catch (SocketException) when (stop.IsCancellationRequested) { }
    }
    public async Task WaitForCount(int expected)
    {
        while (Count < expected) await events.Reader.ReadAsync();
    }
    public async ValueTask DisposeAsync() { stop.Cancel(); listener.Stop(); await loop; stop.Dispose(); }
    internal static async Task<string> ReadRequest(Stream stream, CancellationToken token)
    {
        var bytes = new List<byte>(); var b = new byte[1];
        while (bytes.Count < 16384 && await stream.ReadAsync(b, token) != 0)
        {
            bytes.Add(b[0]); int n = bytes.Count;
            if (n >= 4 && bytes[n - 4] == 13 && bytes[n - 3] == 10 && bytes[n - 2] == 13 && bytes[n - 1] == 10)
                return Encoding.ASCII.GetString(bytes.ToArray());
        }
        throw new IOException("Incomplete fixture request.");
    }
}

sealed class ForwardingFixture : IAsyncDisposable
{
    private readonly TcpListener listener;
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentQueue<int> sourcePorts = new();
    private readonly int targetPort;
    private readonly Task loop;
    private readonly bool requireAuthentication;
    private readonly IPAddress targetAddress;
    private readonly string expectedUserPassword;
    private readonly bool acceptControlledHostname;
    private int forwardCount, connectCount;
    private int hostnameForwardCount, hostnameConnectCount;
    private int unexpectedRequestCount;
    private int acceptedAuthenticationCount, rejectedAuthenticationCount;
    private int ipv6LoopbackAcceptedCount, proxyConnectionHeaderSeen;
    public int Port { get; }
    public int ForwardCount => Volatile.Read(ref forwardCount);
    public int ConnectCount => Volatile.Read(ref connectCount);
    public int HostnameForwardCount => Volatile.Read(ref hostnameForwardCount);
    public int HostnameConnectCount => Volatile.Read(ref hostnameConnectCount);
    public int UnexpectedRequestCount => Volatile.Read(ref unexpectedRequestCount);
    public int[] SourcePorts => sourcePorts.ToArray();
    public int AcceptedAuthenticationCount => Volatile.Read(ref acceptedAuthenticationCount);
    public int RejectedAuthenticationCount => Volatile.Read(ref rejectedAuthenticationCount);
    public int Ipv6LoopbackAcceptedCount => Volatile.Read(ref ipv6LoopbackAcceptedCount);
    public bool ProxyConnectionHeaderSeen => Volatile.Read(ref proxyConnectionHeaderSeen) != 0;
    public ForwardingFixture(int targetPort, bool requireAuthentication = false, IPAddress? targetAddress = null, string expectedUserPassword = "u:p", bool acceptControlledHostname = false, IPAddress? listenAddress = null)
    {
        this.targetPort = targetPort; this.requireAuthentication = requireAuthentication;
        this.targetAddress = targetAddress ?? IPAddress.Loopback;
        this.expectedUserPassword = expectedUserPassword;
        this.acceptControlledHostname = acceptControlledHostname;
        listenAddress ??= IPAddress.Loopback;
        if (!IPAddress.IsLoopback(listenAddress)) throw new ArgumentException("Fixture listener must use loopback.", nameof(listenAddress));
        listener = new TcpListener(listenAddress, 0);
        if (listenAddress.AddressFamily == AddressFamily.InterNetworkV6) listener.Server.DualMode = false;
        listener.Start(); Port = ((IPEndPoint)listener.LocalEndpoint).Port; loop = Run();
    }
    private async Task Run()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var incoming = await listener.AcceptTcpClientAsync(stop.Token);
                if (((IPEndPoint)incoming.Client.LocalEndPoint!).Address.Equals(IPAddress.IPv6Loopback))
                    Interlocked.Increment(ref ipv6LoopbackAcceptedCount);
                var stream = incoming.GetStream();
                var header = await OriginFixture.ReadRequest(stream, stop.Token);
                if (header.Contains("\r\nProxy-Connection:", StringComparison.OrdinalIgnoreCase))
                    Interlocked.Exchange(ref proxyConnectionHeaderSeen, 1);
                if (requireAuthentication)
                {
                    var expected = "Proxy-Authorization: Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes(expectedUserPassword));
                    var matches = header.Split("\r\n", StringSplitOptions.None).Count(line => line.Equals(expected, StringComparison.Ordinal));
                    if (matches != 1)
                    {
                        Interlocked.Increment(ref rejectedAuthenticationCount);
                        await stream.WriteAsync("HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=fixture\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), stop.Token);
                        continue;
                    }
                    Interlocked.Increment(ref acceptedAuthenticationCount);
                }
                var first = header.Split("\r\n", StringSplitOptions.None)[0];
                var host = targetAddress.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{targetAddress}]" : targetAddress.ToString();
                bool connect = first == $"CONNECT {host}:{targetPort} HTTP/1.1";
                bool forward = first == $"GET http://{host}:{targetPort}/forward HTTP/1.1" ||
                    first == $"GET http://{host}:{targetPort}/ HTTP/1.1";
                if (acceptControlledHostname && first == $"CONNECT {LoopbackProxyGateway.ControlledFixtureHostname}:{targetPort} HTTP/1.1")
                { connect = true; Interlocked.Increment(ref hostnameConnectCount); }
                if (acceptControlledHostname && first == $"GET http://{LoopbackProxyGateway.ControlledFixtureHostname}:{targetPort}/forward HTTP/1.1")
                { forward = true; Interlocked.Increment(ref hostnameForwardCount); }
                if (!connect && !forward)
                {
                    // A real browser may request additional resources. Refuse
                    // unrecognized fixture targets without forwarding them or
                    // logging their contents; do not crash the observer.
                    Interlocked.Increment(ref unexpectedRequestCount);
                    await stream.WriteAsync("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), stop.Token);
                    continue;
                }
                using var outgoing = new TcpClient(targetAddress.AddressFamily);
                outgoing.Client.Bind(new IPEndPoint(targetAddress, 0));
                sourcePorts.Enqueue(((IPEndPoint)outgoing.Client.LocalEndPoint!).Port);
                await outgoing.ConnectAsync(targetAddress, targetPort, stop.Token);
                if (connect)
                {
                    Interlocked.Increment(ref connectCount);
                    await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), stop.Token);
                }
                else
                {
                    Interlocked.Increment(ref forwardCount);
                    await outgoing.GetStream().WriteAsync("GET /forward HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n"u8.ToArray(), stop.Token);
                }
                Console.WriteLine($"UPSTREAM_EVENT {(connect ? "connect" : "forward")} utc={DateTimeOffset.UtcNow:O}");
                using var relay = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                var a = stream.CopyToAsync(outgoing.GetStream(), relay.Token);
                var b = outgoing.GetStream().CopyToAsync(stream, relay.Token);
                try { await await Task.WhenAny(a, b); }
                finally { relay.Cancel(); try { await Task.WhenAll(a, b); } catch (OperationCanceledException) when (relay.IsCancellationRequested) { } }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (stop.IsCancellationRequested) { }
        catch (SocketException) when (stop.IsCancellationRequested) { }
    }
    public async Task StopAsync() { if (!stop.IsCancellationRequested) { stop.Cancel(); listener.Stop(); await loop; } }
    public async ValueTask DisposeAsync() { await StopAsync(); stop.Dispose(); }
}

enum SocksMode { NoAuthentication, ValidAuthentication, RejectAuthentication, MalformedResponse }

// This loopback-only, multi-connection fixture accepts one synthetic credential
// pair and forwards exclusively to the test-owned literal IPv4 origin. It does
// not print credentials or HTTP request contents.
sealed class MultiSocksFixture : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentQueue<int> sourcePorts = new();
    private readonly int targetPort;
    private readonly Task loop;
    private int accepted, rejected;
    public int Port { get; }
    public int AcceptedAuthenticationCount => Volatile.Read(ref accepted);
    public int RejectedAuthenticationCount => Volatile.Read(ref rejected);
    public int[] SourcePorts => sourcePorts.ToArray();

    public MultiSocksFixture(int targetPort)
    {
        this.targetPort = targetPort;
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        loop = Run();
    }

    private async Task Run()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var incoming = await listener.AcceptTcpClientAsync(stop.Token);
                var stream = incoming.GetStream();
                var greeting = new byte[3];
                await stream.ReadExactlyAsync(greeting, stop.Token);
                if (!greeting.AsSpan().SequenceEqual(new byte[] { 5, 1, 2 })) throw new IOException("Unexpected SOCKS5 greeting.");
                await stream.WriteAsync(new byte[] { 5, 2 }, stop.Token);
                var prefix = new byte[2];
                await stream.ReadExactlyAsync(prefix, stop.Token);
                if (prefix[0] != 1 || prefix[1] != 1) throw new IOException("Unexpected SOCKS5 authentication message.");
                var username = new byte[1];
                var length = new byte[1];
                await stream.ReadExactlyAsync(username, stop.Token);
                await stream.ReadExactlyAsync(length, stop.Token);
                var password = new byte[length[0]];
                try
                {
                    await stream.ReadExactlyAsync(password, stop.Token);
                    if (username[0] != (byte)'u' || !password.AsSpan().SequenceEqual("p"u8))
                    {
                        Interlocked.Increment(ref rejected);
                        await stream.WriteAsync(new byte[] { 1, 1 }, stop.Token);
                        continue;
                    }
                }
                finally { Array.Clear(username); Array.Clear(password); }
                await stream.WriteAsync(new byte[] { 1, 0 }, stop.Token);
                Interlocked.Increment(ref accepted);
                var request = new byte[4];
                await stream.ReadExactlyAsync(request, stop.Token);
                if (!request.AsSpan().SequenceEqual(new byte[] { 5, 1, 0, 1 })) throw new IOException("Unexpected SOCKS5 request.");
                var address = new byte[4];
                await stream.ReadExactlyAsync(address, stop.Token);
                var port = new byte[2];
                await stream.ReadExactlyAsync(port, stop.Token);
                if (!address.AsSpan().SequenceEqual(IPAddress.Loopback.GetAddressBytes()) || ((port[0] << 8) | port[1]) != targetPort)
                {
                    await stream.WriteAsync(new byte[] { 5, 2, 0, 1, 0, 0, 0, 0, 0, 0 }, stop.Token);
                    continue;
                }
                using var outgoing = new TcpClient(AddressFamily.InterNetwork);
                outgoing.Client.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                sourcePorts.Enqueue(((IPEndPoint)outgoing.Client.LocalEndPoint!).Port);
                await outgoing.ConnectAsync(IPAddress.Loopback, targetPort, stop.Token);
                await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 0 }, stop.Token);
                Console.WriteLine($"SOCKS_EVENT authenticated fixture connection utc={DateTimeOffset.UtcNow:O}");
                using var relay = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                var a = stream.CopyToAsync(outgoing.GetStream(), relay.Token);
                var b = outgoing.GetStream().CopyToAsync(stream, relay.Token);
                try { await await Task.WhenAny(a, b); }
                finally { relay.Cancel(); try { await Task.WhenAll(a, b); } catch (OperationCanceledException) when (relay.IsCancellationRequested) { } }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (stop.IsCancellationRequested) { }
        catch (SocketException) when (stop.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync() { stop.Cancel(); listener.Stop(); await loop; stop.Dispose(); }
}

sealed class SocksFixture : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentQueue<int> ports = new();
    private readonly Task loop;
    private readonly int targetPort;
    private readonly SocksMode mode;
    private readonly bool acceptControlledHostname;
    private int sawControlledHostname;
    private int connectCount;
    public int Port { get; }
    public int ConnectCount => Volatile.Read(ref connectCount);
    public int[] SourcePorts => ports.ToArray();
    public bool SawControlledHostname => Volatile.Read(ref sawControlledHostname) != 0;
    public SocksFixture(int targetPort, SocksMode mode, bool acceptControlledHostname = false)
    {
        this.targetPort = targetPort; this.mode = mode; this.acceptControlledHostname = acceptControlledHostname;
        listener.Start(); Port = ((IPEndPoint)listener.LocalEndpoint).Port; loop = Run();
    }
    private async Task Run()
    {
        try
        {
            using var incoming = await listener.AcceptTcpClientAsync(stop.Token);
            var stream = incoming.GetStream();
            var greeting = new byte[3];
            await stream.ReadExactlyAsync(greeting, stop.Token);
            byte method = mode is SocksMode.ValidAuthentication or SocksMode.RejectAuthentication ? (byte)2 : (byte)0;
            if (greeting[0] != 5 || greeting[1] != 1 || greeting[2] != method) throw new IOException("Unexpected SOCKS5 greeting.");
            await stream.WriteAsync(new byte[] { 5, method }, stop.Token);
            if (method == 2)
            {
                var prefix = new byte[2]; await stream.ReadExactlyAsync(prefix, stop.Token);
                if (prefix[0] != 1 || prefix[1] != 1) throw new IOException("Unexpected SOCKS5 authentication message.");
                var user = new byte[1]; await stream.ReadExactlyAsync(user, stop.Token);
                var length = new byte[1]; await stream.ReadExactlyAsync(length, stop.Token);
                var password = new byte[length[0]]; await stream.ReadExactlyAsync(password, stop.Token);
                var accepted = mode == SocksMode.ValidAuthentication && user[0] == (byte)'u' && password.SequenceEqual("p"u8.ToArray());
                Array.Clear(user); Array.Clear(password);
                await stream.WriteAsync(new byte[] { 1, accepted ? (byte)0 : (byte)1 }, stop.Token);
                if (!accepted) return;
            }
            var request = new byte[4]; await stream.ReadExactlyAsync(request, stop.Token);
            if (request[0] != 5 || request[1] != 1 || request[2] != 0) throw new IOException("Unexpected SOCKS5 request.");
            if (request[3] == 1)
            {
                var address = new byte[4]; await stream.ReadExactlyAsync(address, stop.Token);
                if (!address.AsSpan().SequenceEqual(IPAddress.Loopback.GetAddressBytes())) throw new IOException("Unexpected SOCKS5 destination.");
            }
            else if (request[3] == 3 && acceptControlledHostname)
            {
                var length = new byte[1]; await stream.ReadExactlyAsync(length, stop.Token);
                var hostname = new byte[length[0]]; await stream.ReadExactlyAsync(hostname, stop.Token);
                if (Encoding.ASCII.GetString(hostname) != LoopbackProxyGateway.ControlledFixtureHostname) throw new IOException("Unexpected SOCKS5 hostname.");
                Volatile.Write(ref sawControlledHostname, 1);
            }
            else throw new IOException("Unexpected SOCKS5 address type.");
            var port = new byte[2]; await stream.ReadExactlyAsync(port, stop.Token);
            if (((port[0] << 8) | port[1]) != targetPort) throw new IOException("Unexpected SOCKS5 destination port.");
            Console.WriteLine($"SOCKS_EVENT request utc={DateTimeOffset.UtcNow:O} mode={mode}");
            if (mode == SocksMode.MalformedResponse)
            {
                await stream.WriteAsync(new byte[] { 4, 0, 0, 1 }, stop.Token);
                return;
            }
            using var outgoing = new TcpClient(AddressFamily.InterNetwork);
            outgoing.Client.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            ports.Enqueue(((IPEndPoint)outgoing.Client.LocalEndPoint!).Port);
            await outgoing.ConnectAsync(IPAddress.Loopback, targetPort, stop.Token);
            Interlocked.Increment(ref connectCount);
            await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 0 }, stop.Token);
            using var relay = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            var a = stream.CopyToAsync(outgoing.GetStream(), relay.Token);
            var b = outgoing.GetStream().CopyToAsync(stream, relay.Token);
            try { await await Task.WhenAny(a, b); }
            finally { relay.Cancel(); try { await Task.WhenAll(a, b); } catch (OperationCanceledException) when (relay.IsCancellationRequested) { } }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (stop.IsCancellationRequested) { }
        catch (SocketException) when (stop.IsCancellationRequested) { }
    }
    public async ValueTask DisposeAsync() { stop.Cancel(); listener.Stop(); await loop; stop.Dispose(); }
}
