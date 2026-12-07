using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AegisBrowser;
using AegisBrowser.Core;
using Microsoft.Web.WebView2.Core;
using WinForms = System.Windows.Forms;
using WV2 = Microsoft.Web.WebView2.WinForms;

internal static class WebView2HardeningAndRegionalQaTests
{
    public static async Task RunAllAsync(Action<bool, string> check)
    {
        await RunOnStaAsync(async () =>
        {
            await RunProxyLeakHardeningAndHotSwapTestsAsync(check);
            await RunRegionalQaBelgradeConsistencyTestsAsync(check);
            await RunBlankRegionalQaHostDefaultsTestAsync(check);
            await RunPerProfileStorageAndCredentialIsolationTestsAsync(check);
        });
    }

    private static async Task RunProxyLeakHardeningAndHotSwapTestsAsync(Action<bool, string> check)
    {
        using var origin = new ProbeHttpServer();
        using var socksServer = new DomainCapturingSocks5hServer(origin.Port);
        using var httpProxy = new HostnameCapturingHttpProxyServer(origin.Port);
        await using var gateway = LoopbackProxyGateway.StartStandardProfile();

        var compat = new PrivacyConfiguration { Mode = PrivacyMode.WebCompatibility }.Effective();
        var browserArgs = WebView2ParityPolicy.BuildBrowserArguments(compat, gateway.Endpoint.Port) ?? "";
        check(browserArgs.Contains($"--proxy-server=http://127.0.0.1:{gateway.Endpoint.Port}", StringComparison.Ordinal) &&
              browserArgs.Contains("--proxy-bypass-list=<-loopback>", StringComparison.Ordinal) &&
              browserArgs.Contains("--disable-quic", StringComparison.Ordinal) &&
              browserArgs.Contains("--dns-prefetch-disable", StringComparison.Ordinal) &&
              browserArgs.Contains("--host-resolver-rules=\"MAP * ~NOTFOUND , EXCLUDE 127.0.0.1\"", StringComparison.Ordinal) &&
              browserArgs.Contains("--force-webrtc-ip-handling-policy=disable_non_proxied_udp", StringComparison.Ordinal),
            "proxied WebView2 browser arguments enforce QUIC/DNS-prefetch disable, host-resolver block, and WebRTC proxy-only UDP");

        var userData = CreateTempDir("aegis-wv2-hardening-");
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, userData, new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = browserArgs,
                EnableTrackingPrevention = WebView2ParityPolicy.TrackingPreventionEnabled(compat)
            });

            using var host = CreateHiddenHostForm(out var wv);
            await wv.EnsureCoreWebView2Async(env);
            var core = wv.CoreWebView2;

            // 1. Direct mode keeps 127.0.0.1 loopback connectivity working cleanly.
            gateway.SwitchToDirect();
            await NavigateAndWaitAsync(core, $"http://127.0.0.1:{origin.Port}/echo-page");
            var directBody = await EvalStringAsync(core, "document.body.innerText");
            check(directBody.Contains("\"ok\":true", StringComparison.Ordinal),
                "No proxy (direct) mode preserves 127.0.0.1 loopback connectivity under hardened browser flags");

            // 2. WebRTC ICE gathering must not leak non-proxied host UDP IPv4/IPv6 candidates.
            var webrtcCandidates = await EvalAsyncScriptAsync(core, """
                (async () => {
                    const candidates = [];
                    const pc = new RTCPeerConnection({ iceServers: [] });
                    pc.createDataChannel('leak-check');
                    await new Promise(resolve => {
                        const timer = setTimeout(resolve, 1500);
                        pc.onicecandidate = e => {
                            if (e.candidate && e.candidate.candidate) {
                                candidates.push(e.candidate.candidate);
                            } else if (!e.candidate) {
                                clearTimeout(timer);
                                resolve();
                            }
                        };
                        pc.createOffer().then(o => pc.setLocalDescription(o)).catch(() => { clearTimeout(timer); resolve(); });
                    });
                    pc.close();
                    return candidates;
                })()
                """);
            var leakedUdpHostIp = webrtcCandidates.EnumerateArray()
                .Select(c => c.GetString() ?? "")
                .Any(c => c.Contains(" udp ", StringComparison.OrdinalIgnoreCase) &&
                          !c.Contains(".local ", StringComparison.OrdinalIgnoreCase) &&
                          !c.Contains(" 127.0.0.1 ", StringComparison.Ordinal));
            check(!leakedUdpHostIp,
                "WebRTC ICE gathering exposes zero non-proxied local host UDP IP candidates");

            // 3. Hot-swap live to SOCKS5h and navigate to an unresolvable remote hostname:
            //    must succeed only if WebView2 + LoopbackProxyGateway send ATYP=0x03 domain bytes without local DNS.
            gateway.SwitchToUpstream(ProxyProtocol.Socks5, socksServer.Endpoint);
            await NavigateAndWaitAsync(core, $"http://remote-belgrade-qa.invalid:{origin.Port}/echo-page");
            var socksBody = await EvalStringAsync(core, "document.body.innerText");
            check(socksBody.Contains("\"ok\":true", StringComparison.Ordinal) &&
                  socksServer.ObservedAtyp03Domains.Contains("remote-belgrade-qa.invalid") &&
                  !socksServer.SawRawIpForTestHost,
                $"SOCKS5h live hot-swap forwards unresolvable remote hostname via ATYP=0x03 without local DNS lookup (body={socksBody}, domains=[{string.Join(",", socksServer.ObservedAtyp03Domains)}])");

            // 4. Hot-swap live to HTTP upstream proxy and verify raw hostname forwarding without local DNS.
            gateway.SwitchToUpstream(ProxyProtocol.Http, httpProxy.Endpoint);
            await NavigateAndWaitAsync(core, $"http://http-target-qa.invalid:{origin.Port}/echo-page");
            var httpBody = await EvalStringAsync(core, "document.body.innerText");
            check(httpBody.Contains("\"ok\":true", StringComparison.Ordinal) &&
                  httpProxy.ObservedTargetHosts.Contains("http-target-qa.invalid"),
                $"HTTP proxy live hot-swap forwards raw destination hostname without local DNS lookup (body={httpBody}, hosts=[{string.Join(",", httpProxy.ObservedTargetHosts)}])");

            // 5. Hot-swap back to Direct mode and verify 127.0.0.1 loopback still succeeds.
            gateway.SwitchToDirect();
            await NavigateAndWaitAsync(core, $"http://127.0.0.1:{origin.Port}/echo-page?after=hotswap");
            var directAfterBody = await EvalStringAsync(core, "document.body.innerText");
            check(directAfterBody.Contains("\"ok\":true", StringComparison.Ordinal),
                "switching back from active proxy to No proxy (direct) keeps 127.0.0.1 loopback requests working");

            host.Close();
        }
        finally
        {
            await DeleteTempDirSafeAsync(userData);
        }
    }

    private static async Task RunRegionalQaBelgradeConsistencyTestsAsync(Action<bool, string> check)
    {
        using var serverA = new ProbeHttpServer();
        using var serverB = new ProbeHttpServer();
        serverA.CrossOriginPort = serverB.Port;
        serverB.CrossOriginPort = serverA.Port;
        using var socksServer = new MultiHostSocks5hServer(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["site-a.qa.invalid"] = serverA.Port,
            ["site-b.qa.invalid"] = serverB.Port
        });
        await using var gateway = LoopbackProxyGateway.StartStandardProfile();
        gateway.SwitchToDirect();

        var belgradeQa = new QaRegionalSettings
        {
            QaTimezoneId = "Europe/Belgrade",
            QaLocale = "sr-RS",
            QaAcceptLanguage = "sr-RS,sr;q=0.9",
            QaLatitude = 44.7866,
            QaLongitude = 20.4489
        };
        belgradeQa.Validate();
        belgradeQa.RequireQualifiedRuntime(runtimeQualified: true);

        var compat = new PrivacyConfiguration { Mode = PrivacyMode.WebCompatibility }.Effective();
        var args = QaCdpProtocol.AppendBrowserLanguageArguments(
            WebView2ParityPolicy.BuildBrowserArguments(compat, gateway.Endpoint.Port),
            belgradeQa);

        var userData = CreateTempDir("aegis-wv2-belgrade-qa-");
        try
        {
            var prevTz = Environment.GetEnvironmentVariable("TZ");
            CoreWebView2Environment env;
            try
            {
                Environment.SetEnvironmentVariable("TZ", belgradeQa.QaTimezoneId);
                env = await CoreWebView2Environment.CreateAsync(null, userData, new CoreWebView2EnvironmentOptions
                {
                    Language = belgradeQa.QaLocale,
                    AdditionalBrowserArguments = args,
                    EnableTrackingPrevention = WebView2ParityPolicy.TrackingPreventionEnabled(compat)
                });
            }
            finally
            {
                Environment.SetEnvironmentVariable("TZ", prevTz);
            }

            using var host = CreateHiddenHostForm(out var wv);
            await wv.EnsureCoreWebView2Async(env);
            var core = wv.CoreWebView2;

            var qaFailed = false;
            Exception? qaDiagnosticError = null;
            using var regionalQa = await WebView2RegionalQa.ConfigureAsync(
                core,
                belgradeQa,
                () => qaFailed = true,
                (_, ex) => qaDiagnosticError = ex);

            core.PermissionRequested += (_, e) =>
            {
                if (e.PermissionKind == CoreWebView2PermissionKind.Geolocation)
                {
                    e.State = CoreWebView2PermissionState.Allow;
                    e.SavesInProfile = false;
                    e.Handled = true;
                }
            };

            var reports = new ConcurrentDictionary<string, JsonElement>();
            core.WebMessageReceived += (_, e) =>
            {
                using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                if (doc.RootElement.TryGetProperty("kind", out var kindProp) && kindProp.GetString() is { } kind)
                    reports[kind] = doc.RootElement.Clone();
            };

            // 1. Secure-context loopback probe covering main frame, same-origin iframe, cross-port iframe,
            //    DedicatedWorker, SharedWorker, and ServiceWorker.
            core.Navigate($"http://127.0.0.1:{serverA.Port}/main.html");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string[] expectedRealms = ["main", "iframe", "oopif", "dedicated", "shared", "service_worker"];
            while (expectedRealms.Any(r => !reports.ContainsKey(r)) && !qaFailed && sw.Elapsed < TimeSpan.FromSeconds(15))
                await Task.Delay(50);

            check(!qaFailed && qaDiagnosticError is null,
                "WebView2RegionalQa attaches main frame, iframes, and all Web Worker types without CDP failure");

            foreach (var realm in expectedRealms)
            {
                check(reports.TryGetValue(realm, out var r), $"regional QA probe report received from {realm}");
                var tz = r.GetProperty("tz").GetString();
                var loc = r.GetProperty("loc").GetString();
                var lang = r.GetProperty("lang").GetString();
                var langs = r.GetProperty("langs").EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
                var jan = r.GetProperty("jan").GetInt32();
                var jul = r.GetProperty("jul").GetInt32();
                var httpAcceptLang = r.GetProperty("httpAcceptLang").GetString() ?? "";

                check(tz == "Europe/Belgrade" && jan == -60 && jul == -120,
                    $"Europe/Belgrade IANA timezone and CET/CEST offsets (-60/-120) match in {realm} (got tz={tz}, jan={jan}, jul={jul})");
                check(string.Equals(loc, "sr-RS", StringComparison.OrdinalIgnoreCase) &&
                      string.Equals(lang, "sr-RS", StringComparison.OrdinalIgnoreCase) &&
                      langs.SequenceEqual(["sr-RS", "sr"]) &&
                      httpAcceptLang.StartsWith("sr-RS,sr;q=0.9", StringComparison.OrdinalIgnoreCase),
                    $"sr-RS Intl locale, clean navigator.languages ['sr-RS','sr'], and HTTP Accept-Language match in {realm} (got loc={loc}, lang={lang}, langs=[{string.Join(",", langs)}], http={httpAcceptLang})");
            }

            // 2. Geolocation override verification on Europe/Belgrade coordinates.
            var geoVal = await EvalAsyncScriptAsync(core, """
                new Promise((resolve, reject) => {
                    navigator.geolocation.getCurrentPosition(
                        p => resolve({ lat: p.coords.latitude, lon: p.coords.longitude }),
                        err => reject(new Error(err.message)),
                        { timeout: 5000 }
                    );
                })
                """);
            var lat = geoVal.GetProperty("lat").GetDouble();
            var lon = geoVal.GetProperty("lon").GetDouble();
            check(Math.Abs(lat - 44.7866) < 0.0001 && Math.Abs(lon - 20.4489) < 0.0001,
                "regional QA geolocation override returns Belgrade coordinates (44.7866, 20.4489)");

            // 3. Genuine cross-site Out-Of-Process Iframe (OOPIF) probe across distinct eTLD+1 sites via SOCKS5h gateway.
            gateway.SwitchToUpstream(ProxyProtocol.Socks5, socksServer.Endpoint);
            core.Navigate($"http://site-a.qa.invalid:{serverA.Port}/cross-site.html");
            sw.Restart();
            while (!reports.ContainsKey("cross_site_oopif") && !qaFailed && sw.Elapsed < TimeSpan.FromSeconds(15))
                await Task.Delay(50);

            check(!qaFailed && reports.TryGetValue("cross_site_oopif", out var oopifReport) &&
                  oopifReport.GetProperty("tz").GetString() == "Europe/Belgrade" &&
                  string.Equals(oopifReport.GetProperty("loc").GetString(), "sr-RS", StringComparison.OrdinalIgnoreCase) &&
                  string.Equals(oopifReport.GetProperty("lang").GetString(), "sr-RS", StringComparison.OrdinalIgnoreCase) &&
                  oopifReport.GetProperty("langs").EnumerateArray().Select(x => x.GetString() ?? "").SequenceEqual(["sr-RS", "sr"]) &&
                  oopifReport.GetProperty("jan").GetInt32() == -60 &&
                  oopifReport.GetProperty("jul").GetInt32() == -120 &&
                  (oopifReport.GetProperty("httpAcceptLang").GetString() ?? "").StartsWith("sr-RS,sr;q=0.9", StringComparison.OrdinalIgnoreCase),
                "cross-site out-of-process iframe (site-a.qa.invalid -> site-b.qa.invalid) receives Europe/Belgrade and sr-RS before script execution");

            host.Close();
        }
        finally
        {
            await DeleteTempDirSafeAsync(userData);
        }
    }

    private static async Task RunBlankRegionalQaHostDefaultsTestAsync(Action<bool, string> check)
    {
        var blank = new QaRegionalSettings();
        check(!blank.HasOverrides &&
              QaCdpProtocol.MainFrameOverrides(blank).Count == 0 &&
              QaCdpProtocol.AppendBrowserLanguageArguments(null, blank) is null,
            "blank QaRegionalSettings emits zero CDP overrides or browser language flags");

        using var server = new ProbeHttpServer();
        var userData = CreateTempDir("aegis-wv2-blank-qa-");
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, userData, new CoreWebView2EnvironmentOptions());
            using var host = CreateHiddenHostForm(out var wv);
            await wv.EnsureCoreWebView2Async(env);
            var core = wv.CoreWebView2;

            var reports = new ConcurrentDictionary<string, JsonElement>();
            core.WebMessageReceived += (_, e) =>
            {
                using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                if (doc.RootElement.TryGetProperty("kind", out var k) && k.GetString() is { } kind)
                    reports[kind] = doc.RootElement.Clone();
            };

            core.Navigate($"http://127.0.0.1:{server.Port}/blank-check.html");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while ((!reports.ContainsKey("blank_main") || !reports.ContainsKey("blank_worker")) && sw.Elapsed < TimeSpan.FromSeconds(10))
                await Task.Delay(50);

            check(reports.TryGetValue("blank_main", out var main) &&
                  reports.TryGetValue("blank_worker", out var worker) &&
                  !string.IsNullOrWhiteSpace(main.GetProperty("tz").GetString()) &&
                  main.GetProperty("tz").GetString() == worker.GetProperty("tz").GetString() &&
                  !string.IsNullOrWhiteSpace(main.GetProperty("loc").GetString()) &&
                  main.GetProperty("langs").EnumerateArray().All(x => !(x.GetString() ?? "").Contains(';')),
                "profiles with blank Regional QA fields preserve coherent host timezone, locale, and workers without regressions");

            host.Close();
        }
        finally
        {
            await DeleteTempDirSafeAsync(userData);
        }
    }

    private static async Task RunPerProfileStorageAndCredentialIsolationTestsAsync(Action<bool, string> check)
    {
        using var server = new IsolationHttpServer();
        var profilesRoot = CreateTempDir("aegis-wv2-profile-iso-");
        try
        {
            var repo = new ProfileRepository(profilesRoot);
            var alphaDef = repo.Create("iso-alpha");
            var betaDef = repo.Create("iso-beta");
            var vault = new ProxyCredentialVault(profilesRoot);

            var alphaCredId = vault.Store(alphaDef.Id, new ProxyCredentials("alpha-user", "alpha-secret-pw"));
            var betaCredId = vault.Store(betaDef.Id, new ProxyCredentials("beta-user", "beta-secret-pw"));

            var crossReadRejected = false;
            try
            {
                _ = vault.Read(betaDef.Id, alphaCredId);
            }
            catch (Exception)
            {
                crossReadRejected = true;
            }
            check(crossReadRejected, "DPAPI proxy credentials stored for profile A are strictly rejected under profile B");
            var alphaCred = vault.Read(alphaDef.Id, alphaCredId);
            var betaCred = vault.Read(betaDef.Id, betaCredId);
            check(alphaCred.Username == "alpha-user" && betaCred.Username == "beta-user",
                "each profile reads only its own DPAPI-bound proxy credentials");

            var alphaPath = BrowserPolicy.ProfilePath(profilesRoot, alphaDef.Slug);
            var betaPath = BrowserPolicy.ProfilePath(profilesRoot, betaDef.Slug);
            using var alphaLease = new ProfileLease(alphaPath);
            using var betaLease = new ProfileLease(betaPath);
            var alphaWv2Folder = WebView2StandardProfile.PrepareUserDataFolder(profilesRoot, alphaDef.Slug, alphaLease);
            var betaWv2Folder = WebView2StandardProfile.PrepareUserDataFolder(profilesRoot, betaDef.Slug, betaLease);
            WebView2ProfilePaths.RequireDistinct([alphaWv2Folder, betaWv2Folder]);

            // Populate cookies, localStorage, IndexedDB, Cache Storage, HTTP cache, and ServiceWorker in Profile Alpha.
            server.CurrentCacheOwner = "alpha";
            var envAlpha = await CoreWebView2Environment.CreateAsync(null, alphaWv2Folder, new CoreWebView2EnvironmentOptions());
            using (var hostAlpha = CreateHiddenHostForm(out var wvAlpha))
            {
                await wvAlpha.EnsureCoreWebView2Async(envAlpha);
                var alphaDone = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
                wvAlpha.CoreWebView2.WebMessageReceived += (_, e) =>
                {
                    using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                    alphaDone.TrySetResult(doc.RootElement.Clone());
                };
                wvAlpha.CoreWebView2.Navigate($"http://127.0.0.1:{server.Port}/write-alpha");
                var alphaState = await alphaDone.Task.WaitAsync(TimeSpan.FromSeconds(15));
                check(alphaState.GetProperty("ls").GetString() == "alpha" &&
                      alphaState.GetProperty("idb").GetString() == "alpha" &&
                      alphaState.GetProperty("cacheApi").GetString() == "alpha" &&
                      alphaState.GetProperty("httpCache").GetString() == "alpha" &&
                      alphaState.GetProperty("swCount").GetInt32() == 1 &&
                      alphaState.GetProperty("cookie").GetString()!.Contains("js_cookie=alpha_js", StringComparison.Ordinal),
                    "profile A populates cookies, LocalStorage, IndexedDB, Cache Storage, HTTP cache, and ServiceWorker in its UserDataFolder");
                hostAlpha.Close();
            }

            // Now inspect the exact same origin from Profile Beta: zero state from Profile Alpha may appear.
            server.CurrentCacheOwner = "beta";
            var envBeta = await CoreWebView2Environment.CreateAsync(null, betaWv2Folder, new CoreWebView2EnvironmentOptions());
            using (var hostBeta = CreateHiddenHostForm(out var wvBeta))
            {
                await wvBeta.EnsureCoreWebView2Async(envBeta);
                var betaDone = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
                wvBeta.CoreWebView2.WebMessageReceived += (_, e) =>
                {
                    using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                    betaDone.TrySetResult(doc.RootElement.Clone());
                };
                wvBeta.CoreWebView2.Navigate($"http://127.0.0.1:{server.Port}/read-beta");
                var betaState = await betaDone.Task.WaitAsync(TimeSpan.FromSeconds(15));
                check(string.IsNullOrEmpty(server.LastBetaCookieHeader) &&
                      string.IsNullOrEmpty(betaState.GetProperty("cookie").GetString()) &&
                      betaState.GetProperty("ls").ValueKind == JsonValueKind.Null &&
                      betaState.GetProperty("idbCount").GetInt32() == 0 &&
                      betaState.GetProperty("cacheKeys").GetInt32() == 0 &&
                      betaState.GetProperty("swCount").GetInt32() == 0 &&
                      betaState.GetProperty("httpCache").GetString() == "beta",
                    "profile B has zero leakage of HTTP/JS cookies, LocalStorage, IndexedDB, Cache Storage, HTTP cache, or ServiceWorkers from profile A");
                hostBeta.Close();
            }
        }
        finally
        {
            await DeleteTempDirSafeAsync(profilesRoot);
        }
    }

    private static WinForms.Form CreateHiddenHostForm(out WV2.WebView2 webView)
    {
        var form = new WinForms.Form
        {
            ShowInTaskbar = false,
            StartPosition = WinForms.FormStartPosition.Manual,
            Location = new System.Drawing.Point(-32000, -32000),
            Size = new System.Drawing.Size(800, 600)
        };
        webView = new WV2.WebView2 { Dock = WinForms.DockStyle.Fill };
        form.Controls.Add(webView);
        form.Show();
        return form;
    }

    private static async Task NavigateAndWaitAsync(CoreWebView2 core, string url)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? s, CoreWebView2NavigationCompletedEventArgs e)
        {
            core.NavigationCompleted -= Handler;
            tcs.TrySetResult(e.IsSuccess);
        }
        core.NavigationCompleted += Handler;
        core.Navigate(url);
        var ok = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(12));
        if (!ok) throw new InvalidOperationException("Navigation failed for " + url);
    }

    private static async Task<string> EvalStringAsync(CoreWebView2 core, string expression)
    {
        var raw = await core.ExecuteScriptAsync(expression);
        using var doc = JsonDocument.Parse(raw);
        return doc.RootElement.GetString() ?? "";
    }

    private static async Task<JsonElement> EvalAsyncScriptAsync(CoreWebView2 core, string expression)
    {
        var cdpParams = JsonSerializer.Serialize(new { expression, awaitPromise = true, returnByValue = true });
        var raw = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", cdpParams);
        using var doc = JsonDocument.Parse(raw);
        if (doc.RootElement.TryGetProperty("exceptionDetails", out var err))
            throw new InvalidOperationException("Async script error: " + err.GetRawText());
        return doc.RootElement.GetProperty("result").GetProperty("value").Clone();
    }

    private static string CreateTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task DeleteTempDirSafeAsync(string dir)
    {
        for (var i = 0; i < 6; i++)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                return;
            }
            catch
            {
                await Task.Delay(200);
            }
        }
    }

    private static Task RunOnStaAsync(Func<Task> action)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            using var syncCtx = new WinForms.WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(syncCtx);
            using var appContext = new WinForms.ApplicationContext();
            syncCtx.Post(async _ =>
            {
                try { await action(); tcs.TrySetResult(); }
                catch (Exception ex) { tcs.TrySetException(ex); }
                finally { appContext.ExitThread(); }
            }, null);
            WinForms.Application.Run(appContext);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return tcs.Task;
    }

    private sealed class DomainCapturingSocks5hServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource cts = new();
        private readonly int destinationPort;
        public IPEndPoint Endpoint { get; }
        public ConcurrentBag<string> ObservedAtyp03Domains { get; } = [];
        public volatile bool SawRawIpForTestHost;

        public DomainCapturingSocks5hServer(int destinationPort)
        {
            this.destinationPort = destinationPort;
            listener.Start();
            Endpoint = (IPEndPoint)listener.LocalEndpoint;
            _ = AcceptLoopAsync();
        }

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var client = await listener.AcceptTcpClientAsync(cts.Token);
                    _ = HandleClientAsync(client);
                }
            }
            catch { }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var s = client.GetStream();
                    var hdr = new byte[2];
                    await s.ReadExactlyAsync(hdr, cts.Token);
                    var methods = new byte[hdr[1]];
                    await s.ReadExactlyAsync(methods, cts.Token);
                    await s.WriteAsync(new byte[] { 5, 0 }, cts.Token);

                    var req = new byte[4];
                    await s.ReadExactlyAsync(req, cts.Token);
                    string domain;
                    if (req[3] == 0x03)
                    {
                        var lenBuf = new byte[1];
                        await s.ReadExactlyAsync(lenBuf, cts.Token);
                        var domainBytes = new byte[lenBuf[0]];
                        await s.ReadExactlyAsync(domainBytes, cts.Token);
                        var portBytes = new byte[2];
                        await s.ReadExactlyAsync(portBytes, cts.Token);
                        domain = Encoding.ASCII.GetString(domainBytes);
                        ObservedAtyp03Domains.Add(domain);
                    }
                    else
                    {
                        SawRawIpForTestHost = true;
                        await s.WriteAsync(new byte[] { 5, 8, 0, 1, 0, 0, 0, 0, 0, 0 }, cts.Token);
                        return;
                    }

                    if (!domain.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase))
                    {
                        await s.WriteAsync(new byte[] { 5, 4, 0, 1, 0, 0, 0, 0, 0, 0 }, cts.Token);
                        return;
                    }

                    using var upstream = new TcpClient();
                    await upstream.ConnectAsync(IPAddress.Loopback, destinationPort, cts.Token);
                    await s.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 0 }, cts.Token);
                    var upStream = upstream.GetStream();
                    _ = Task.Run(async () => { try { await s.CopyToAsync(upStream, cts.Token); } catch { } });
                    await upStream.CopyToAsync(s, cts.Token);
                }
                catch { }
            }
        }

        public void Dispose()
        {
            cts.Cancel();
            listener.Stop();
            cts.Dispose();
        }
    }

    private sealed class MultiHostSocks5hServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource cts = new();
        private readonly IReadOnlyDictionary<string, int> routes;
        public IPEndPoint Endpoint { get; }

        public MultiHostSocks5hServer(IReadOnlyDictionary<string, int> routes)
        {
            this.routes = routes;
            listener.Start();
            Endpoint = (IPEndPoint)listener.LocalEndpoint;
            _ = AcceptLoopAsync();
        }

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var client = await listener.AcceptTcpClientAsync(cts.Token);
                    _ = HandleClientAsync(client);
                }
            }
            catch { }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var s = client.GetStream();
                    var hdr = new byte[2];
                    await s.ReadExactlyAsync(hdr, cts.Token);
                    var methods = new byte[hdr[1]];
                    await s.ReadExactlyAsync(methods, cts.Token);
                    await s.WriteAsync(new byte[] { 5, 0 }, cts.Token);

                    var req = new byte[4];
                    await s.ReadExactlyAsync(req, cts.Token);
                    int targetPort;
                    if (req[3] == 0x03)
                    {
                        var lenBuf = new byte[1];
                        await s.ReadExactlyAsync(lenBuf, cts.Token);
                        var domainBytes = new byte[lenBuf[0]];
                        await s.ReadExactlyAsync(domainBytes, cts.Token);
                        var portBytes = new byte[2];
                        await s.ReadExactlyAsync(portBytes, cts.Token);
                        var host = Encoding.ASCII.GetString(domainBytes);
                        if (!routes.TryGetValue(host, out targetPort))
                        {
                            await s.WriteAsync(new byte[] { 5, 4, 0, 1, 0, 0, 0, 0, 0, 0 }, cts.Token);
                            return;
                        }
                    }
                    else
                    {
                        await s.WriteAsync(new byte[] { 5, 8, 0, 1, 0, 0, 0, 0, 0, 0 }, cts.Token);
                        return;
                    }

                    using var upstream = new TcpClient();
                    await upstream.ConnectAsync(IPAddress.Loopback, targetPort, cts.Token);
                    await s.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 0 }, cts.Token);
                    var upStream = upstream.GetStream();
                    _ = Task.Run(async () => { try { await s.CopyToAsync(upStream, cts.Token); } catch { } });
                    await upStream.CopyToAsync(s, cts.Token);
                }
                catch { }
            }
        }

        public void Dispose()
        {
            cts.Cancel();
            listener.Stop();
            cts.Dispose();
        }
    }

    private sealed class HostnameCapturingHttpProxyServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource cts = new();
        private readonly int destinationPort;
        public IPEndPoint Endpoint { get; }
        public ConcurrentBag<string> ObservedTargetHosts { get; } = [];

        public HostnameCapturingHttpProxyServer(int destinationPort)
        {
            this.destinationPort = destinationPort;
            listener.Start();
            Endpoint = (IPEndPoint)listener.LocalEndpoint;
            _ = AcceptLoopAsync();
        }

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var client = await listener.AcceptTcpClientAsync(cts.Token);
                    _ = HandleClientAsync(client);
                }
            }
            catch { }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var s = client.GetStream();
                    var headerBytes = await ReadHttpHeaderBytesAsync(s, cts.Token);
                    if (headerBytes.Length == 0) return;
                    var headerText = Encoding.ASCII.GetString(headerBytes);
                    var firstLine = headerText.Split("\r\n")[0];
                    var parts = firstLine.Split(' ');
                    if (parts.Length >= 2)
                    {
                        if (parts[0].Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
                        {
                            var host = parts[1].Split(':')[0];
                            ObservedTargetHosts.Add(host);
                            if (!host.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase))
                            {
                                await s.WriteAsync("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), cts.Token);
                                return;
                            }
                            using var upstream = new TcpClient();
                            await upstream.ConnectAsync(IPAddress.Loopback, destinationPort, cts.Token);
                            await s.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), cts.Token);
                            var up = upstream.GetStream();
                            _ = Task.Run(async () => { try { await s.CopyToAsync(up, cts.Token); } catch { } });
                            await up.CopyToAsync(s, cts.Token);
                            return;
                        }
                        if (Uri.TryCreate(parts[1], UriKind.Absolute, out var targetUri))
                        {
                            ObservedTargetHosts.Add(targetUri.Host);
                            if (!targetUri.Host.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase))
                            {
                                await s.WriteAsync("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), cts.Token);
                                return;
                            }
                            using var upstream = new TcpClient();
                            await upstream.ConnectAsync(IPAddress.Loopback, destinationPort, cts.Token);
                            var up = upstream.GetStream();
                            var rewritten = $"{parts[0]} {targetUri.PathAndQuery} {parts[2]}\r\n" +
                                string.Join("\r\n", headerText.Split("\r\n").Skip(1));
                            await up.WriteAsync(Encoding.ASCII.GetBytes(rewritten), cts.Token);
                            await up.CopyToAsync(s, cts.Token);
                        }
                    }
                }
                catch { }
            }
        }

        public void Dispose()
        {
            cts.Cancel();
            listener.Stop();
            cts.Dispose();
        }
    }

    private sealed class ProbeHttpServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource cts = new();
        public int Port { get; }
        public int CrossOriginPort { get; set; }

        public ProbeHttpServer()
        {
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ = AcceptLoopAsync();
        }

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var client = await listener.AcceptTcpClientAsync(cts.Token);
                    _ = HandleAsync(client);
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
                    var stream = client.GetStream();
                    var headerBytes = await ReadHttpHeaderBytesAsync(stream, cts.Token);
                    if (headerBytes.Length == 0) return;
                    var req = Encoding.ASCII.GetString(headerBytes);
                    var lines = req.Split("\r\n");
                    var path = lines[0].Split(' ')[1];
                    var acceptLang = lines.Skip(1)
                        .FirstOrDefault(l => l.StartsWith("Accept-Language:", StringComparison.OrdinalIgnoreCase))
                        ?["Accept-Language:".Length..].Trim() ?? "";

                    var contentType = "text/html; charset=utf-8";
                    string body;
                    if (path.StartsWith("/echo-page", StringComparison.Ordinal))
                    {
                        body = "<!doctype html><body>{\"ok\":true}</body>";
                    }
                    else if (path.StartsWith("/echo", StringComparison.Ordinal))
                    {
                        contentType = "application/json; charset=utf-8";
                        body = JsonSerializer.Serialize(new { ok = true, acceptLanguage = acceptLang });
                    }
                    else if (path.StartsWith("/worker.js", StringComparison.Ordinal))
                    {
                        contentType = "application/javascript; charset=utf-8";
                        body = ProbeWorkerJs("dedicated");
                    }
                    else if (path.StartsWith("/blank-worker.js", StringComparison.Ordinal))
                    {
                        contentType = "application/javascript; charset=utf-8";
                        body = ProbeWorkerJs("blank_worker");
                    }
                    else if (path.StartsWith("/shared.js", StringComparison.Ordinal))
                    {
                        contentType = "application/javascript; charset=utf-8";
                        body = ProbeWorkerJs("shared");
                    }
                    else if (path.StartsWith("/sw.js", StringComparison.Ordinal))
                    {
                        contentType = "application/javascript; charset=utf-8";
                        body = ProbeSwJs();
                    }
                    else if (path.StartsWith("/iframe.html", StringComparison.Ordinal))
                    {
                        var kind = path.Contains("cross_site_oopif", StringComparison.Ordinal)
                            ? "cross_site_oopif"
                            : (path.Contains("oopif", StringComparison.Ordinal) ? "oopif" : "iframe");
                        body = $$"""
                            <!doctype html><script>
                            (async () => {
                                const r = await fetch('/echo').then(x => x.json());
                                parent.postMessage({
                                    kind: '{{kind}}',
                                    tz: Intl.DateTimeFormat().resolvedOptions().timeZone,
                                    loc: Intl.DateTimeFormat().resolvedOptions().locale,
                                    lang: navigator.language,
                                    langs: navigator.languages,
                                    jan: new Date('2026-01-15T12:00:00Z').getTimezoneOffset(),
                                    jul: new Date('2026-07-15T12:00:00Z').getTimezoneOffset(),
                                    httpAcceptLang: r.acceptLanguage
                                }, '*');
                            })();
                            </script>
                            """;
                    }
                    else if (path.StartsWith("/cross-site.html", StringComparison.Ordinal))
                    {
                        body = $$"""
                            <!doctype html><body>
                            <iframe src="http://site-b.qa.invalid:{{CrossOriginPort}}/iframe.html?kind=cross_site_oopif"></iframe>
                            <script>
                            window.addEventListener('message', e => {
                                if (e.data && e.data.kind) chrome.webview.postMessage(e.data);
                            });
                            </script></body>
                            """;
                    }
                    else if (path.StartsWith("/blank-check.html", StringComparison.Ordinal))
                    {
                        body = """
                            <!doctype html><body><script>
                            (async () => {
                                const r = await fetch('/echo').then(x => x.json());
                                chrome.webview.postMessage({
                                    kind: 'blank_main',
                                    tz: Intl.DateTimeFormat().resolvedOptions().timeZone,
                                    loc: Intl.DateTimeFormat().resolvedOptions().locale,
                                    lang: navigator.language,
                                    langs: navigator.languages,
                                    httpAcceptLang: r.acceptLanguage
                                });
                                const w = new Worker('/blank-worker.js');
                                w.onmessage = e => chrome.webview.postMessage(e.data);
                                w.postMessage('probe');
                            })();
                            </script></body>
                            """;
                    }
                    else
                    {
                        body = $$"""
                            <!doctype html><body>
                            <iframe src="/iframe.html"></iframe>
                            <iframe src="http://127.0.0.1:{{CrossOriginPort}}/iframe.html?oopif=1"></iframe>
                            <script>
                            window.addEventListener('message', e => {
                                if (e.data && e.data.kind) chrome.webview.postMessage(e.data);
                            });
                            (async () => {
                                const r = await fetch('/echo').then(x => x.json());
                                chrome.webview.postMessage({
                                    kind: 'main',
                                    tz: Intl.DateTimeFormat().resolvedOptions().timeZone,
                                    loc: Intl.DateTimeFormat().resolvedOptions().locale,
                                    lang: navigator.language,
                                    langs: navigator.languages,
                                    jan: new Date('2026-01-15T12:00:00Z').getTimezoneOffset(),
                                    jul: new Date('2026-07-15T12:00:00Z').getTimezoneOffset(),
                                    httpAcceptLang: r.acceptLanguage
                                });

                                const w = new Worker('/worker.js');
                                w.onmessage = e => chrome.webview.postMessage(e.data);
                                w.postMessage('probe');

                                const sh = new SharedWorker('/shared.js');
                                sh.port.onmessage = e => chrome.webview.postMessage(e.data);
                                sh.port.start();
                                sh.port.postMessage('probe');

                                const reg = await navigator.serviceWorker.register('/sw.js');
                                await navigator.serviceWorker.ready;
                                const swTarget = reg.active || reg.installing || reg.waiting;
                                const mc = new MessageChannel();
                                mc.port1.onmessage = e => chrome.webview.postMessage(e.data);
                                swTarget.postMessage('probe', [mc.port2]);
                            })();
                            </script></body>
                            """;
                    }

                    var bodyBytes = Encoding.UTF8.GetBytes(body);
                    var header = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\nAccess-Control-Allow-Origin: *\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(header, cts.Token);
                    await stream.WriteAsync(bodyBytes, cts.Token);
                }
                catch { }
            }
        }

        private static string ProbeWorkerJs(string kind) => $$"""
            async function collect() {
                const r = await fetch('/echo').then(x => x.json());
                return {
                    kind: '{{kind}}',
                    tz: Intl.DateTimeFormat().resolvedOptions().timeZone,
                    loc: Intl.DateTimeFormat().resolvedOptions().locale,
                    lang: navigator.language,
                    langs: navigator.languages,
                    jan: new Date('2026-01-15T12:00:00Z').getTimezoneOffset(),
                    jul: new Date('2026-07-15T12:00:00Z').getTimezoneOffset(),
                    httpAcceptLang: r.acceptLanguage
                };
            }
            self.onmessage = async () => self.postMessage(await collect());
            self.onconnect = e => {
                const p = e.ports[0];
                p.onmessage = async () => p.postMessage(await collect());
                p.start();
            };
            """;

        private static string ProbeSwJs() => """
            self.addEventListener('install', () => self.skipWaiting());
            self.addEventListener('activate', e => e.waitUntil(self.clients.claim()));
            self.addEventListener('message', async e => {
                const r = await fetch('/echo').then(x => x.json());
                e.ports[0].postMessage({
                    kind: 'service_worker',
                    tz: Intl.DateTimeFormat().resolvedOptions().timeZone,
                    loc: Intl.DateTimeFormat().resolvedOptions().locale,
                    lang: navigator.language,
                    langs: navigator.languages,
                    jan: new Date('2026-01-15T12:00:00Z').getTimezoneOffset(),
                    jul: new Date('2026-07-15T12:00:00Z').getTimezoneOffset(),
                    httpAcceptLang: r.acceptLanguage
                });
            });
            """;

        public void Dispose()
        {
            cts.Cancel();
            listener.Stop();
            cts.Dispose();
        }
    }

    private sealed class IsolationHttpServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource cts = new();
        public int Port { get; }
        public volatile string CurrentCacheOwner = "alpha";
        public volatile string LastBetaCookieHeader = "";

        public IsolationHttpServer()
        {
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ = AcceptLoopAsync();
        }

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    var client = await listener.AcceptTcpClientAsync(cts.Token);
                    _ = HandleAsync(client);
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
                    var stream = client.GetStream();
                    var headerBytes = await ReadHttpHeaderBytesAsync(stream, cts.Token);
                    if (headerBytes.Length == 0) return;
                    var req = Encoding.ASCII.GetString(headerBytes);
                    var lines = req.Split("\r\n");
                    var path = lines[0].Split(' ')[1];
                    var cookieHeader = lines.Skip(1)
                        .FirstOrDefault(l => l.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase))
                        ?["Cookie:".Length..].Trim() ?? "";

                    var extraHeaders = "";
                    var contentType = "text/html; charset=utf-8";
                    string body;

                    if (path.StartsWith("/cached-token", StringComparison.Ordinal))
                    {
                        contentType = "application/json; charset=utf-8";
                        extraHeaders = "Cache-Control: public, max-age=3600\r\n";
                        body = JsonSerializer.Serialize(new { owner = CurrentCacheOwner });
                    }
                    else if (path.StartsWith("/sw-iso.js", StringComparison.Ordinal))
                    {
                        contentType = "application/javascript; charset=utf-8";
                        body = "self.addEventListener('install', () => self.skipWaiting()); self.addEventListener('activate', e => e.waitUntil(self.clients.claim()));";
                    }
                    else if (path.StartsWith("/write-alpha", StringComparison.Ordinal))
                    {
                        extraHeaders = "Set-Cookie: aegis_http_session=alpha_http; Path=/; SameSite=Lax\r\n";
                        body = """
                            <!doctype html><body><script>
                            (async () => {
                                document.cookie = 'js_cookie=alpha_js; path=/; max-age=3600';
                                localStorage.setItem('profile_owner', 'alpha');
                                await new Promise((resolve, reject) => {
                                    const openReq = indexedDB.open('AegisIsoDb', 1);
                                    openReq.onupgradeneeded = () => openReq.result.createObjectStore('kv');
                                    openReq.onsuccess = () => {
                                        const db = openReq.result;
                                        const tx = db.transaction('kv', 'readwrite');
                                        tx.objectStore('kv').put('alpha', 'owner');
                                        tx.oncomplete = () => { db.close(); resolve(); };
                                        tx.onerror = () => reject(tx.error);
                                    };
                                    openReq.onerror = () => reject(openReq.error);
                                });
                                const cache = await caches.open('aegis-iso-cache');
                                await cache.put('/synthetic', new Response('alpha'));
                                const cachedResp = await (await cache.match('/synthetic')).text();
                                const httpCached = (await fetch('/cached-token').then(r => r.json())).owner;
                                await navigator.serviceWorker.register('/sw-iso.js');
                                await navigator.serviceWorker.ready;
                                const regs = await navigator.serviceWorker.getRegistrations();
                                const idbVal = await new Promise((resolve, reject) => {
                                    const openReq = indexedDB.open('AegisIsoDb', 1);
                                    openReq.onsuccess = () => {
                                        const db = openReq.result;
                                        const g = db.transaction('kv', 'readonly').objectStore('kv').get('owner');
                                        g.onsuccess = () => { db.close(); resolve(g.result); };
                                        g.onerror = () => reject(g.error);
                                    };
                                });
                                chrome.webview.postMessage({
                                    cookie: document.cookie,
                                    ls: localStorage.getItem('profile_owner'),
                                    idb: idbVal,
                                    cacheApi: cachedResp,
                                    httpCache: httpCached,
                                    swCount: regs.length
                                });
                            })();
                            </script></body>
                            """;
                    }
                    else
                    {
                        LastBetaCookieHeader = cookieHeader;
                        body = """
                            <!doctype html><body><script>
                            (async () => {
                                const dbs = await indexedDB.databases();
                                const cacheKeys = await caches.keys();
                                const regs = await navigator.serviceWorker.getRegistrations();
                                const httpCached = (await fetch('/cached-token').then(r => r.json())).owner;
                                chrome.webview.postMessage({
                                    cookie: document.cookie,
                                    ls: localStorage.getItem('profile_owner'),
                                    idbCount: dbs.filter(d => d && d.name === 'AegisIsoDb').length,
                                    cacheKeys: cacheKeys.length,
                                    swCount: regs.length,
                                    httpCache: httpCached
                                });
                            })();
                            </script></body>
                            """;
                    }

                    var bodyBytes = Encoding.UTF8.GetBytes(body);
                    var header = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\n{extraHeaders}Content-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(header, cts.Token);
                    await stream.WriteAsync(bodyBytes, cts.Token);
                }
                catch { }
            }
        }

        public void Dispose()
        {
            cts.Cancel();
            listener.Stop();
            cts.Dispose();
        }
    }

    private static async Task<byte[]> ReadHttpHeaderBytesAsync(Stream stream, CancellationToken token)
    {
        var buf = new List<byte>();
        var one = new byte[1];
        while (buf.Count < 16384 && await stream.ReadAsync(one, token) == 1)
        {
            buf.Add(one[0]);
            var n = buf.Count;
            if (n >= 4 && buf[n - 4] == 13 && buf[n - 3] == 10 && buf[n - 2] == 13 && buf[n - 1] == 10)
                break;
        }
        return buf.ToArray();
    }
}
