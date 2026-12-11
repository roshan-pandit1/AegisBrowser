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

// Credentials are unique throwaway data, never emitted in logs or arguments.
var userA = "u" + Guid.NewGuid().ToString("N"); var passA = "p" + Guid.NewGuid().ToString("N");
var userB = "u" + Guid.NewGuid().ToString("N"); var passB = "p" + Guid.NewGuid().ToString("N");
var authA = "Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes(userA + ":" + passA));
var authB = "Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes(userB + ":" + passB));
await using var originA = new EndpointFixture(false, 0);
await using var originB = new EndpointFixture(false, 0);
await using var proxyA = new EndpointFixture(true, originA.Port, authA, authB);
await using var proxyB = new EndpointFixture(true, originB.Port, authB, authA);
var a = new BrowserRun(args[0], originA.Port);
var b = new BrowserRun(args[0], originB.Port);
try
{
    await DirectCanary(originA, proxyA);
    await DirectCanary(originB, proxyB);
    await AuthCanary(proxyA, originA, authA, authB);
    await AuthCanary(proxyB, originB, authB, authA);
    var crossA = proxyA.ForeignCount; var crossB = proxyB.ForeignCount;
    a.Start(); b.Start();
    await a.WaitForDocument(); await b.WaitForDocument();
    await a.ConfigureProxy(proxyA.Port, userA, passA);
    await b.ConfigureProxy(proxyB.Port, userB, passB);
    await Until(() => proxyA.AcceptedCount >= 3 && proxyB.AcceptedCount >= 3, "authenticated Test and Apply");
    Check(Matched(originA, proxyA) >= 3 && Matched(originB, proxyB) >= 3,
        "Profile Test and Apply fixture observations were not independently matched.");
    Check(proxyA.ForeignCount == crossA && proxyB.ForeignCount == crossB, "A different profile's credential reached an upstream.");
    Console.WriteLine("PASS both profiles configured distinct authenticated upstreams and independently matched their fixture routes");
    await TestBrowserRoute(a, originA, proxyA, originB, proxyB, "A");
    await TestBrowserRoute(b, originB, proxyB, originA, proxyA, "B");
    Check(proxyA.ForeignCount == crossA && proxyB.ForeignCount == crossB, "A different profile's credential reached an upstream.");
    Console.WriteLine("PASS no cross-profile synthetic credential observed at either upstream during the bounded test");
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
static async Task AuthCanary(EndpointFixture proxy, EndpointFixture origin, string own, string other)
{
    async Task<string> Send(string credential)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.Port).WaitAsync(TimeSpan.FromSeconds(5));
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes($"GET http://127.0.0.1:{origin.Port}/ HTTP/1.1\r\nHost: 127.0.0.1:{origin.Port}\r\nProxy-Authorization: {credential}\r\nConnection: close\r\n\r\n"));
        return await EndpointFixture.ReadHeader(client.GetStream(), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
    }
    int before = origin.Count;
    Check((await Send(own)).StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "Expected synthetic credentials failed positive control.");
    await Until(() => origin.Count > before, "authenticated origin positive control");
    before = origin.Count;
    int foreignBefore = proxy.ForeignCount;
    Check((await Send(other)).StartsWith("HTTP/1.1 407", StringComparison.Ordinal), "Swapped synthetic credentials were not rejected.");
    await Until(() => proxy.ForeignCount == foreignBefore + 1, "swapped credential rejection");
    Check(origin.Count == before, "Rejected synthetic credential reached origin.");
    Console.WriteLine("PASS own-credential positive control and swapped-credential rejection");
}
static async Task TestBrowserRoute(BrowserRun browser, EndpointFixture origin, EndpointFixture proxy,
    EndpointFixture otherOrigin, EndpointFixture otherProxy, string label)
{
    var oldOrigin = origin.Count; var oldProxy = proxy.Count; var oldMatched = Matched(origin, proxy);
    var priorMarkers = origin.Responses.Select(item => item.Marker).ToHashSet(StringComparer.Ordinal);
    var foreignBefore = otherProxy.ForeignCount;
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
    Check(otherProxy.ForeignCount == foreignBefore,
        "The other upstream observed this profile's synthetic credentials.");
    Console.WriteLine($"PASS profile {label} displayed a fresh fixture response matched to its authenticated proxy and origin");
}

sealed class BrowserRun : IDisposable
{
    private readonly ProcessStartInfo start;
    private readonly Guid profile = Guid.NewGuid();
    private readonly string profilePath;
    private Process? process;
    private AutomationElement? window;
    private bool uncertain;
    public BrowserRun(string executable, int originPort)
    {
        profilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AegisBrowser-WebView2-Experimental", profile.ToString("N"));
        if (Directory.Exists(profilePath) || File.Exists(profilePath)) throw new IOException("Synthetic profile collision.");
        start = new ProcessStartInfo(executable) { UseShellExecute = false };
        start.ArgumentList.Add("--engine=webview2-main");
        start.ArgumentList.Add("--qualification-profile=" + profile.ToString("D"));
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
        await InvokeMenu("Experimental loopback proxy test");
    }
    private async Task InvokeMenu(string name)
    {
        await Ui(() => { Invoke(Find(window!, "More browser actions", ControlType.Button)); return true; });
        AutomationElement? item = null;
        await WaitUi(() =>
        {
            item = Find(AutomationElement.RootElement, name, ControlType.MenuItem);
            return item is not null && item.Current.ProcessId == process!.Id && item.Current.IsEnabled;
        });
        await Ui(() => { Invoke(item); return true; });
    }
    public async Task ConfigureProxy(int proxyPort, string user, string password)
    {
        await InvokeMenu("Synthetic proxy settings");
        AutomationElement? dialog = null;
        await WaitUi(() =>
        {
            var criteria = new AndCondition(new PropertyCondition(AutomationElement.NameProperty, "Synthetic profile proxy settings"),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Window),
                new PropertyCondition(AutomationElement.ProcessIdProperty, process!.Id));
            dialog = AutomationElement.RootElement.FindFirst(TreeScope.Descendants, criteria);
            return dialog is not null;
        });
        await Ui(() =>
        {
            var host = Find(dialog!, "Proxy hostname or IP", ControlType.Edit) ?? throw new InvalidOperationException("Proxy host unavailable.");
            ((ValuePattern)host.GetCurrentPattern(ValuePattern.Pattern)).SetValue("127.0.0.1");
            var port = Find(dialog!, "Proxy port", ControlType.Spinner) ?? throw new InvalidOperationException("Proxy port unavailable.");
            if (port.TryGetCurrentPattern(RangeValuePattern.Pattern, out var range)) ((RangeValuePattern)range).SetValue(proxyPort);
            else
            {
                var edit = port.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit))
                    ?? throw new InvalidOperationException("Proxy port editor unavailable.");
                ((ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern)).SetValue(proxyPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            var auth = Find(dialog!, "Proxy requires authentication", ControlType.CheckBox) ?? throw new InvalidOperationException("Authentication control unavailable.");
            var toggle = (TogglePattern)auth.GetCurrentPattern(TogglePattern.Pattern);
            if (toggle.Current.ToggleState != ToggleState.On) toggle.Toggle();
            var userInput = Find(dialog!, "New proxy username", ControlType.Edit) ?? throw new InvalidOperationException("Username control unavailable.");
            var passInput = Find(dialog!, "New proxy password", ControlType.Edit) ?? throw new InvalidOperationException("Password control unavailable.");
            ((ValuePattern)userInput.GetCurrentPattern(ValuePattern.Pattern)).SetValue(user);
            ((ValuePattern)passInput.GetCurrentPattern(ValuePattern.Pattern)).SetValue(password);
            return true;
        });
        await Ui(() => { Invoke(Find(dialog!, "Save proxy configuration", ControlType.Button)); return true; });
        await WaitUi(() => Find(dialog!, "Test proxy connection", ControlType.Button)?.Current.IsEnabled == true);
        await Ui(() => { Invoke(Find(dialog!, "Test proxy connection", ControlType.Button)); return true; });
        await WaitUi(() => Find(dialog!, "Apply proxy", ControlType.Button)?.Current.IsEnabled == true);
        await Ui(() => { Invoke(Find(dialog!, "Apply proxy", ControlType.Button)); return true; });
        await WaitUi(() => Find(dialog!, "Apply proxy", ControlType.Button)?.Current.IsEnabled == true &&
            Find(window!, "Qualification one", ControlType.Document) is not null);
        await Ui(() => { Invoke(Find(dialog!, "Close proxy settings", ControlType.Button)); return true; });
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
    private readonly string? expectedCredential, foreignCredential;
    private int accepted, foreign;
    private readonly Task loop;
    public int Port { get; }
    public int Count => ports.Count;
    public int AcceptedCount => Volatile.Read(ref accepted);
    public int ForeignCount => Volatile.Read(ref foreign);
    public int[] SourcePorts => ports.ToArray();
    public (string Marker, int SourcePort)[] Responses => responses.ToArray();
    public EndpointFixture(bool proxy, int target, string? expectedCredential = null, string? foreignCredential = null)
    {
        if (proxy && (string.IsNullOrEmpty(expectedCredential) || string.IsNullOrEmpty(foreignCredential) || expectedCredential == foreignCredential))
            throw new ArgumentException("Distinct synthetic credentials are required for each proxy fixture.");
        this.proxy = proxy; this.target = target; this.expectedCredential = expectedCredential; this.foreignCredential = foreignCredential; listener.Start();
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
                var auth = header.Split("\r\n", StringSplitOptions.None)
                    .Where(line => line.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase))
                    .Select(line => line["Proxy-Authorization:".Length..].Trim()).ToArray();
                if (auth.Length != 1 || auth[0] != expectedCredential)
                {
                    if (auth.Length == 1 && auth[0] == foreignCredential) Interlocked.Increment(ref foreign);
                    await incoming.GetStream().WriteAsync("HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=synthetic\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), stop.Token);
                    continue;
                }
                Interlocked.Increment(ref accepted);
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
