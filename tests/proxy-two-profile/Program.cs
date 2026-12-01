using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows.Automation;

if (args.Length != 1)
    throw new ArgumentException("Expected exactly one executable-path argument; received " + args.Length + ".");
if (!Path.IsPathFullyQualified(args[0]))
    throw new ArgumentException("The application executable argument is not an absolute path.");
if (!File.Exists(args[0]))
    throw new ArgumentException("The application executable argument does not identify an existing file.");

await using var originA = new EndpointFixture(false, 0);
await using var originB = new EndpointFixture(false, 0);
await using var proxyA = new EndpointFixture(true, originA.Port);
await using var proxyB = new EndpointFixture(true, originB.Port);
var a = new BrowserRun(args[0], proxyA.Port, originA.Port);
var b = new BrowserRun(args[0], proxyB.Port, originB.Port);
try
{
    await DirectCanary(originA, proxyA);
    await DirectCanary(originB, proxyB);
    a.Start(); b.Start();
    await a.WaitForDocument(); await b.WaitForDocument();
    await Until(() => originA.Count >= 2 && originB.Count >= 2, "startup fixture requests");
    Check(proxyA.Count >= 1 && proxyB.Count >= 1 && Matched(originA, proxyA) >= 1 && Matched(originB, proxyB) >= 1,
        "Startup fixture requests were not independently matched.");
    Console.WriteLine("PASS both startup routes reached their respective controlled fixtures");
    await TestBrowserRoute(a, originA, proxyA, originB, proxyB, "A");
    await TestBrowserRoute(b, originB, proxyB, originA, proxyA, "B");
    await a.CloseNormally(); await b.CloseNormally();
    Console.WriteLine("PASS two synthetic profile processes exited normally and their locks are available after exit; OS release is possible");
}
catch (Exception ex)
{
    Console.WriteLine($"INCONCLUSIVE {ex.GetType().Name}; no close or termination will be requested after this failure.");
    Environment.ExitCode = 2;
}
finally
{
    a.Report(); b.Report();
    a.Dispose(); b.Dispose();
}

static int Matched(EndpointFixture origin, EndpointFixture proxy) => origin.SourcePorts.Intersect(proxy.SourcePorts).Count();
static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
static async Task Until(Func<bool> condition, string step)
{
    var timer = Stopwatch.StartNew();
    while (!condition())
    {
        if (timer.Elapsed > TimeSpan.FromSeconds(40)) throw new TimeoutException(step);
        await Task.Delay(100);
    }
}
static async Task DirectCanary(EndpointFixture origin, EndpointFixture proxy)
{
    using var client = new TcpClient();
    await client.ConnectAsync(IPAddress.Loopback, origin.Port).WaitAsync(TimeSpan.FromSeconds(5));
    var source = ((IPEndPoint)client.Client.LocalEndPoint!).Port;
    await client.GetStream().WriteAsync("GET /canary HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n"u8.ToArray());
    await EndpointFixture.ReadHeader(client.GetStream(), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
    await Until(() => origin.SourcePorts.Contains(source), "direct canary");
    Check(!proxy.SourcePorts.Contains(source), "Direct canary was not distinct from proxy traffic.");
    Console.WriteLine("PASS direct-origin positive control observed");
}
static async Task TestBrowserRoute(BrowserRun browser, EndpointFixture origin, EndpointFixture proxy,
    EndpointFixture otherOrigin, EndpointFixture otherProxy, string label)
{
    var oldOrigin = origin.Count; var oldProxy = proxy.Count; var oldMatched = Matched(origin, proxy);
    var priorMarkers = origin.Responses.Select(item => item.Marker).ToHashSet(StringComparer.Ordinal);
    var otherOriginCount = otherOrigin.Count; var otherProxyCount = otherProxy.Count;
    await browser.InvokeFixture();
    await Until(() => origin.Count > oldOrigin && proxy.Count > oldProxy && Matched(origin, proxy) > oldMatched,
        "browser route " + label);
    // Health checks and navigation use the same URL and the gateway strips
    // client headers. Correlate the UI with a new per-response fixture marker
    // and the origin/proxy source-port observation, not with request counts.
    await browser.WaitForFixtureMarker(() => origin.Responses
        .Where(item => !priorMarkers.Contains(item.Marker) && proxy.SourcePorts.Contains(item.SourcePort))
        .Select(item => item.Marker).ToArray());
    await browser.WaitForStatus("Proxy fixture HTTP status: 200");
    Check(otherOrigin.Count == otherOriginCount && otherProxy.Count == otherProxyCount,
        "The other route received traffic during observation; attribution is inconclusive.");
    Console.WriteLine($"PASS profile {label} displayed a fresh fixture response matched to its proxy and origin; no observation on the other route");
}

sealed class BrowserRun : IDisposable
{
    private readonly ProcessStartInfo start;
    private readonly Guid profile = Guid.NewGuid();
    private readonly string profilePath;
    private Process? process;
    private AutomationElement? window;
    private bool uncertain;
    public BrowserRun(string executable, int proxyPort, int originPort)
    {
        profilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AegisBrowser-WebView2-Experimental", profile.ToString("N"));
        if (Directory.Exists(profilePath) || File.Exists(profilePath)) throw new IOException("Synthetic profile collision.");
        start = new ProcessStartInfo(executable) { UseShellExecute = false };
        start.ArgumentList.Add("--engine=webview2-main");
        start.ArgumentList.Add("--qualification-profile=" + profile.ToString("D"));
        start.Environment["AEGIS_EXPERIMENTAL_PROXY_UPSTREAM_PORT"] = proxyPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["AEGIS_EXPERIMENTAL_PROXY_DESTINATION_PORT"] = originPort.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
    public void Start()
    {
        process = Process.Start(start) ?? throw new IOException("Application process failed to start.");
        Console.WriteLine($"OBSERVED pid={process.Id} profile={profile:D} startUtc={process.StartTime.ToUniversalTime():O}");
    }
    private async Task<T> Ui<T>(Func<T> action)
    {
        if (uncertain) throw new InvalidOperationException("A previous UI action is uncertain.");
        try { return await Task.Run(action).WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { uncertain = true; throw; }
    }
    private async Task WaitUi(Func<bool> predicate)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            if (process?.HasExited != false) throw new InvalidOperationException("Application exited before observation.");
            try { if (await Ui(predicate)) return; } catch (ElementNotAvailableException) { }
            if (watch.Elapsed > TimeSpan.FromSeconds(40)) throw new TimeoutException("UI observation deadline");
            await Task.Delay(150);
        }
    }
    public Task WaitForDocument() => WaitUi(() =>
    {
        process!.Refresh();
        if (process.MainWindowHandle == IntPtr.Zero) return false;
        window = AutomationElement.FromHandle(process.MainWindowHandle);
        return window?.Current.ProcessId == process.Id && Find(window, "Qualification one", ControlType.Document) is not null;
    });
    public async Task InvokeFixture()
    {
        await Ui(() => { Invoke(Find(window!, "More browser actions", ControlType.Button)); return true; });
        AutomationElement? item = null;
        await WaitUi(() =>
        {
            item = Find(AutomationElement.RootElement, "Experimental loopback proxy test", ControlType.MenuItem);
            return item is not null && item.Current.ProcessId == process!.Id && item.Current.IsEnabled;
        });
        await Ui(() => { Invoke(item); return true; });
    }
    public Task WaitForStatus(string prefix) => WaitUi(() => window!.FindAll(TreeScope.Descendants,
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)).Cast<AutomationElement>()
        .Any(item => (item.Current.Name ?? "").StartsWith(prefix, StringComparison.Ordinal)));
    public Task WaitForFixtureMarker(Func<string[]> markers) => WaitUi(() =>
    {
        var candidates = markers().ToHashSet(StringComparer.Ordinal);
        return candidates.Count != 0 && window!.FindAll(TreeScope.Descendants, Condition.TrueCondition)
            .Cast<AutomationElement>().Any(item => candidates.Contains(item.Current.Name ?? ""));
    });
    public async Task CloseNormally()
    {
        if (!await Ui(() => process!.CloseMainWindow())) throw new InvalidOperationException("Normal close was not requested.");
        await process!.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(40));
        if (process.ExitCode != 0) throw new InvalidOperationException("Application exit was not successful.");
        using var profileLock = new FileStream(Path.Combine(profilePath, ".profile.lock"), FileMode.Open, FileAccess.Read, FileShare.None);
        using var reservationLock = new FileStream(Path.Combine(profilePath, ".qualification-reservation.lock"), FileMode.Open, FileAccess.Read, FileShare.None);
    }
    public void Report()
    {
        if (process is not null && !process.HasExited)
            Console.WriteLine($"INCONCLUSIVE pid={process.Id} profile={profile:D} left running; no further close or termination requested");
    }
    public void Dispose() => process?.Dispose();
    private static void Invoke(AutomationElement? element) => ((InvokePattern)(element ?? throw new InvalidOperationException("UI element unavailable."))
        .GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    private static AutomationElement? Find(AutomationElement parent, string name, ControlType type) => parent.FindFirst(TreeScope.Descendants,
        new AndCondition(new PropertyCondition(AutomationElement.NameProperty, name), new PropertyCondition(AutomationElement.ControlTypeProperty, type)));
}

sealed class EndpointFixture : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentQueue<int> ports = new();
    private readonly ConcurrentQueue<(string Marker, int SourcePort)> responses = new();
    private readonly bool proxy;
    private readonly int target;
    private readonly Task loop;
    public int Port { get; }
    public int Count => ports.Count;
    public int[] SourcePorts => ports.ToArray();
    public (string Marker, int SourcePort)[] Responses => responses.ToArray();
    public EndpointFixture(bool proxy, int target)
    {
        this.proxy = proxy; this.target = target; listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port; loop = Run();
    }
    private async Task Run()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var incoming = await listener.AcceptTcpClientAsync(stop.Token);
                var header = await ReadHeader(incoming.GetStream(), stop.Token);
                if (!proxy)
                {
                    var source = ((IPEndPoint)incoming.Client.RemoteEndPoint!).Port;
                    var marker = "AegisProxy-" + Guid.NewGuid().ToString("N")[..16];
                    var body = Encoding.ASCII.GetBytes($"<!doctype html><title>{marker}</title><p>{marker}</p>");
                    var responseHeader = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=us-ascii\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                    ports.Enqueue(source);
                    responses.Enqueue((marker, source));
                    try
                    {
                        await incoming.GetStream().WriteAsync(responseHeader, stop.Token);
                        await incoming.GetStream().WriteAsync(body, stop.Token);
                    }
                    catch (IOException) { /* A probe may close after the status line. */ }
                    continue;
                }
                if (!header.StartsWith($"GET http://127.0.0.1:{target}/ HTTP/1.1\r\n", StringComparison.Ordinal))
                {
                    await incoming.GetStream().WriteAsync("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), stop.Token);
                    continue;
                }
                using var outgoing = new TcpClient();
                outgoing.Client.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                ports.Enqueue(((IPEndPoint)outgoing.Client.LocalEndPoint!).Port);
                await outgoing.ConnectAsync(IPAddress.Loopback, target, stop.Token);
                await outgoing.GetStream().WriteAsync("GET /forward HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n"u8.ToArray(), stop.Token);
                try { await outgoing.GetStream().CopyToAsync(incoming.GetStream(), stop.Token); }
                catch (IOException) { /* A probe may close after the status line. */ }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (stop.IsCancellationRequested) { }
        catch (SocketException) when (stop.IsCancellationRequested) { }
    }
    public static async Task<string> ReadHeader(Stream stream, CancellationToken token)
    {
        var data = new List<byte>(); var next = new byte[1];
        while (data.Count < 16384 && await stream.ReadAsync(next, token) != 0)
        {
            data.Add(next[0]); var n = data.Count;
            if (n >= 4 && data[n - 4] == 13 && data[n - 3] == 10 && data[n - 2] == 13 && data[n - 1] == 10)
                return Encoding.ASCII.GetString(data.ToArray());
        }
        throw new IOException("Incomplete fixture header.");
    }
    public async ValueTask DisposeAsync() { stop.Cancel(); listener.Stop(); await loop; stop.Dispose(); }
}
