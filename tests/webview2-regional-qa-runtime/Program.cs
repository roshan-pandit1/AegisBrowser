using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AegisBrowser;
using AegisBrowser.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        using var form = new FixtureForm();
        Application.Run(form);
        Environment.ExitCode = form.ExitCode;
    }
}

internal sealed class FixtureForm : Form
{
    private readonly LocalServer server = new();
    private readonly List<WebView2RegionalQa> controllers = [];
    private readonly List<WebView2> views = [];
    private readonly ConcurrentDictionary<string, JsonElement> results = new();
    private readonly TaskCompletionSource failed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int ExitCode { get; private set; } = 1;

    public FixtureForm()
    {
        Width = 600; Height = 400; Text = "Regional QA runtime fixture";
        Shown += async (_, _) => await RunAsync();
    }

    private async Task RunAsync()
    {
        try
        {
            foreach (var setting in new[]
            {
                new QaRegionalSettings { QaTimezoneId = "America/New_York", QaLocale = "en-US", QaAcceptLanguage = "en-US,en;q=0.9" },
                new QaRegionalSettings { QaTimezoneId = "Asia/Tokyo", QaLocale = "ja-JP", QaAcceptLanguage = "ja-JP,ja;q=0.9" }
            })
                await RunCaseAsync(setting).WaitAsync(TimeSpan.FromSeconds(45));
            Console.WriteLine("REGIONAL_QA_RUNTIME=PASS");
            ExitCode = 0;
        }
        catch (Exception e) { Console.Error.WriteLine("REGIONAL_QA_RUNTIME=FAIL " + e); }
        finally
        {
            foreach (var c in controllers) c.Dispose();
            foreach (var view in views) view.Dispose();
            server.Dispose();
            Close();
        }
    }

    private async Task RunCaseAsync(QaRegionalSettings settings)
    {
        results.Clear();
        var folder = Path.Combine(Environment.CurrentDirectory, "artifacts", "regional-qa-runtime", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var options = new CoreWebView2EnvironmentOptions
        {
            Language = settings.QaLocale,
            AdditionalBrowserArguments = QaCdpProtocol.AppendBrowserLanguageArguments(null, settings)
        };
        var environment = await CoreWebView2Environment.CreateAsync(null, folder, options);
        var main = await CreateViewAsync(environment, settings);
        main.CoreWebView2.NewWindowRequested += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            try
            {
                var popup = await CreateViewAsync(environment, settings);
                e.NewWindow = popup.CoreWebView2;
                e.Handled = true;
            }
            catch (Exception error) { failed.TrySetException(error); }
            finally { deferral.Complete(); }
        };
        main.CoreWebView2.Navigate($"http://127.0.0.1:{server.Port}/main.html");
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (results.Count < 6 && DateTime.UtcNow < until)
        {
            if (failed.Task.IsCompleted) await failed.Task;
            await Task.Delay(50);
        }
        if (failed.Task.IsCompleted) await failed.Task;
        foreach (var key in new[] { "main:main", "main:dedicated", "main:shared", "popup:main", "popup:dedicated", "popup:shared" })
        {
            if (!results.TryGetValue(key, out var value)) throw new InvalidOperationException($"Missing {key} for {settings.QaLocale}.");
            var timezone = value.GetProperty("timezone").GetString();
            var locale = value.GetProperty("locale").GetString();
            if (timezone != settings.QaTimezoneId || !string.Equals(locale, settings.QaLocale, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{settings.QaLocale} {key}: observed timezone={timezone}, locale={locale}.");
            Console.WriteLine($"PASS {settings.QaLocale} {key} timezone={timezone} locale={locale}");
        }
        foreach (var c in controllers) c.Dispose();
        controllers.Clear();
        foreach (var view in views) { Controls.Remove(view); view.Dispose(); }
        views.Clear();
    }

    private async Task<WebView2> CreateViewAsync(CoreWebView2Environment environment, QaRegionalSettings settings)
    {
        var view = new WebView2 { Dock = DockStyle.Fill };
        Controls.Add(view); views.Add(view);
        await view.EnsureCoreWebView2Async(environment);
        view.CoreWebView2.WebMessageReceived += (_, e) =>
        {
            try
            {
                using var json = JsonDocument.Parse(e.WebMessageAsJson);
                var root = json.RootElement;
                var key = root.GetProperty("page").GetString() + ":" + root.GetProperty("kind").GetString();
                results[key] = root.Clone();
                Console.WriteLine($"OBSERVED {settings.QaLocale} {key} timezone={root.GetProperty("timezone").GetString()} locale={root.GetProperty("locale").GetString()} language={root.GetProperty("language").GetString()}");
            }
            catch (Exception error) { failed.TrySetException(error); }
        };
        try
        {
            controllers.Add(await WebView2RegionalQa.ConfigureAsync(view.CoreWebView2, settings,
                () => failed.TrySetException(new InvalidOperationException("Regional worker configuration failed.")),
                (method, error) => Console.Error.WriteLine($"CDP_FAILURE {method}: {error.Message}")));
        }
        catch
        {
            // Capture the actual runtime values even when the production
            // preflight fails and refuses navigation.
            try
            {
                var observed = await view.CoreWebView2.ExecuteScriptAsync(
                    "JSON.stringify({locale:Intl.DateTimeFormat().resolvedOptions().locale,timezone:Intl.DateTimeFormat().resolvedOptions().timeZone,language:navigator.language})");
                Console.Error.WriteLine($"PREFLIGHT_OBSERVED requestedLocale={settings.QaLocale} requestedTimezone={settings.QaTimezoneId} actual={observed}");
            }
            catch (Exception error) { Console.Error.WriteLine($"PREFLIGHT_OBSERVATION_FAILED {error.Message}"); }
            throw;
        }
        Console.WriteLine("INITIAL_LOCALE " + await view.CoreWebView2.ExecuteScriptAsync("Intl.DateTimeFormat().resolvedOptions().locale"));
        if (Environment.GetEnvironmentVariable("AEGIS_QA_TEST_BCP") == "1")
        {
            try
            {
                await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setLocaleOverride", JsonSerializer.Serialize(new { locale = settings.QaLocale }));
                Console.WriteLine("BCP_LOCALE " + await view.CoreWebView2.ExecuteScriptAsync("Intl.DateTimeFormat().resolvedOptions().locale"));
            }
            catch (Exception e) { Console.WriteLine("BCP_FAILURE " + e.Message); }
        }
        return view;
    }
}

internal sealed class LocalServer : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly Task loop;
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
    public LocalServer() { listener.Start(); loop = ServeAsync(); }
    private async Task ServeAsync()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var client = await listener.AcceptTcpClientAsync(stop.Token);
                var stream = client.GetStream();
                var bytes = new List<byte>();
                var b = new byte[1];
                while (bytes.Count < 16384 && await stream.ReadAsync(b, stop.Token) == 1)
                {
                    bytes.Add(b[0]);
                    if (bytes.Count >= 4 && bytes.TakeLast(4).SequenceEqual(new byte[] { 13, 10, 13, 10 })) break;
                }
                var request = Encoding.ASCII.GetString(bytes.ToArray());
                var path = request.Split(' ')[1];
                var script = path.EndsWith(".js", StringComparison.Ordinal);
                var content = script ? Worker : Page;
                var body = Encoding.UTF8.GetBytes(content);
                var header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {(script ? "text/javascript" : "text/html")}; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(header, stop.Token);
                await stream.WriteAsync(body, stop.Token);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (stop.IsCancellationRequested) { }
        catch (SocketException) when (stop.IsCancellationRequested) { }
    }
    public void Dispose() { stop.Cancel(); listener.Stop(); try { loop.GetAwaiter().GetResult(); } catch (IOException) { } stop.Dispose(); }
    private const string Page = """
        <!doctype html><script>
        const page = location.pathname.includes('popup') ? 'popup' : 'main';
        const values = () => ({timezone: Intl.DateTimeFormat().resolvedOptions().timeZone, locale: Intl.DateTimeFormat().resolvedOptions().locale, language: navigator.language});
        const report = (kind, data) => chrome.webview.postMessage({page, kind, ...data});
        report('main', values());
        const worker = new Worker('/dedicated.js');
        worker.onmessage = e => report('dedicated', e.data); worker.postMessage('go');
        const shared = new SharedWorker('/shared.js');
        shared.port.onmessage = e => report('shared', e.data); shared.port.start(); shared.port.postMessage('go');
        if (page === 'main') window.open('/popup.html');
        </script>
        """;
    private const string Worker = """
        const values = () => ({timezone: Intl.DateTimeFormat().resolvedOptions().timeZone, locale: Intl.DateTimeFormat().resolvedOptions().locale, language: navigator.language});
        self.onmessage = () => self.postMessage(values());
        self.onconnect = e => { const port = e.ports[0]; port.onmessage = () => port.postMessage(values()); port.start(); };
        """;
}
