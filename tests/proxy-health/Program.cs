using System.Net;
using System.Net.Sockets;
using AegisBrowser.Core;

var checks = 0;
void Check(bool value) { if (!value) throw new Exception("Probe check failed: " + (checks + 1)); checks++; }
async Task Reject(Func<Task> action)
{
    try { await action(); }
    catch (ArgumentException) { checks++; return; }
    throw new Exception("Expected refusal: " + (checks + 1));
}

// A fake upstream returns a success without contacting the allowed destination.
// The health probe must report a response, never a verified route.
var destination = new TcpListener(IPAddress.Loopback, 0);
destination.Start();
var destinationEndpoint = (IPEndPoint)destination.LocalEndpoint;
var upstream = new TcpListener(IPAddress.Loopback, 0);
upstream.Start();
var upstreamEndpoint = (IPEndPoint)upstream.LocalEndpoint;
var upstreamTask = ReplyAsync(upstream, "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
var draft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", upstreamEndpoint.Port, false, null, "fixture", true);
await using (var gateway = LoopbackProxyGateway.Start(draft, [destinationEndpoint]))
{
    var response = await ExperimentalProxyHealthProbe.CheckAsync(gateway, destinationEndpoint, TimeSpan.FromSeconds(3));
    Check(response.Outcome == ExperimentalProxyProbeOutcome.ResponseObserved && response.HttpStatus == 200);
    await upstreamTask;
    Check(!destination.Pending());
    await Reject(() => ExperimentalProxyHealthProbe.CheckAsync(gateway, new IPEndPoint(IPAddress.Parse("192.0.2.1"), 80), TimeSpan.FromSeconds(1)));
    await Reject(() => ExperimentalProxyHealthProbe.CheckAsync(gateway, destinationEndpoint, TimeSpan.FromMilliseconds(1)));
    using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
    Check((await ExperimentalProxyHealthProbe.CheckAsync(gateway, destinationEndpoint, TimeSpan.FromSeconds(1), cancelled.Token)).Outcome == ExperimentalProxyProbeOutcome.Cancelled);
}
destination.Stop(); upstream.Stop();

// A 407 is transformed by the gateway into 502. The probe does not claim the
// cause is authentication even if a shared gateway failure happens to say so.
var authUpstream = new TcpListener(IPAddress.Loopback, 0); authUpstream.Start();
var authPort = ((IPEndPoint)authUpstream.LocalEndpoint).Port;
var authDestination = new IPEndPoint(IPAddress.Loopback, 54321);
var authTask = ReplyAsync(authUpstream, "HTTP/1.1 407 Proxy Authentication Required\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
using var credentials = new Socks5FixtureCredentials("synthetic-user"u8.ToArray(), "synthetic-password"u8.ToArray());
var authDraft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", authPort, true, Guid.NewGuid(), "fixture", true);
await using (var gateway = LoopbackProxyGateway.Start(authDraft, [authDestination], credentials: credentials))
{
    var response = await ExperimentalProxyHealthProbe.CheckAsync(gateway, authDestination, TimeSpan.FromSeconds(3));
    Check(response.Outcome == ExperimentalProxyProbeOutcome.ProxyFailure && response.HttpStatus == 502);
    Check(gateway.LastFailure == LoopbackProxyGateway.Failure.Http407Observed);
    await authTask;
}
authUpstream.Stop();

// An IPv6 loopback destination is formatted and forwarded to the upstream;
// the fake upstream still does not connect to the destination.
var ipv6Upstream = new TcpListener(IPAddress.Loopback, 0); ipv6Upstream.Start();
var ipv6Port = ((IPEndPoint)ipv6Upstream.LocalEndpoint).Port;
var ipv6Destination = new IPEndPoint(IPAddress.IPv6Loopback, 54322);
var ipv6Task = ReplyAsync(ipv6Upstream, "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
await using (var gateway = LoopbackProxyGateway.Start(new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", ipv6Port, false, null, "fixture", true), [ipv6Destination]))
{
    var result = await ExperimentalProxyHealthProbe.CheckAsync(gateway, ipv6Destination, TimeSpan.FromSeconds(3));
    Check(result.Outcome == ExperimentalProxyProbeOutcome.ResponseObserved && result.HttpStatus == 200);
    await ipv6Task;
}
ipv6Upstream.Stop();

// A silent upstream must be bounded by the probe deadline, independently of
// the gateway's own longer handshake deadline.
var silent = new TcpListener(IPAddress.Loopback, 0); silent.Start();
var silentPort = ((IPEndPoint)silent.LocalEndpoint).Port;
using var fixtureStop = new CancellationTokenSource();
var silentTask = HoldAsync(silent, fixtureStop.Token);
var silentDraft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", silentPort, false, null, "fixture", true);
var stoppedGateway = LoopbackProxyGateway.Start(silentDraft, [authDestination], connectTimeout: TimeSpan.FromSeconds(5));
try
{
    var result = await ExperimentalProxyHealthProbe.CheckAsync(stoppedGateway, authDestination, TimeSpan.FromMilliseconds(250));
    Check(result.Outcome == ExperimentalProxyProbeOutcome.Timeout && result.HttpStatus is null);
}
finally { fixtureStop.Cancel(); await stoppedGateway.DisposeAsync(); silent.Stop(); await silentTask; }
Check((await ExperimentalProxyHealthProbe.CheckAsync(stoppedGateway, authDestination, TimeSpan.FromSeconds(1))).Outcome == ExperimentalProxyProbeOutcome.Unavailable);

var cancelUpstream = new TcpListener(IPAddress.Loopback, 0); cancelUpstream.Start();
using var cancelFixtureStop = new CancellationTokenSource();
var cancelTask = HoldAsync(cancelUpstream, cancelFixtureStop.Token);
var cancelDraft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", ((IPEndPoint)cancelUpstream.LocalEndpoint).Port, false, null, "fixture", true);
await using (var gateway = LoopbackProxyGateway.Start(cancelDraft, [authDestination], connectTimeout: TimeSpan.FromSeconds(5)))
{
    using var requestedCancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
    var result = await ExperimentalProxyHealthProbe.CheckAsync(gateway, authDestination, TimeSpan.FromSeconds(3), requestedCancel.Token);
    Check(result.Outcome == ExperimentalProxyProbeOutcome.Cancelled && result.HttpStatus is null);
}
cancelFixtureStop.Cancel(); cancelUpstream.Stop(); await cancelTask;

Console.WriteLine("PROXY_HEALTH_CHECKS=" + checks);

static async Task ReplyAsync(TcpListener listener, string response)
{
    using var client = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
    using var stream = client.GetStream();
    var buffer = new byte[4096];
    _ = await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(response));
}

static async Task HoldAsync(TcpListener listener, CancellationToken cancellation)
{
    try
    {
        using var client = await listener.AcceptTcpClientAsync(cancellation);
        using var stream = client.GetStream();
        var buffer = new byte[4096];
        _ = await stream.ReadAsync(buffer, cancellation);
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
}
