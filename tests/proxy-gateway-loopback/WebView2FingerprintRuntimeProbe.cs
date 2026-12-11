using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AegisBrowser.Core;
using Microsoft.Web.WebView2.Core;
using WinForms = System.Windows.Forms;
using WV2 = Microsoft.Web.WebView2.WinForms;

internal static class WebView2FingerprintRuntimeProbe
{
    public static async Task RunAsync()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            using var sync = new WinForms.WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(sync);
            using var ctx = new WinForms.ApplicationContext();
            sync.Post(async _ =>
            {
                try { await ProbeCoreAsync(); tcs.TrySetResult(); }
                catch (Exception ex) { tcs.TrySetException(ex); }
                finally { ctx.ExitThread(); }
            }, null);
            WinForms.Application.Run(ctx);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        await tcs.Task;
    }

    private static async Task ProbeCoreAsync()
    {
        using var server = new FpProbeServer();
        var dir = Path.Combine(Path.GetTempPath(), "aegis-fp-probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var customUa = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/158.0.0.0 Safari/537.36 Edg/158.0.0.0";
            var env = await CoreWebView2Environment.CreateAsync(null, dir, new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = $"--user-agent=\"{customUa}\""
            });
            using var form = new WinForms.Form
            {
                ShowInTaskbar = false,
                StartPosition = WinForms.FormStartPosition.Manual,
                Location = new System.Drawing.Point(-32000, -32000),
                Size = new System.Drawing.Size(1024, 700)
            };
            using var wv = new WV2.WebView2 { Dock = WinForms.DockStyle.Fill };
            form.Controls.Add(wv);
            form.Show();
            await wv.EnsureCoreWebView2Async(env);
            var core = wv.CoreWebView2;

            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
            {
                if (e.Request.Uri.EndsWith(".js", StringComparison.Ordinal))
                {
                    Console.WriteLine($"WRR_SEEN uri={e.Request.Uri} ctx={e.ResourceContext}");
                }
            };

            var uaMeta = new
            {
                userAgent = customUa,
                platform = "Win32",
                userAgentMetadata = new
                {
                    brands = new[]
                    {
                        new { brand = "Not/A)Brand", version = "8" },
                        new { brand = "Chromium", version = "158" },
                        new { brand = "Microsoft Edge", version = "158" }
                    },
                    fullVersionList = new[]
                    {
                        new { brand = "Not/A)Brand", version = "8.0.0.0" },
                        new { brand = "Chromium", version = "158.0.4370.74" },
                        new { brand = "Microsoft Edge", version = "158.0.4370.74" }
                    },
                    fullVersion = "158.0.4370.74",
                    platform = "Windows",
                    platformVersion = "15.0.0",
                    architecture = "x86",
                    model = "",
                    mobile = false,
                    bitness = "64",
                    wow64 = false
                }
            };

            var devMetrics = new
            {
                width = 0,
                height = 0,
                deviceScaleFactor = 1.25,
                mobile = false,
                screenWidth = 2560,
                screenHeight = 1440,
                positionX = 0,
                positionY = 0,
                dontSetVisibleSize = true,
                screenOrientation = new { type = "landscapePrimary", angle = 0 }
            };

            async Task TryCdp(string? s, string tag, string m, object p)
            {
                var json = p is string str ? str : JsonSerializer.Serialize(p);
                try
                {
                    var r = s is null
                        ? await core.CallDevToolsProtocolMethodAsync(m, json).WaitAsync(TimeSpan.FromSeconds(2))
                        : await core.CallDevToolsProtocolMethodForSessionAsync(s, m, json).WaitAsync(TimeSpan.FromSeconds(2));
                    Console.WriteLine($"CDP_OK [{tag}] {m} -> {r}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"CDP_ERR [{tag}] {m} -> {ex.GetType().Name}: {ex.Message}");
                }
            }

            await TryCdp(null, "main", "Emulation.setDeviceMetricsOverride", devMetrics);
            await TryCdp(null, "main", "Emulation.setUserAgentOverride", uaMeta);
            await TryCdp(null, "main", "Emulation.setHardwareConcurrencyOverride", new { hardwareConcurrency = 12 });
            await TryCdp(null, "main", "Emulation.setAutomationOverride", new { enabled = false });
            await TryCdp(null, "main", "Fetch.enable", new
            {
                patterns = new[]
                {
                    new { urlPattern = "*", resourceType = "Script", requestStage = "Response" },
                    new { urlPattern = "*", resourceType = "Other", requestStage = "Response" }
                }
            });

            var fetchReceiver = core.GetDevToolsProtocolEventReceiver("Fetch.requestPaused");
            fetchReceiver.DevToolsProtocolEventReceived += async (_, e) =>
            {
                var evSession = string.IsNullOrEmpty(e.SessionId) ? null : e.SessionId;
                using var doc = JsonDocument.Parse(e.ParameterObjectAsJson);
                var root = doc.RootElement;
                var reqId = root.GetProperty("requestId").GetString()!;
                var url = root.GetProperty("request").GetProperty("url").GetString()!;
                var rType = root.TryGetProperty("resourceType", out var rt) ? rt.GetString() : "?";
                Console.WriteLine($"FETCH_PAUSED session={evSession ?? "main"} url={url} type={rType}");
                Task<string> CallFetch(string method, object payload) =>
                    evSession is null
                        ? core.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(payload))
                        : core.CallDevToolsProtocolMethodForSessionAsync(evSession, method, JsonSerializer.Serialize(payload));
                try
                {
                    if (url.EndsWith("/shared.js", StringComparison.Ordinal) || url.EndsWith("/sw.js", StringComparison.Ordinal))
                    {
                        var bodyRes = await CallFetch("Fetch.getResponseBody", new { requestId = reqId });
                        using var bDoc = JsonDocument.Parse(bodyRes);
                        var rawBody = bDoc.RootElement.GetProperty("body").GetString()!;
                        var isB64 = bDoc.RootElement.GetProperty("base64Encoded").GetBoolean();
                        var text = isB64 ? Encoding.UTF8.GetString(Convert.FromBase64String(rawBody)) : rawBody;
                        var injected = "self.__injectedPrelude = true;\n" + text;
                        var b64Out = Convert.ToBase64String(Encoding.UTF8.GetBytes(injected));
                        var statusCode = root.TryGetProperty("responseStatusCode", out var sc) ? sc.GetInt32() : 200;
                        var headers = root.GetProperty("responseHeaders");
                        await CallFetch("Fetch.fulfillRequest", new
                        {
                            requestId = reqId,
                            responseCode = statusCode,
                            responseHeaders = headers,
                            body = b64Out
                        });
                        return;
                    }
                    await CallFetch("Fetch.continueRequest", new { requestId = reqId });
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"FETCH_ERR {url}: {ex.Message}");
                }
            };

            var attachReceiver = core.GetDevToolsProtocolEventReceiver("Target.attachedToTarget");
            attachReceiver.DevToolsProtocolEventReceived += async (_, e) =>
            {
                using var doc = JsonDocument.Parse(e.ParameterObjectAsJson);
                var session = doc.RootElement.GetProperty("sessionId").GetString()!;
                var type = doc.RootElement.GetProperty("targetInfo").GetProperty("type").GetString()!;
                var waiting = doc.RootElement.GetProperty("waitingForDebugger").GetBoolean();
                Console.WriteLine($"ATTACHED type={type} waiting={waiting}");
                if (type == "service_worker")
                {
                    await TryCdp(session, type, "Network.setUserAgentOverride", uaMeta);
                    await TryCdp(session, type, "Fetch.enable", new
                    {
                        patterns = new[]
                        {
                            new { urlPattern = "*", requestStage = "Response" }
                        }
                    });
                    await TryCdp(session, type, "Target.setAutoAttach", QaCdpProtocol.AutoAttach);
                    if (waiting) await TryCdp(session, type, "Runtime.runIfWaitingForDebugger", "{}");
                    return;
                }
                await TryCdp(session, type, "Emulation.setUserAgentOverride", uaMeta);
                await TryCdp(session, type, "Emulation.setHardwareConcurrencyOverride", new { hardwareConcurrency = 12 });
                await TryCdp(session, type, "Runtime.evaluate", new { expression = "self.__workerEvalOk = true;" });
                await TryCdp(session, type, "Target.setAutoAttach", QaCdpProtocol.AutoAttach);
                if (waiting) await TryCdp(session, type, "Runtime.runIfWaitingForDebugger", "{}");
            };
            await TryCdp(null, "main", "Target.setAutoAttach", QaCdpProtocol.AutoAttach);

            var reports = new ConcurrentDictionary<string, string>();
            core.WebMessageReceived += (_, e) =>
            {
                using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                var k = doc.RootElement.GetProperty("kind").GetString()!;
                reports[k] = e.WebMessageAsJson;
                Console.WriteLine($"REPORT [{k}] = {e.WebMessageAsJson}");
            };

            core.Navigate($"http://127.0.0.1:{server.Port}/main.html");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (reports.Count < 4 && sw.Elapsed < TimeSpan.FromSeconds(10))
                await Task.Delay(50);

            form.Close();
        }
        finally
        {
            await Task.Delay(300);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private sealed class FpProbeServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource cts = new();
        public int Port { get; }
        public FpProbeServer()
        {
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ = LoopAsync();
        }
        private async Task LoopAsync()
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var c = await listener.AcceptTcpClientAsync(cts.Token);
                    _ = HandleAsync(c);
                }
            }
            catch { }
        }
        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var s = client.GetStream();
                    var buf = new List<byte>();
                    var one = new byte[1];
                    while (buf.Count < 16384 && await s.ReadAsync(one, cts.Token) == 1)
                    {
                        buf.Add(one[0]);
                        var n = buf.Count;
                        if (n >= 4 && buf[n - 4] == 13 && buf[n - 3] == 10 && buf[n - 2] == 13 && buf[n - 1] == 10) break;
                    }
                    var req = Encoding.ASCII.GetString(buf.ToArray());
                    if (string.IsNullOrEmpty(req)) return;
                    var lines = req.Split("\r\n");
                    var path = lines[0].Split(' ')[1];
                    var headersDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var l in lines.Skip(1))
                    {
                        var idx = l.IndexOf(':');
                        if (idx > 0) headersDict[l[..idx].Trim()] = l[(idx + 1)..].Trim();
                    }

                    var ct = "text/html; charset=utf-8";
                    string body;
                    if (path.StartsWith("/ch-echo", StringComparison.Ordinal))
                    {
                        ct = "application/json; charset=utf-8";
                        body = JsonSerializer.Serialize(new
                        {
                            ua = headersDict.GetValueOrDefault("User-Agent", ""),
                            chUa = headersDict.GetValueOrDefault("Sec-CH-UA", ""),
                            chPlatVer = headersDict.GetValueOrDefault("Sec-CH-UA-Platform-Version", ""),
                            chFullList = headersDict.GetValueOrDefault("Sec-CH-UA-Full-Version-List", ""),
                            secFetchDest = headersDict.GetValueOrDefault("Sec-Fetch-Dest", "")
                        });
                    }
                    else if (path.StartsWith("/worker.js", StringComparison.Ordinal))
                    {
                        ct = "application/javascript; charset=utf-8";
                        body = WorkerBody("dedicated");
                    }
                    else if (path.StartsWith("/shared.js", StringComparison.Ordinal))
                    {
                        ct = "application/javascript; charset=utf-8";
                        Console.WriteLine($"SERVER_SAW /shared.js dest={headersDict.GetValueOrDefault("Sec-Fetch-Dest", "")}");
                        body = WorkerBody("shared");
                    }
                    else if (path.StartsWith("/sw.js", StringComparison.Ordinal))
                    {
                        ct = "application/javascript; charset=utf-8";
                        Console.WriteLine($"SERVER_SAW /sw.js dest={headersDict.GetValueOrDefault("Sec-Fetch-Dest", "")}");
                        body = """
                            self.addEventListener('install', () => self.skipWaiting());
                            self.addEventListener('activate', e => e.waitUntil(self.clients.claim()));
                            self.addEventListener('message', async e => {
                                const h = await navigator.userAgentData.getHighEntropyValues(['platformVersion', 'fullVersionList', 'architecture', 'bitness']);
                                const net = await fetch('/ch-echo').then(r => r.json());
                                e.ports[0].postMessage({
                                    kind: 'service_worker',
                                    prelude: !!self.__injectedPrelude,
                                    hc: navigator.hardwareConcurrency,
                                    dm: navigator.deviceMemory,
                                    ua: navigator.userAgent,
                                    hePlatVer: h.platformVersion,
                                    heFull: h.fullVersionList,
                                    net
                                });
                            });
                            """;
                    }
                    else
                    {
                        body = """
                            <!doctype html><body><script>
                            (async () => {
                                const h = await navigator.userAgentData.getHighEntropyValues(['platformVersion', 'fullVersionList', 'architecture', 'bitness']);
                                const net = await fetch('/ch-echo').then(r => r.json());
                                chrome.webview.postMessage({
                                    kind: 'main',
                                    sw: screen.width, sh: screen.height, aw: screen.availWidth, ah: screen.availHeight,
                                    iw: innerWidth, ih: innerHeight, ow: outerWidth, oh: outerHeight,
                                    dpr: devicePixelRatio,
                                    mqW: matchMedia('(device-width: 2560px)').matches,
                                    wd: navigator.webdriver,
                                    hc: navigator.hardwareConcurrency,
                                    dm: navigator.deviceMemory,
                                    hePlatVer: h.platformVersion,
                                    net
                                });
                                const w = new Worker('/worker.js');
                                w.onmessage = e => chrome.webview.postMessage(e.data);
                                w.postMessage('go');
                                const sh = new SharedWorker('/shared.js');
                                sh.port.onmessage = e => chrome.webview.postMessage(e.data);
                                sh.port.start(); sh.port.postMessage('go');
                                const reg = await navigator.serviceWorker.register('/sw.js');
                                await navigator.serviceWorker.ready;
                                const sw = reg.active || reg.installing || reg.waiting;
                                const mc = new MessageChannel();
                                mc.port1.onmessage = e => chrome.webview.postMessage(e.data);
                                sw.postMessage('go', [mc.port2]);
                            })();
                            </script></body>
                            """;
                    }
                    var bodyBytes = Encoding.UTF8.GetBytes(body);
                    var hdr = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Type: {ct}\r\nAccept-CH: Sec-CH-UA-Platform-Version, Sec-CH-UA-Full-Version-List, Sec-CH-UA-Arch, Sec-CH-UA-Bitness\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n");
                    await s.WriteAsync(hdr, cts.Token);
                    await s.WriteAsync(bodyBytes, cts.Token);
                }
                catch { }
            }
        }

        private static string WorkerBody(string kind) => $$"""
            async function run() {
                const h = await navigator.userAgentData.getHighEntropyValues(['platformVersion', 'fullVersionList', 'architecture', 'bitness']);
                const net = await fetch('/ch-echo').then(r => r.json());
                return {
                    kind: '{{kind}}',
                    prelude: !!self.__injectedPrelude,
                    evalOk: !!self.__workerEvalOk,
                    hc: navigator.hardwareConcurrency,
                    dm: navigator.deviceMemory,
                    ua: navigator.userAgent,
                    hePlatVer: h.platformVersion,
                    heFull: h.fullVersionList,
                    net
                };
            }
            self.onmessage = async () => self.postMessage(await run());
            self.onconnect = e => { const p = e.ports[0]; p.onmessage = async () => p.postMessage(await run()); p.start(); };
            """;

        public void Dispose()
        {
            cts.Cancel();
            listener.Stop();
            cts.Dispose();
        }
    }
}
