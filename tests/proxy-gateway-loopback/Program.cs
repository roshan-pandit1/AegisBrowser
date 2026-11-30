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
if (args.Length == 2 && args[0] == "--mainform")
{
    await RunMainForm(args[1]);
    return;
}
if (args.Length != 0) throw new ArgumentException("Usage: [--mainform <absolute executable path>]");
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
using (var client = new TcpClient())
{
    await client.ConnectAsync(gateway.Endpoint.Address, gateway.Endpoint.Port).WaitAsync(deadline);
    await Write(client.GetStream(), $"CONNECT 127.1:{origin.Port} HTTP/1.1\r\nHost: 127.1:{origin.Port}\r\n\r\n");
    var response = await ReadHeaderOrEof(client.GetStream()).WaitAsync(deadline);
    Check(!response.StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "ambiguous CONNECT target rejected");
    Check(proxy.ForwardCount + proxy.ConnectCount == upstreamCountBeforeMalformed && origin.Count == originCountBeforeMalformed,
        "ambiguous target reached neither fixture endpoint");
}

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
    }
}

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

static async Task RunMainForm(string executable)
{
    if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable)) throw new ArgumentException("An existing absolute application executable is required.");
    var deadline = TimeSpan.FromSeconds(30);
    await using var origin = new OriginFixture();
    await using var proxy = new ForwardingFixture(origin.Port);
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
    using var changed = new AutoResetEvent(false);
    AutomationEventHandler opened = (_, _) => changed.Set();
    StructureChangedEventHandler structure = (_, _) => changed.Set();
    AutomationPropertyChangedEventHandler property = (_, _) => changed.Set();
    Automation.AddAutomationEventHandler(WindowPattern.WindowOpenedEvent, AutomationElement.RootElement, TreeScope.Children, opened);
    Automation.AddStructureChangedEventHandler(AutomationElement.RootElement, TreeScope.Subtree, structure);
    Automation.AddAutomationPropertyChangedEventHandler(AutomationElement.RootElement, TreeScope.Subtree, property, AutomationElement.NameProperty);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Application process did not start.");
    try
    {
        AutomationElement? window = null;
        await WaitUntil(() =>
        {
            process.Refresh();
            if (process.MainWindowHandle == IntPtr.Zero) return false;
            window = AutomationElement.FromHandle(process.MainWindowHandle);
            return window is not null && window.Current.ProcessId == process.Id &&
                Find(window, "Qualification one", ControlType.Document) is not null;
        });
        var more = Find(window!, "More browser actions", ControlType.Button) ?? throw new InvalidOperationException("More button unavailable.");
        ((InvokePattern)more.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        AutomationElement? item = null;
        await WaitUntil(() =>
        {
            item = Find(AutomationElement.RootElement, "Experimental loopback proxy test", ControlType.MenuItem);
            return item is not null && item.Current.ProcessId == process.Id && item.Current.IsEnabled;
        });
        ((InvokePattern)item!.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        await origin.WaitForCount(2).WaitAsync(deadline);
        if (proxy.ForwardCount != 1 || origin.SourcePorts.Count(p => proxy.SourcePorts.Contains(p)) != 1)
            throw new InvalidOperationException("Independent proxy and destination evidence does not match.");
        Console.WriteLine($"PASS integrated MainForm HTTP route, upstream and destination independently observed utc={DateTimeOffset.UtcNow:O}");
        await WaitUntil(() => HasStatus(window!, "Proxy fixture HTTP status: 200"));
        await proxy.StopAsync();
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
        if (!process.CloseMainWindow()) throw new InvalidOperationException("Normal application close was not requested.");
        await process.WaitForExitAsync().WaitAsync(deadline);
        if (process.ExitCode != 0) throw new InvalidOperationException("Application exited with an error.");
        Console.WriteLine($"PASS integrated MainForm normal shutdown exit=0 utc={DateTimeOffset.UtcNow:O}");
        using var lockProbe = new FileStream(Path.Combine(profilePath, ".profile.lock"), FileMode.Open, FileAccess.Read, FileShare.None);
        Console.WriteLine($"PASS integrated MainForm profile lease released utc={DateTimeOffset.UtcNow:O}");
    }
    finally
    {
        Automation.RemoveAutomationEventHandler(WindowPattern.WindowOpenedEvent, AutomationElement.RootElement, opened);
        Automation.RemoveStructureChangedEventHandler(AutomationElement.RootElement, structure);
        Automation.RemoveAutomationPropertyChangedEventHandler(AutomationElement.RootElement, property);
        if (!process.HasExited)
        {
            if (process.CloseMainWindow())
            {
                try { await process.WaitForExitAsync().WaitAsync(deadline); Console.WriteLine($"OBSERVED cleanup exit={process.ExitCode}"); }
                catch (TimeoutException) { Console.WriteLine("INCONCLUSIVE process did not exit by deadline; no forced termination attempted."); }
            }
            else Console.WriteLine("INCONCLUSIVE normal process close could not be requested; no forced termination attempted.");
        }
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

sealed class OriginFixture : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentQueue<int> ports = new();
    private readonly System.Threading.Channels.Channel<int> events = System.Threading.Channels.Channel.CreateUnbounded<int>();
    private readonly Task loop;
    public int Port { get; }
    public int Count => ports.Count;
    public int[] SourcePorts => ports.ToArray();
    public OriginFixture()
    {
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
                await ReadRequest(client.GetStream(), stop.Token);
                ports.Enqueue(port);
                events.Writer.TryWrite(port);
                Console.WriteLine($"ORIGIN_EVENT accepted utc={DateTimeOffset.UtcNow:O} sourcePort={port}");
                await client.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), stop.Token);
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
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentQueue<int> sourcePorts = new();
    private readonly int targetPort;
    private readonly Task loop;
    private int forwardCount, connectCount;
    public int Port { get; }
    public int ForwardCount => Volatile.Read(ref forwardCount);
    public int ConnectCount => Volatile.Read(ref connectCount);
    public int[] SourcePorts => sourcePorts.ToArray();
    public ForwardingFixture(int targetPort)
    {
        this.targetPort = targetPort; listener.Start(); Port = ((IPEndPoint)listener.LocalEndpoint).Port; loop = Run();
    }
    private async Task Run()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var incoming = await listener.AcceptTcpClientAsync(stop.Token);
                var stream = incoming.GetStream();
                var header = await OriginFixture.ReadRequest(stream, stop.Token);
                var first = header.Split("\r\n", StringSplitOptions.None)[0];
                bool connect = first == $"CONNECT 127.0.0.1:{targetPort} HTTP/1.1";
                bool forward = first == $"GET http://127.0.0.1:{targetPort}/forward HTTP/1.1" ||
                    first == $"GET http://127.0.0.1:{targetPort}/ HTTP/1.1";
                if (!connect && !forward) throw new InvalidOperationException("Unexpected fixture request target.");
                using var outgoing = new TcpClient(AddressFamily.InterNetwork);
                outgoing.Client.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                sourcePorts.Enqueue(((IPEndPoint)outgoing.Client.LocalEndPoint!).Port);
                await outgoing.ConnectAsync(IPAddress.Loopback, targetPort, stop.Token);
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

sealed class SocksFixture : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentQueue<int> ports = new();
    private readonly Task loop;
    private readonly int targetPort;
    private readonly SocksMode mode;
    private int connectCount;
    public int Port { get; }
    public int ConnectCount => Volatile.Read(ref connectCount);
    public int[] SourcePorts => ports.ToArray();
    public SocksFixture(int targetPort, SocksMode mode)
    {
        this.targetPort = targetPort; this.mode = mode;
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
            var request = new byte[10]; await stream.ReadExactlyAsync(request, stop.Token);
            if (request[0] != 5 || request[1] != 1 || request[2] != 0 || request[3] != 1 ||
                !request.AsSpan(4, 4).SequenceEqual(IPAddress.Loopback.GetAddressBytes()) ||
                ((request[8] << 8) | request[9]) != targetPort) throw new IOException("Unexpected SOCKS5 destination.");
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
