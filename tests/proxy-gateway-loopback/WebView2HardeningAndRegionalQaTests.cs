using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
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
            await RunPrivateNetworkContainmentTestsAsync(check);
            await RunFingerprintAlignmentModesAndClampingTestsAsync(check);
            await RunProxyAutoGeoSyncAndUpstreamErrorTestsAsync(check);
            await RunRegionalQaBelgradeConsistencyTestsAsync(check);
            await RunBlankRegionalQaHostDefaultsTestAsync(check);
            await RunPerProfileStorageAndCredentialIsolationTestsAsync(check);
            await RunInWindowTabbedPopupAndShortcutTestsAsync(check);
            await RunChromeFeaturesAndFocusedWebViewShortcutsTestsAsync(check);
            await RunEmbeddedMarkerHidingAndStartupProxyGeoGuardTestsAsync(check);
            await RunSurveyRouterStabilityAndRecoveryTestsAsync(check);
            await RunSessionHygieneIpDriftAndProfileCloneTestsAsync(check);
        });
    }

    public static Task RunSurveyRouterOnlyAsync(Action<bool, string> check) =>
        RunOnStaAsync(() => RunSurveyRouterStabilityAndRecoveryTestsAsync(check));

    public static Task RunSessionHygieneOnlyAsync(Action<bool, string> check) =>
        RunOnStaAsync(() => RunSessionHygieneIpDriftAndProfileCloneTestsAsync(check));

    private static int CountFlagOccurrences(string arguments, string flagPrefix) =>
        arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Count(t => t.StartsWith(flagPrefix, StringComparison.OrdinalIgnoreCase));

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
              browserArgs.Contains("--force-webrtc-ip-handling-policy=disable_non_proxied_udp", StringComparison.Ordinal) &&
              browserArgs.Contains("--enforce-webrtc-ip-permission-check", StringComparison.Ordinal),
            "proxied WebView2 browser arguments enforce QUIC/DNS-prefetch disable, host-resolver block, WebRTC proxy-only UDP, and WebRTC IP permission check");
        check(CountFlagOccurrences(browserArgs, "--disable-features=") == 1 &&
              browserArgs.Contains("--disable-features=AsyncDns,DnsOverHttps,UseDnsHttpsSvcb", StringComparison.Ordinal),
            "proxied WebView2 browser arguments emit a single consolidated --disable-features containing AsyncDns, DnsOverHttps, and UseDnsHttpsSvcb");

        var sampleFp = DeviceFingerprintGenerator.CreateUnique([], enabled: true, mode: FingerprintIsolationMode.FullDeterministic);
        var fullMergedArgs = DeviceFingerprintProtocol.AppendBrowserArguments(browserArgs, sampleFp, WebView2RegionalQa.TryGetAvailableBrowserVersion()) ?? "";
        check(CountFlagOccurrences(fullMergedArgs, "--disable-features=") == 1 &&
              fullMergedArgs.Contains("AsyncDns", StringComparison.Ordinal) &&
              fullMergedArgs.Contains("DnsOverHttps", StringComparison.Ordinal) &&
              fullMergedArgs.Contains("UseDnsHttpsSvcb", StringComparison.Ordinal) &&
              fullMergedArgs.Contains("WebGPU", StringComparison.Ordinal),
            "combining proxied DNS containment with FullDeterministic fingerprint isolation preserves a single consolidated --disable-features flag including WebGPU");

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

    private static async Task RunPrivateNetworkContainmentTestsAsync(Action<bool, string> check)
    {
        using var publicOriginServer = new ProbeHttpServer();
        using var localTargetServer = new ProbeHttpServer();
        using var socksServer = new MultiHostSocks5hServer(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["public-survey.qa.invalid"] = publicOriginServer.Port
        });
        await using var gateway = LoopbackProxyGateway.StartStandardProfile();
        gateway.SwitchToUpstream(ProxyProtocol.Socks5, socksServer.Endpoint);

        var compat = new PrivacyConfiguration { Mode = PrivacyMode.WebCompatibility }.Effective();
        var browserArgs = WebView2ParityPolicy.BuildBrowserArguments(compat, gateway.Endpoint.Port) ?? "";
        var userData = CreateTempDir("aegis-wv2-pna-containment-");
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
            WebView2RegionalQa.AttachPrivateNetworkContainment(core);

            // 1. Navigate to a public origin routed through SOCKS5h and attempt fetch + XHR against 127.0.0.1:<port> and localhost:<port>.
            await NavigateAndWaitAsync(core, $"http://public-survey.qa.invalid:{publicOriginServer.Port}/echo-page");
            var hitsBeforePublicProbe = localTargetServer.RequestCount;
            var publicProbe = await EvalAsyncScriptAsync(core, $$"""
                (async () => {
                    let fetchBlocked = false;
                    try {
                        const r = await fetch('http://127.0.0.1:{{localTargetServer.Port}}/echo');
                        fetchBlocked = !r.ok;
                    } catch {
                        fetchBlocked = true;
                    }

                    const xhrBlocked = await new Promise(resolve => {
                        try {
                            const xhr = new XMLHttpRequest();
                            xhr.open('GET', 'http://127.0.0.1:{{localTargetServer.Port}}/echo', true);
                            xhr.onload = () => resolve(xhr.status < 200 || xhr.status >= 300);
                            xhr.onerror = () => resolve(true);
                            xhr.ontimeout = () => resolve(true);
                            xhr.timeout = 3000;
                            xhr.send();
                        } catch {
                            resolve(true);
                        }
                    });

                    let localhostBlocked = false;
                    try {
                        const r2 = await fetch('http://localhost:{{localTargetServer.Port}}/echo');
                        localhostBlocked = !r2.ok;
                    } catch {
                        localhostBlocked = true;
                    }

                    return { fetchBlocked, xhrBlocked, localhostBlocked };
                })()
                """);

            check(publicProbe.GetProperty("fetchBlocked").GetBoolean() &&
                  publicProbe.GetProperty("xhrBlocked").GetBoolean() &&
                  publicProbe.GetProperty("localhostBlocked").GetBoolean() &&
                  localTargetServer.RequestCount == hitsBeforePublicProbe,
                "public-origin fetch and XHR attempts to http://127.0.0.1:<port> and localhost are cleanly blocked without reaching local listeners");

            // 2. Switch to a loopback test origin and verify cross-port fetch + XHR to http://127.0.0.1:<port> still work cleanly.
            gateway.SwitchToDirect();
            await NavigateAndWaitAsync(core, $"http://127.0.0.1:{publicOriginServer.Port}/echo-page");
            var loopbackProbe = await EvalAsyncScriptAsync(core, $$"""
                (async () => {
                    const fetchJson = await fetch('http://127.0.0.1:{{localTargetServer.Port}}/echo').then(r => r.json());
                    const xhrOk = await new Promise(resolve => {
                        const xhr = new XMLHttpRequest();
                        xhr.open('GET', 'http://127.0.0.1:{{localTargetServer.Port}}/echo', true);
                        xhr.onload = () => resolve(xhr.status === 200 && xhr.responseText.includes('"ok":true'));
                        xhr.onerror = () => resolve(false);
                        xhr.send();
                    });
                    return { fetchOk: fetchJson && fetchJson.ok === true, xhrOk };
                })()
                """);

            check(loopbackProbe.GetProperty("fetchOk").GetBoolean() &&
                  loopbackProbe.GetProperty("xhrOk").GetBoolean() &&
                  localTargetServer.RequestCount >= hitsBeforePublicProbe + 2,
                "loopback test origins remain exempt and can perform cross-port fetch and XHR to http://127.0.0.1:<port>");

            host.Close();
        }
        finally
        {
            await DeleteTempDirSafeAsync(userData);
        }
    }

    private static async Task RunFingerprintAlignmentModesAndClampingTestsAsync(Action<bool, string> check)
    {
        using var probeServer = new ProbeHttpServer();
        var liveAvailableVersion = CoreWebView2Environment.GetAvailableBrowserVersionString();
        var expectedLiveMajor = DeviceFingerprintProfile.ResolveMajorVersion(liveAvailableVersion);

        var belgradeQa = new QaRegionalSettings
        {
            QaTimezoneId = "Europe/Belgrade",
            QaLocale = "sr-RS",
            QaAcceptLanguage = "sr-RS,sr;q=0.9"
        };

        var seed = DeviceFingerprintGenerator.GenerateCryptographicSeed();
        var baseFp = DeviceFingerprintGenerator.CreateFromSeed(seed) with
        {
            ScreenWidth = 1366,
            ScreenHeight = 768,
            AvailWidth = 1366,
            AvailHeight = 720,
            DeviceScaleFactor = 1.0,
            HardwareConcurrency = 8
        };
        var cleanFp = baseFp with { Mode = FingerprintIsolationMode.CdpOnlyClean };
        var fullFp = baseFp with { Mode = FingerprintIsolationMode.FullDeterministic };

        var compat = new PrivacyConfiguration { Mode = PrivacyMode.WebCompatibility }.Effective();

        // Part A: CdpOnlyClean mode — live runtime major version alignment, window geometry clamping, Regional QA + CDP metrics, ZERO JS hooks on Canvas/WebGL/AudioContext.
        var userDataClean = CreateTempDir("aegis-wv2-cdp-clean-");
        string cleanCanvasDataUrl;
        try
        {
            var cleanArgs = DeviceFingerprintProtocol.AppendBrowserArguments(
                QaCdpProtocol.AppendBrowserLanguageArguments(WebView2ParityPolicy.BuildBrowserArguments(compat), belgradeQa),
                cleanFp,
                liveAvailableVersion);
            var envClean = await CoreWebView2Environment.CreateAsync(null, userDataClean, new CoreWebView2EnvironmentOptions
            {
                Language = belgradeQa.QaLocale,
                AdditionalBrowserArguments = cleanArgs,
                EnableTrackingPrevention = WebView2ParityPolicy.TrackingPreventionEnabled(compat)
            });

            var runtimeMajor = DeviceFingerprintProfile.ResolveMajorVersion(envClean.BrowserVersionString);
            check(runtimeMajor == expectedLiveMajor && runtimeMajor >= 100,
                $"live WebView2 runtime version ({envClean.BrowserVersionString}) resolves major version {runtimeMajor}");

            using var oversizedForm = new WinForms.Form
            {
                ShowInTaskbar = false,
                StartPosition = WinForms.FormStartPosition.Manual,
                Location = new System.Drawing.Point(-32000, -32000),
                Size = new System.Drawing.Size(1850, 1020),
                MinimumSize = new System.Drawing.Size(570, 340)
            };
            WebView2WindowGeometry.ApplyScreenClamping(oversizedForm, cleanFp);
            var wvClean = new WV2.WebView2 { Dock = WinForms.DockStyle.Fill };
            oversizedForm.Controls.Add(wvClean);
            oversizedForm.Show();

            await wvClean.EnsureCoreWebView2Async(envClean);
            var coreClean = wvClean.CoreWebView2;

            var qaFailed = false;
            using var qaClean = await WebView2RegionalQa.ConfigureAsync(
                coreClean,
                belgradeQa,
                () => qaFailed = true,
                deviceFingerprint: cleanFp);

            await NavigateAndWaitAsync(coreClean, $"http://127.0.0.1:{probeServer.Port}/echo-page");
            var cleanObs = await EvalAsyncScriptAsync(coreClean, """
                (async () => {
                    const net = await fetch('/headers-echo').then(r => r.json());
                    const he = navigator.userAgentData
                        ? await navigator.userAgentData.getHighEntropyValues(['fullVersionList', 'uaFullVersion', 'platformVersion'])
                        : null;

                    // Verify Canvas 2D pixels are completely untouched (exact [100, 150, 200, 255] across all 32x32 pixels).
                    const c = document.createElement('canvas');
                    c.width = 32; c.height = 32;
                    const ctx = c.getContext('2d');
                    ctx.fillStyle = 'rgb(100, 150, 200)';
                    ctx.fillRect(0, 0, 32, 32);
                    const img = ctx.getImageData(0, 0, 32, 32).data;
                    let canvasExactUntouched = true;
                    for (let i = 0; i < img.length; i += 4) {
                        if (img[i] !== 100 || img[i + 1] !== 150 || img[i + 2] !== 200 || img[i + 3] !== 255) {
                            canvasExactUntouched = false;
                            break;
                        }
                    }

                    // Verify AudioBuffer channel samples are completely untouched (exact 0.25 with zero deterministic delta).
                    const OfflineCtx = window.OfflineAudioContext;
                    const offline = new OfflineCtx(1, 256, 44100);
                    const buf = offline.createBuffer(1, 256, 44100);
                    const ch = buf.getChannelData(0);
                    for (let i = 0; i < ch.length; i++) ch[i] = 0.25;
                    const readBack = buf.getChannelData(0);
                    let audioExactUntouched = true;
                    for (let i = 0; i < readBack.length; i++) {
                        if (readBack[i] !== 0.25) { audioExactUntouched = false; break; }
                    }

                    // Verify Function.prototype.toString and WebGL/Canvas/Audio prototype descriptors are genuine native V8 functions (no custom JS wrapper).
                    const fnToStr = Function.prototype.toString;
                    let fnToStringThrowsNative = false;
                    try { fnToStr.call({}); } catch (err) { fnToStringThrowsNative = err instanceof TypeError; }

                    const glCanvas = document.createElement('canvas');
                    const gl = glCanvas.getContext('webgl');
                    let webglReadExactUntouched = true;
                    if (gl) {
                        gl.clearColor(0.0, 1.0, 0.0, 1.0);
                        gl.clear(gl.COLOR_BUFFER_BIT);
                        const px = new Uint8Array(16 * 16 * 4);
                        gl.readPixels(0, 0, 16, 16, gl.RGBA, gl.UNSIGNED_BYTE, px);
                        for (let i = 0; i < px.length; i += 4) {
                            if (px[i] !== 0 || px[i + 1] !== 255 || px[i + 2] !== 0 || px[i + 3] !== 255) {
                                webglReadExactUntouched = false;
                                break;
                            }
                        }
                    }

                    return {
                        ua: navigator.userAgent,
                        httpUa: net.ua,
                        httpSecChUa: net.secChUa,
                        brands: navigator.userAgentData ? navigator.userAgentData.brands : [],
                        fullVersionList: he ? he.fullVersionList : [],
                        sw: screen.width,
                        sh: screen.height,
                        aw: screen.availWidth,
                        ah: screen.availHeight,
                        ow: window.outerWidth,
                        oh: window.outerHeight,
                        hc: navigator.hardwareConcurrency,
                        tz: Intl.DateTimeFormat().resolvedOptions().timeZone,
                        lang: navigator.language,
                        canvasExactUntouched,
                        audioExactUntouched,
                        webglReadExactUntouched,
                        fnToStringThrowsNative,
                        dataUrl: c.toDataURL()
                    };
                })()
                """);

            cleanCanvasDataUrl = cleanObs.GetProperty("dataUrl").GetString() ?? "";
            var expectedChromeToken = $"Chrome/{runtimeMajor}.0.0.0";
            var runtimeMajorText = runtimeMajor.ToString(System.Globalization.CultureInfo.InvariantCulture);

            var nonGreaseBrandsMatch = cleanObs.GetProperty("brands").EnumerateArray()
                .Where(b => (b.GetProperty("brand").GetString() ?? "") is "Chromium" or "Microsoft Edge" or "Google Chrome")
                .All(b => b.GetProperty("version").GetString() == runtimeMajorText);
            var fullBrandsMatch = cleanObs.GetProperty("fullVersionList").EnumerateArray()
                .Where(b => (b.GetProperty("brand").GetString() ?? "") is "Chromium" or "Microsoft Edge" or "Google Chrome")
                .All(b => (b.GetProperty("version").GetString() ?? "").StartsWith(runtimeMajorText + ".", StringComparison.Ordinal));

            check(!qaFailed &&
                  cleanObs.GetProperty("ua").GetString()!.Contains(expectedChromeToken, StringComparison.Ordinal) &&
                  cleanObs.GetProperty("httpUa").GetString()!.Contains(expectedChromeToken, StringComparison.Ordinal) &&
                  cleanObs.GetProperty("httpSecChUa").GetString()!.Contains($"v=\"{runtimeMajorText}\"", StringComparison.Ordinal) &&
                  nonGreaseBrandsMatch && fullBrandsMatch,
                $"advertised HTTP/JS User-Agent and Sec-CH-UA / navigator.userAgentData major versions match live WebView2 runtime ({runtimeMajor})");

            check(cleanObs.GetProperty("sw").GetInt32() == 1366 &&
                  cleanObs.GetProperty("sh").GetInt32() == 768 &&
                  cleanObs.GetProperty("hc").GetInt32() == 8 &&
                  cleanObs.GetProperty("tz").GetString() == "Europe/Belgrade" &&
                  string.Equals(cleanObs.GetProperty("lang").GetString(), "sr-RS", StringComparison.OrdinalIgnoreCase) &&
                  cleanObs.GetProperty("canvasExactUntouched").GetBoolean() &&
                  cleanObs.GetProperty("webglReadExactUntouched").GetBoolean() &&
                  cleanObs.GetProperty("audioExactUntouched").GetBoolean() &&
                  cleanObs.GetProperty("fnToStringThrowsNative").GetBoolean(),
                "CdpOnlyClean mode leaves Canvas, WebGL, and AudioContext completely untouched while applying CDP screen, UA, hardwareConcurrency, and Regional QA overrides");

            var cleanOuterW = cleanObs.GetProperty("ow").GetInt32();
            var cleanOuterH = cleanObs.GetProperty("oh").GetInt32();
            var cleanScreenW = cleanObs.GetProperty("sw").GetInt32();
            var cleanAvailH = cleanObs.GetProperty("ah").GetInt32();
            check(cleanOuterW <= cleanScreenW && cleanOuterH <= cleanAvailH,
                $"clamped host window enforces window.outerWidth ({cleanOuterW}) <= screen.width ({cleanScreenW}) and window.outerHeight ({cleanOuterH}) <= screen.availHeight ({cleanAvailH})");

            oversizedForm.Close();
        }
        finally
        {
            await DeleteTempDirSafeAsync(userDataClean);
        }

        // Part B: FullDeterministic mode — deterministic seed-keyed Canvas/WebGL/Audio isolation + WebGPU disabled + speechSynthesis locale filtering + native toString.
        var userDataFull = CreateTempDir("aegis-wv2-full-det-");
        try
        {
            var fullArgs = DeviceFingerprintProtocol.AppendBrowserArguments(
                QaCdpProtocol.AppendBrowserLanguageArguments(WebView2ParityPolicy.BuildBrowserArguments(compat), belgradeQa),
                fullFp,
                liveAvailableVersion);
            var envFull = await CoreWebView2Environment.CreateAsync(null, userDataFull, new CoreWebView2EnvironmentOptions
            {
                Language = belgradeQa.QaLocale,
                AdditionalBrowserArguments = fullArgs,
                EnableTrackingPrevention = WebView2ParityPolicy.TrackingPreventionEnabled(compat)
            });

            using var fullForm = new WinForms.Form
            {
                ShowInTaskbar = false,
                StartPosition = WinForms.FormStartPosition.Manual,
                Location = new System.Drawing.Point(-32000, -32000),
                Size = new System.Drawing.Size(1900, 1050),
                MinimumSize = new System.Drawing.Size(570, 340)
            };
            WebView2WindowGeometry.ApplyScreenClamping(fullForm, fullFp);
            var wvFull = new WV2.WebView2 { Dock = WinForms.DockStyle.Fill };
            fullForm.Controls.Add(wvFull);
            fullForm.Show();

            await wvFull.EnsureCoreWebView2Async(envFull);
            var coreFull = wvFull.CoreWebView2;

            var fullQaFailed = false;
            Exception? fullQaDiagError = null;
            using var qaFull = await WebView2RegionalQa.ConfigureAsync(
                coreFull,
                belgradeQa,
                () => fullQaFailed = true,
                diagnostic: (_, ex) => fullQaDiagError = ex,
                deviceFingerprint: fullFp);

            await NavigateAndWaitAsync(coreFull, $"http://127.0.0.1:{probeServer.Port}/echo-page");
            var fullObs = await EvalAsyncScriptAsync(coreFull, """
                (async () => {
                    const c = document.createElement('canvas');
                    c.width = 32; c.height = 32;
                    const ctx = c.getContext('2d');
                    ctx.fillStyle = 'rgb(100, 150, 200)';
                    ctx.fillRect(0, 0, 32, 32);

                    let webGpuDisabled = !('gpu' in navigator);
                    if (!webGpuDisabled && navigator.gpu && typeof navigator.gpu.requestAdapter === 'function') {
                        try {
                            const adapter = await navigator.gpu.requestAdapter();
                            webGpuDisabled = adapter === null;
                        } catch {
                            webGpuDisabled = true;
                        }
                    }

                    const voices = window.speechSynthesis ? window.speechSynthesis.getVoices() : [];
                    const leakedForeignVoices = voices
                        .map(v => String(v.lang || ''))
                        .filter(l => !l.toLowerCase().startsWith('sr'));
                    const getVoicesToString = window.speechSynthesis
                        ? Function.prototype.toString.call(window.speechSynthesis.getVoices)
                        : '';

                    return {
                        ua: navigator.userAgent,
                        webGpuDisabled,
                        leakedForeignCount: leakedForeignVoices.length,
                        getVoicesToString,
                        ow: window.outerWidth,
                        oh: window.outerHeight,
                        sw: screen.width,
                        ah: screen.availHeight,
                        dataUrl: c.toDataURL()
                    };
                })()
                """);

            var fullMajor = DeviceFingerprintProfile.ResolveMajorVersion(envFull.BrowserVersionString);
            check(!fullQaFailed &&
                  fullQaDiagError is null &&
                  fullObs.GetProperty("ua").GetString()!.Contains($"Chrome/{fullMajor}.0.0.0", StringComparison.Ordinal) &&
                  fullObs.GetProperty("webGpuDisabled").GetBoolean() &&
                  fullObs.GetProperty("leakedForeignCount").GetInt32() == 0 &&
                  fullObs.GetProperty("getVoicesToString").GetString() == "function getVoices() { [native code] }" &&
                  fullObs.GetProperty("dataUrl").GetString() != cleanCanvasDataUrl &&
                  fullObs.GetProperty("ow").GetInt32() <= fullObs.GetProperty("sw").GetInt32() &&
                  fullObs.GetProperty("oh").GetInt32() <= fullObs.GetProperty("ah").GetInt32(),
                "FullDeterministic mode aligns UA to live WebView2 major version, disables WebGPU, filters speechSynthesis.getVoices() to Regional QA locale with native toString, and clamps outer dimensions");

            fullForm.Close();
        }
        finally
        {
            await DeleteTempDirSafeAsync(userDataFull);
        }
    }

    private static async Task RunProxyAutoGeoSyncAndUpstreamErrorTestsAsync(Action<bool, string> check)
    {
        using var geoOrigin = new ProbeHttpServer();
        using var httpProxy = new HostnameCapturingHttpProxyServer(geoOrigin.Port, allowLoopbackTarget: true);
        var tempRoot = CreateTempDir("aegis-wv2-autogeosync-");
        try
        {
            var profiles = new ProfileRepository(tempRoot);
            var profile = profiles.Create("geo-sync-profile");
            var profileDir = BrowserPolicy.ProfilePath(tempRoot, profile.Slug);
            var proxyRepo = new ProxyRepository(tempRoot);
            var vault = new ProxyCredentialVault(tempRoot);
            var editor = new ProxyConfigurationEditor(tempRoot, proxyRepo, vault);
            var tester = new ProxyTransportTester(TimeSpan.FromSeconds(5));

            using var dialog = new ProxySettingsForm(
                editor: editor,
                profile: profile,
                original: null,
                confirm: _ => true,
                transportTester: tester,
                credentialVault: vault,
                geoResolver: tester,
                onRegionalSettingsSynced: synced =>
                {
                    using var lease = new ProfileLease(profileDir);
                    new QaRegionalSettingsStore(profileDir).Save(synced);
                });

            dialog.ShowInTaskbar = false;
            dialog.StartPosition = WinForms.FormStartPosition.Manual;
            dialog.Location = new System.Drawing.Point(-32000, -32000);
            dialog.Show();
            WinForms.Application.DoEvents();

            T Find<T>(string name) where T : WinForms.Control =>
                dialog.Controls.Find(name, true).OfType<T>().Single();

            Find<WinForms.TextBox>("ProxyQuickPaste").Text = $"127.0.0.1:{httpProxy.Endpoint.Port}";
            Find<WinForms.TextBox>("ProxyDiagnosticEndpoint").Text = $"http://127.0.0.1:{geoOrigin.Port}/geo-json";

            var syncBtn = Find<WinForms.Button>("SyncRegionFromProxy");
            var resultLbl = Find<WinForms.Label>("ProxyTestResult");
            check(syncBtn.Enabled && syncBtn.Text == "Sync Region from Proxy",
                "ProxySettingsForm exposes enabled Sync Region from Proxy action when a proxy is entered");

            syncBtn.PerformClick();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while ((!syncBtn.Enabled || !resultLbl.Text.StartsWith("Synced region:", StringComparison.Ordinal)) &&
                   sw.Elapsed < TimeSpan.FromSeconds(10))
            {
                await Task.Delay(25);
            }

            var persistedQa = new QaRegionalSettingsStore(profileDir).Load();
            check(resultLbl.Text.Contains("Europe/Belgrade", StringComparison.Ordinal) &&
                  persistedQa.QaTimezoneId == "Europe/Belgrade" &&
                  !string.IsNullOrWhiteSpace(persistedQa.QaLocale) &&
                  persistedQa.QaLocale.StartsWith("sr", StringComparison.OrdinalIgnoreCase) &&
                  !string.IsNullOrWhiteSpace(persistedQa.QaAcceptLanguage) &&
                  persistedQa.QaAcceptLanguage.StartsWith(persistedQa.QaLocale, StringComparison.OrdinalIgnoreCase) &&
                  persistedQa.QaLatitude is double syncedLat && Math.Abs(syncedLat - 44.7866) < 0.0001 &&
                  persistedQa.QaLongitude is double syncedLon && Math.Abs(syncedLon - 20.4489) < 0.0001 &&
                  persistedQa.QaAccuracyMeters == 5000.0,
                $"Sync Region from Proxy queries geolocation through the configured proxy and populates Regional QA timezone, locale, Accept-Language, coordinates, and ~5000m accuracy ({persistedQa.QaTimezoneId}, {persistedQa.QaLocale}, {persistedQa.QaLatitude}, {persistedQa.QaLongitude}, ±{persistedQa.QaAccuracyMeters}m)");

            dialog.Close();
        }
        finally
        {
            await DeleteTempDirSafeAsync(tempRoot);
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

    private static async Task RunInWindowTabbedPopupAndShortcutTestsAsync(Action<bool, string> check)
    {
        using var origin = new ProbeHttpServer();
        using var localSecret = new ProbeHttpServer();
        using var socksServer = new MultiHostSocks5hServer(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["public-tabs.qa.invalid"] = origin.Port
        });
        await using var gateway = LoopbackProxyGateway.StartStandardProfile();
        gateway.SwitchToUpstream(ProxyProtocol.Socks5, socksServer.Endpoint);

        var belgradeQa = new QaRegionalSettings
        {
            QaTimezoneId = "Europe/Belgrade",
            QaLocale = "sr-RS",
            QaAcceptLanguage = "sr-RS,sr;q=0.9",
            QaLatitude = 44.7866,
            QaLongitude = 20.4489
        };
        belgradeQa.Validate();

        var cleanFp = DeviceFingerprintGenerator.CreateUnique([], enabled: true, mode: FingerprintIsolationMode.CdpOnlyClean);
        var liveVer = WebView2RegionalQa.TryGetAvailableBrowserVersion() ?? "Evergreen";
        var expectedMajor = DeviceFingerprintProfile.ResolveMajorVersion(liveVer);

        var profilesRoot = CreateTempDir("aegis-wv2-inwindow-tabs-");
        try
        {
            var repo = new ProfileRepository(profilesRoot);
            var profile = repo.Create("inwindow-tabs-qa");
            var profilePath = BrowserPolicy.ProfilePath(profilesRoot, profile.Slug);
            using (var lease = new ProfileLease(profilePath))
            {
                var wv2Folder = WebView2StandardProfile.PrepareUserDataFolder(profilesRoot, profile.Slug, lease);
                var proxyStatus = ProfileProxyStatus.ActiveUpstream(
                    ProxyProtocol.Socks5,
                    socksServer.Endpoint.Address.ToString(),
                    socksServer.Endpoint.Port);

                var mainForm = new MainForm(
                    profile: profile.Slug,
                    profilePath: profilePath,
                    webView2UserDataFolder: wv2Folder,
                    lease: lease,
                    webView2RuntimeVersion: liveVer,
                    compatibilityPreset: true,
                    developerGateway: gateway,
                    qaSettings: belgradeQa,
                    profilesRoot: profilesRoot,
                    initialProxyStatus: proxyStatus,
                    deviceFingerprint: cleanFp)
                {
                    ShowInTaskbar = false,
                    StartPosition = WinForms.FormStartPosition.Manual,
                    Location = new System.Drawing.Point(-32000, -32000)
                };

                try
                {
                    mainForm.Show();

                    await WaitForConditionAsync(
                        () => mainForm.StandardTabCountForTests == 1 &&
                              mainForm.GetStandardTabCoreForTests(0) is not null &&
                              mainForm.GetStandardTabTitleForTests(0).Contains("Local diagnostics", StringComparison.OrdinalIgnoreCase),
                        TimeSpan.FromSeconds(15),
                        "initial MainForm diagnostics tab initialization");

                    var parentUrl = $"http://public-tabs.qa.invalid:{origin.Port}/tabs-parent";
                    check(mainForm.SubmitAddress(parentUrl), "MainForm accepts parent tab URL submission");

                    await WaitForConditionAsync(
                        () => mainForm.GetStandardTabTitleForTests(0) == "Parent Survey Portal",
                        TimeSpan.FromSeconds(12),
                        "parent tab navigation to /tabs-parent");

                    var tab0Core = mainForm.GetStandardTabCoreForTests(0)!;

                    // 1. Clicking <a target="_blank"> opens Tab 1 inside the same MainForm without spawning external popup windows.
                    await EvalUserGestureAsync(tab0Core, "document.getElementById('target-blank-link').click(); true;");
                    await WaitForConditionAsync(
                        () => mainForm.StandardTabCountForTests == 2 &&
                              mainForm.SelectedStandardTabIndexForTests == 1 &&
                              mainForm.GetStandardTabCoreForTests(1) is not null &&
                              mainForm.GetStandardTabTitleForTests(1) == "Blank Target Child",
                        TimeSpan.FromSeconds(12),
                        "<a target=\"_blank\"> new tab creation");

                    check(mainForm.StandardTabCountForTests == 2 &&
                          mainForm.SelectedStandardTabIndexForTests == 1 &&
                          mainForm.OwnedForms.Length == 0 &&
                          mainForm.AddressBarTextForTests.EndsWith("/tabs-blank-child", StringComparison.Ordinal),
                        "clicking <a target=\"_blank\"> opens and activates a new tab inside the same MainForm (zero external popup windows) and updates tab title and address bar");

                    // 2. Cycle back to Tab 0 via Ctrl+Shift+Tab and call window.open(...) to verify window.opener + postMessage handoff.
                    check(mainForm.TriggerShortcutForTests(WinForms.Keys.Control | WinForms.Keys.Shift | WinForms.Keys.Tab) &&
                          mainForm.SelectedStandardTabIndexForTests == 0,
                        "Ctrl+Shift+Tab cycles backward to the previous tab in MainForm");

                    await EvalUserGestureAsync(tab0Core, "window.__childWin = window.open('/tabs-opener-child', '_blank'); !!window.__childWin;");
                    await WaitForConditionAsync(
                        () => mainForm.StandardTabCountForTests == 3 &&
                              mainForm.SelectedStandardTabIndexForTests == 2 &&
                              mainForm.GetStandardTabCoreForTests(2) is not null &&
                              mainForm.GetStandardTabTitleForTests(2) == "Opener Child Tab",
                        TimeSpan.FromSeconds(12),
                        "window.open new tab creation");

                    var tab2Core = mainForm.GetStandardTabCoreForTests(2)!;
                    await WaitForConditionAsync(async () =>
                    {
                        var parentRecv = await EvalAsyncScriptAsync(tab0Core, "window.__receivedFromChild || ''");
                        var childRecv = await EvalAsyncScriptAsync(tab2Core, "window.__receivedFromOpener || ''");
                        return parentRecv.GetString() == "handoff-ok" && childRecv.GetString() == "ack-ok";
                    }, TimeSpan.FromSeconds(10), "window.opener bidirectional postMessage handoff");

                    var hasOpener = (await EvalAsyncScriptAsync(tab2Core, "!!window.__hasOpener")).GetBoolean();
                    check(mainForm.StandardTabCountForTests == 3 &&
                          mainForm.SelectedStandardTabIndexForTests == 2 &&
                          mainForm.OwnedForms.Length == 0 &&
                          hasOpener,
                        "window.open(...) opens a new tab in the same MainForm while preserving bidirectional window.opener and postMessage handoffs");

                    // 3. Verify newly opened tab inherits Regional QA, live WebView2 UA/CH version alignment, FingerprintIsolationMode, and private-network blocking.
                    await WaitForConditionAsync(async () =>
                    {
                        var swNow = await EvalAsyncScriptAsync(tab2Core, "screen.width");
                        return swNow.GetInt32() == cleanFp.ScreenWidth;
                    }, TimeSpan.FromSeconds(5), "child tab CDP device metrics emulation");

                    var childProtectionObs = await EvalAsyncScriptAsync(tab2Core, $$"""
                        (async () => {
                            const net = await fetch('/headers-echo').then(r => r.json());

                            let privateBlocked = false;
                            try {
                                const res = await fetch('http://127.0.0.1:{{localSecret.Port}}/echo');
                                privateBlocked = !res.ok;
                            } catch {
                                privateBlocked = true;
                            }

                            let nativeToStringThrows = false;
                            try {
                                Function.prototype.toString.call({});
                            } catch (err) {
                                nativeToStringThrows = err instanceof TypeError && !String(err.stack || '').includes('makeMethod');
                            }

                            return {
                                tz: Intl.DateTimeFormat().resolvedOptions().timeZone,
                                loc: Intl.DateTimeFormat().resolvedOptions().locale,
                                lang: navigator.language,
                                ua: navigator.userAgent,
                                httpUa: net.ua,
                                acceptLang: net.acceptLanguage,
                                sw: screen.width,
                                hc: navigator.hardwareConcurrency,
                                canvasNative: Function.prototype.toString.call(HTMLCanvasElement.prototype.toDataURL) === 'function toDataURL() { [native code] }',
                                nativeToStringThrows,
                                privateBlocked
                            };
                        })()
                        """);

                    // 4. Recursive NewWindowRequested (child tab opens grandchild tab inside same MainForm) + window.close() lifecycle.
                    await EvalUserGestureAsync(tab2Core, "window.open('/tabs-grandchild', '_blank'); true;");
                    await WaitForConditionAsync(
                        () => mainForm.StandardTabCountForTests == 4 &&
                              mainForm.SelectedStandardTabIndexForTests == 3 &&
                              mainForm.GetStandardTabCoreForTests(3) is not null &&
                              mainForm.GetStandardTabTitleForTests(3) == "Grandchild Tab",
                        TimeSpan.FromSeconds(12),
                        "recursive grandchild tab creation");

                    check(mainForm.StandardTabCountForTests == 4 && mainForm.OwnedForms.Length == 0,
                        "recursive NewWindowRequested from a child tab also opens inside the same MainForm window");

                    var tab3Core = mainForm.GetStandardTabCoreForTests(3)!;
                    await EvalUserGestureAsync(tab3Core, "window.close(); true;");
                    await WaitForConditionAsync(
                        () => mainForm.StandardTabCountForTests == 3 && mainForm.SelectedStandardTabIndexForTests == 2,
                        TimeSpan.FromSeconds(10),
                        "grandchild window.close() tab removal");

                    await EvalUserGestureAsync(tab2Core, "window.close(); true;");
                    await WaitForConditionAsync(
                        () => mainForm.StandardTabCountForTests == 2 && mainForm.SelectedStandardTabIndexForTests == 0,
                        TimeSpan.FromSeconds(10),
                        "child window.close() tab removal");

                    check(!mainForm.IsDisposed &&
                          mainForm.StandardTabCountForTests == 2 &&
                          mainForm.SelectedStandardTabIndexForTests == 0,
                        "calling window.close() inside script-opened child tabs closes only those tabs and restores the opener tab active without closing MainForm");

                    // Verify Sec-CH-UA and navigator.userAgentData major-version alignment on a newly opened tab in a [SecureContext] (http://127.0.0.1).
                    gateway.SwitchToDirect();
                    var loopbackNavDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    void OnLoopbackNav(object? s, CoreWebView2NavigationCompletedEventArgs e)
                    {
                        tab0Core.NavigationCompleted -= OnLoopbackNav;
                        loopbackNavDone.TrySetResult(e.IsSuccess);
                    }
                    tab0Core.NavigationCompleted += OnLoopbackNav;
                    check(mainForm.SubmitAddress($"http://127.0.0.1:{origin.Port}/tabs-parent") &&
                          await loopbackNavDone.Task.WaitAsync(TimeSpan.FromSeconds(12)),
                        "switching gateway to Direct allows top-level user navigation to loopback [SecureContext] test origin");
                    await EvalUserGestureAsync(tab0Core, "window.open('/tabs-grandchild', '_blank'); true;");
                    await WaitForConditionAsync(
                        () => mainForm.StandardTabCountForTests == 3 &&
                              mainForm.SelectedStandardTabIndexForTests == 2 &&
                              mainForm.GetStandardTabCoreForTests(2) is not null &&
                              mainForm.GetStandardTabTitleForTests(2) == "Grandchild Tab",
                        TimeSpan.FromSeconds(12),
                        "secure-context child tab creation");

                    var secureChildCore = mainForm.GetStandardTabCoreForTests(2)!;
                    await WaitForConditionAsync(async () =>
                    {
                        var swNow = await EvalAsyncScriptAsync(secureChildCore, "screen.width");
                        return swNow.GetInt32() == cleanFp.ScreenWidth;
                    }, TimeSpan.FromSeconds(5), "secure-context child tab CDP emulation");
                    var secureChObs = await EvalAsyncScriptAsync(secureChildCore, """
                        (async () => {
                            const net = await fetch('/headers-echo').then(r => r.json());
                            const ch = navigator.userAgentData
                                ? await navigator.userAgentData.getHighEntropyValues(['fullVersionList'])
                                : { fullVersionList: [] };
                            return {
                                secChUa: net.secChUa,
                                fullBrands: (ch.fullVersionList || []).map(b => b.brand + ':' + b.version).join('|')
                            };
                        })()
                        """);

                    check(childProtectionObs.GetProperty("tz").GetString() == "Europe/Belgrade" &&
                          string.Equals(childProtectionObs.GetProperty("loc").GetString(), "sr-RS", StringComparison.OrdinalIgnoreCase) &&
                          string.Equals(childProtectionObs.GetProperty("lang").GetString(), "sr-RS", StringComparison.OrdinalIgnoreCase) &&
                          childProtectionObs.GetProperty("acceptLang").GetString()!.StartsWith("sr-RS,sr;q=0.9", StringComparison.OrdinalIgnoreCase) &&
                          childProtectionObs.GetProperty("ua").GetString()!.Contains($"Chrome/{expectedMajor}.0.0.0", StringComparison.Ordinal) &&
                          childProtectionObs.GetProperty("httpUa").GetString()!.Contains($"Chrome/{expectedMajor}.0.0.0", StringComparison.Ordinal) &&
                          secureChObs.GetProperty("secChUa").GetString()!.Contains($"v=\"{expectedMajor}\"", StringComparison.Ordinal) &&
                          secureChObs.GetProperty("fullBrands").GetString()!.Contains($"{expectedMajor}.", StringComparison.Ordinal) &&
                          childProtectionObs.GetProperty("sw").GetInt32() == cleanFp.ScreenWidth &&
                          childProtectionObs.GetProperty("hc").GetInt32() == cleanFp.HardwareConcurrency &&
                          childProtectionObs.GetProperty("canvasNative").GetBoolean() &&
                          childProtectionObs.GetProperty("nativeToStringThrows").GetBoolean() &&
                          childProtectionObs.GetProperty("privateBlocked").GetBoolean() &&
                          localSecret.RequestCount == 0,
                        "newly opened tab inherits Regional QA (Europe/Belgrade, sr-RS), live WebView2 UA/CH version parity, CdpOnlyClean fingerprint settings, and private-network containment");

                    await EvalUserGestureAsync(secureChildCore, "window.close(); true;");
                    await WaitForConditionAsync(
                        () => mainForm.StandardTabCountForTests == 2 && mainForm.SelectedStandardTabIndexForTests == 0,
                        TimeSpan.FromSeconds(10),
                        "secure-context child window.close() tab removal");

                    // 5. Toolbar New tab button + Ctrl+T, Ctrl+Tab, Ctrl+Shift+Tab, and Ctrl+W shortcuts.
                    var newTabButton = FindButtonByText(mainForm, "New tab");
                    newTabButton.PerformClick();
                    check(mainForm.StandardTabCountForTests == 3 &&
                          mainForm.SelectedStandardTabIndexForTests == 2 &&
                          mainForm.IsAddressBarFocusedForTests,
                        "New tab toolbar button opens a new tab in the same MainForm and focuses the address bar");

                    check(mainForm.TriggerShortcutForTests(WinForms.Keys.Control | WinForms.Keys.W) &&
                          mainForm.StandardTabCountForTests == 2,
                        "Ctrl+W closes the active tab cleanly");

                    check(mainForm.TriggerShortcutForTests(WinForms.Keys.Control | WinForms.Keys.T) &&
                          mainForm.StandardTabCountForTests == 3 &&
                          mainForm.SelectedStandardTabIndexForTests == 2 &&
                          mainForm.IsAddressBarFocusedForTests,
                        "Ctrl+T opens a new tab in the same MainForm and focuses the address bar");

                    check(mainForm.TriggerShortcutForTests(WinForms.Keys.Control | WinForms.Keys.Tab) &&
                          mainForm.SelectedStandardTabIndexForTests == 0 &&
                          mainForm.TriggerShortcutForTests(WinForms.Keys.Control | WinForms.Keys.Shift | WinForms.Keys.Tab) &&
                          mainForm.SelectedStandardTabIndexForTests == 2,
                        "Ctrl+Tab and Ctrl+Shift+Tab cycle forward and backward across tabs in the same MainForm");
                }
                finally
                {
                    if (!mainForm.IsDisposed)
                    {
                        mainForm.Close();
                        var closeSw = System.Diagnostics.Stopwatch.StartNew();
                        while (!mainForm.IsDisposed && closeSw.Elapsed < TimeSpan.FromSeconds(10))
                            await Task.Delay(25);
                        if (!mainForm.IsDisposed)
                            mainForm.Dispose();
                    }
                }
            }
        }
        finally
        {
            await DeleteTempDirSafeAsync(profilesRoot);
        }
    }

    private delegate bool EnumChildProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumChildProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    private static (IntPtr TargetHwnd, string Summary) FindWebView2InputChildHwnd(WinForms.Control webViewControl)
    {
        IntPtr renderWidget = IntPtr.Zero;
        IntPtr firstWidgetWin1 = IntPtr.Zero;
        IntPtr firstWidgetWin0 = IntPtr.Zero;
        var seen = new List<string>();
        EnumChildWindows(webViewControl.Handle, (hwnd, _) =>
        {
            var sb = new StringBuilder(128);
            _ = GetClassNameW(hwnd, sb, sb.Capacity);
            var cls = sb.ToString();
            seen.Add($"{cls}:0x{hwnd.ToInt64():X}");
            if (cls == "Chrome_RenderWidgetHostHWND" && renderWidget == IntPtr.Zero) renderWidget = hwnd;
            else if (cls == "Chrome_WidgetWin_1" && firstWidgetWin1 == IntPtr.Zero) firstWidgetWin1 = hwnd;
            else if (cls == "Chrome_WidgetWin_0" && firstWidgetWin0 == IntPtr.Zero) firstWidgetWin0 = hwnd;
            return true;
        }, IntPtr.Zero);

        if (renderWidget != IntPtr.Zero)
        {
            var parent = GetParent(renderWidget);
            if (parent != IntPtr.Zero)
                return (parent, $"parentOfRender=0x{parent.ToInt64():X} [{string.Join(", ", seen)}]");
        }
        if (firstWidgetWin1 != IntPtr.Zero) return (firstWidgetWin1, $"firstWin1=0x{firstWidgetWin1.ToInt64():X} [{string.Join(", ", seen)}]");
        if (firstWidgetWin0 != IntPtr.Zero) return (firstWidgetWin0, $"firstWin0=0x{firstWidgetWin0.ToInt64():X} [{string.Join(", ", seen)}]");
        if (renderWidget != IntPtr.Zero) return (renderWidget, $"render=0x{renderWidget.ToInt64():X} [{string.Join(", ", seen)}]");
        return (webViewControl.Handle, $"root=0x{webViewControl.Handle.ToInt64():X} [{string.Join(", ", seen)}]");
    }

    private static void PostWebView2KeyChord(IntPtr targetHwnd, int vk, bool ctrl = false, bool shift = false, bool alt = false)
    {
        const uint WM_KEYDOWN = 0x0100;
        const uint WM_KEYUP = 0x0101;
        const uint WM_SYSKEYDOWN = 0x0104;
        const uint WM_SYSKEYUP = 0x0105;
        const int VK_SHIFT = 0x10;
        const int VK_CONTROL = 0x11;
        const int VK_MENU = 0x12;

        uint downMsg = alt && !ctrl ? WM_SYSKEYDOWN : WM_KEYDOWN;
        uint upMsg = alt && !ctrl ? WM_SYSKEYUP : WM_KEYUP;
        IntPtr downLParam = alt ? new IntPtr(0x20000001) : new IntPtr(0x00000001);
        IntPtr upLParam = unchecked((IntPtr)(alt ? 0xE0000001u : 0xC0000001u));

        if (ctrl) PostMessageW(targetHwnd, WM_KEYDOWN, new IntPtr(VK_CONTROL), new IntPtr(0x001D0001));
        if (shift) PostMessageW(targetHwnd, WM_KEYDOWN, new IntPtr(VK_SHIFT), new IntPtr(0x002A0001));
        if (alt) PostMessageW(targetHwnd, WM_SYSKEYDOWN, new IntPtr(VK_MENU), new IntPtr(0x20380001));

        PostMessageW(targetHwnd, downMsg, new IntPtr(vk), downLParam);
        PostMessageW(targetHwnd, upMsg, new IntPtr(vk), upLParam);

        if (alt) PostMessageW(targetHwnd, WM_SYSKEYUP, new IntPtr(VK_MENU), unchecked((IntPtr)0xC0380001u));
        if (shift) PostMessageW(targetHwnd, WM_KEYUP, new IntPtr(VK_SHIFT), unchecked((IntPtr)0xC02A0001u));
        if (ctrl) PostMessageW(targetHwnd, WM_KEYUP, new IntPtr(VK_CONTROL), unchecked((IntPtr)0xC01D0001u));
    }

    private static async Task<bool> SubmitAddressAndWaitAsync(MainForm form, CoreWebView2 core, string address, TimeSpan timeout)
    {
        ulong? targetNavId = null;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnStarting(object? s, CoreWebView2NavigationStartingEventArgs e)
        {
            targetNavId ??= e.NavigationId;
        }
        void OnCompleted(object? s, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (!targetNavId.HasValue || e.NavigationId != targetNavId.Value)
                return;
            core.NavigationStarting -= OnStarting;
            core.NavigationCompleted -= OnCompleted;
            tcs.TrySetResult(e.IsSuccess);
        }
        core.NavigationStarting += OnStarting;
        core.NavigationCompleted += OnCompleted;
        try
        {
            if (!form.SubmitAddress(address))
                return false;
            return await tcs.Task.WaitAsync(timeout);
        }
        finally
        {
            core.NavigationStarting -= OnStarting;
            core.NavigationCompleted -= OnCompleted;
        }
    }

    private static async Task CloseMainFormCleanlyAsync(MainForm form)
    {
        if (form.IsDisposed) return;
        form.Close();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!form.IsDisposed && sw.Elapsed < TimeSpan.FromSeconds(10))
            await Task.Delay(25);
        if (!form.IsDisposed)
            form.Dispose();
    }

    private static async Task RunChromeFeaturesAndFocusedWebViewShortcutsTestsAsync(Action<bool, string> check)
    {
        using var server = new ProbeHttpServer();
        await using var gateway = LoopbackProxyGateway.StartStandardProfile();
        gateway.SwitchToDirect();

        var smallClampedFp = DeviceFingerprintGenerator.CreateUnique([], enabled: true, mode: FingerprintIsolationMode.CdpOnlyClean) with
        {
            ScreenWidth = 1366,
            ScreenHeight = 768,
            AvailWidth = 1366,
            AvailHeight = 728,
            DeviceScaleFactor = 1.0
        };
        var liveVer = WebView2RegionalQa.TryGetAvailableBrowserVersion() ?? "Evergreen";
        var profilesRoot = CreateTempDir("aegis-wv2-chrome-features-");

        try
        {
            var repo = new ProfileRepository(profilesRoot);
            var profA = repo.Create("chrome-alpha");
            var profB = repo.Create("chrome-beta");
            var pathA = BrowserPolicy.ProfilePath(profilesRoot, profA.Slug);
            var pathB = BrowserPolicy.ProfilePath(profilesRoot, profB.Slug);

            // Seed a profile-scoped DownloadHistoryEntry in Profile A before launching MainForm.
            var sampleDestA = Path.Combine(pathA, "survey-report.pdf");
            File.WriteAllText(sampleDestA, "pdf-fixture");
            using (var seedLeaseA = new ProfileLease(pathA))
            {
                var dlStoreA = new DownloadHistoryStore(pathA, seedLeaseA);
                var now = DateTimeOffset.UtcNow;
                dlStoreA.Save([
                    new DownloadHistoryEntry("survey-report.pdf", "portal.example.org", sampleDestA, 11, 11, DownloadFinalStatus.Completed, now.AddSeconds(-2), now)
                ]);
            }

            // Phase 1: Profile A — test AcceleratorKeyPressed while WebView2 <input> has focus, iframe NewWindowRequested,
            // Chrome tab strip (+, × on inactive tab, middle-click, Duplicate, Close others, Reopen >=10 closed tabs),
            // zoom badge, one-click Bookmark Star, Bookmarks Bar (Ctrl+Shift+B), Downloads (Ctrl+J), and window clamping.
            using (var leaseA = new ProfileLease(pathA))
            {
                var wvFolderA = WebView2StandardProfile.PrepareUserDataFolder(profilesRoot, profA.Slug, leaseA);
                var formA = new MainForm(
                    profile: profA.Slug,
                    profilePath: pathA,
                    webView2UserDataFolder: wvFolderA,
                    lease: leaseA,
                    webView2RuntimeVersion: liveVer,
                    compatibilityPreset: true,
                    developerGateway: gateway,
                    profilesRoot: profilesRoot,
                    deviceFingerprint: smallClampedFp)
                {
                    ShowInTaskbar = false,
                    StartPosition = WinForms.FormStartPosition.Manual,
                    Location = new System.Drawing.Point(-32000, -32000)
                };

                try
                {
                    formA.Show();
                    await WaitForConditionAsync(
                        () => formA.StandardTabCountForTests == 1 &&
                              formA.GetStandardTabCoreForTests(0) is not null &&
                              formA.GetStandardTabTitleForTests(0).Contains("Local diagnostics", StringComparison.OrdinalIgnoreCase),
                        TimeSpan.FromSeconds(15),
                        "Profile A MainForm startup");

                    var hostUrl = $"http://127.0.0.1:{server.Port}/chrome-focus-host";
                    formA.SubmitAddress(hostUrl);
                    await WaitForConditionAsync(
                        () => formA.GetStandardTabTitleForTests(0) == "Chrome Focus Host",
                        TimeSpan.FromSeconds(12),
                        "Profile A navigation to /chrome-focus-host");

                    var tab0Core = formA.GetStandardTabCoreForTests(0)!;
                    var geomObs = await EvalAsyncScriptAsync(tab0Core, "({ ow: window.outerWidth, oh: window.outerHeight, sw: screen.width, ah: screen.availHeight })");
                    check(geomObs.GetProperty("ow").GetInt32() <= geomObs.GetProperty("sw").GetInt32() &&
                          geomObs.GetProperty("oh").GetInt32() <= geomObs.GetProperty("ah").GetInt32(),
                        "MainForm Chrome tab strip and bookmarks bar preserve clamped window.outerWidth <= screen.width and window.outerHeight <= screen.availHeight");

                    // Smart Omnibox checks: domain auto-prefixes https:// while plain terms route to configured search engine.
                    var resolvedDomain = AddressInputResolver.Resolve("survey.example.org/portal", "duckduckgo");
                    var resolvedSearchDdg = AddressInputResolver.Resolve("regional qa timezone check", "duckduckgo");
                    var resolvedSearchBrave = AddressInputResolver.Resolve("regional qa timezone check", "brave");
                    check(resolvedDomain.Kind == AddressInputKind.Navigation &&
                          resolvedDomain.Url == "https://survey.example.org/portal" &&
                          resolvedSearchDdg.Kind == AddressInputKind.Search &&
                          resolvedSearchDdg.Url!.StartsWith("https://duckduckgo.com/", StringComparison.Ordinal) &&
                          resolvedSearchBrave.Kind == AddressInputKind.Search &&
                          resolvedSearchBrave.Url!.StartsWith("https://search.brave.com/", StringComparison.Ordinal),
                        "Smart Omnibox distinguishes domain/URL inputs (auto-prefixing https://) from plain search queries routed to the configured search engine");

                    // Focus the HTML <input id="focus-trap"> inside WebView2 and verify activeElement.
                    var tab0Control = formA.TabStripForTests.TabPages[0].Controls[0];
                    formA.FocusStandardTabViewForTests(0);
                    await EvalUserGestureAsync(tab0Core, "const el = document.getElementById('focus-trap'); el.focus(); el.id === document.activeElement.id;");
                    var activeId = (await EvalAsyncScriptAsync(tab0Core, "document.activeElement ? document.activeElement.id : ''")).GetString();
                    check(activeId == "focus-trap", "HTML <input> inside WebView2 document holds active DOM focus");

                    // Verify live cross-process CoreWebView2Controller.AcceleratorKeyPressed hook on Chrome_WidgetWin_1 via F5 (0x74) reload
                    // (AreBrowserAcceleratorKeysEnabled = false, so reload proves our live COM AcceleratorKeyPressed hook intercepted and dispatched F5).
                    var (inputHwnd, hwndSummary) = FindWebView2InputChildHwnd(tab0Control);
                    var beforeLiveCount = formA.GetStandardTabAcceleratorStatsForTests(0).Count;
                    var f5ReloadDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    void OnF5ReloadCompleted(object? s, CoreWebView2NavigationCompletedEventArgs e)
                    {
                        tab0Core.NavigationCompleted -= OnF5ReloadCompleted;
                        f5ReloadDone.TrySetResult(e.IsSuccess);
                    }
                    tab0Core.NavigationCompleted += OnF5ReloadCompleted;
                    PostWebView2KeyChord(inputHwnd, 0x74); // VK_F5 WM_KEYDOWN/WM_KEYUP across processes
                    var f5ReloadSucceeded = await f5ReloadDone.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    var liveStats = formA.GetStandardTabAcceleratorStatsForTests(0);
                    check(liveStats.Hooked &&
                          liveStats.Count > beforeLiveCount &&
                          f5ReloadSucceeded,
                        $"live CoreWebView2Controller.AcceleratorKeyPressed hook receives cross-process F5 from Chrome_WidgetWin_1 and reloads active tab while WebView2 <input> had focus (hooked={liveStats.Hooked}, events={liveStats.Count}, hwnds={hwndSummary})");

                    // Return focus inside WebView2 HTML <input id="focus-trap"> and verify normal editing/copy/paste keys are NOT swallowed.
                    formA.FocusStandardTabViewForTests(0);
                    await EvalUserGestureAsync(tab0Core, "document.getElementById('focus-trap').focus(); true;");
                    check(!formA.SimulateWebViewAcceleratorChordForTests(0, 0x41) &&                  // 'A'
                          !formA.SimulateWebViewAcceleratorChordForTests(0, 0x41, ctrl: true) &&      // Ctrl+A
                          !formA.SimulateWebViewAcceleratorChordForTests(0, 0x43, ctrl: true) &&      // Ctrl+C
                          !formA.SimulateWebViewAcceleratorChordForTests(0, 0x56, ctrl: true),        // Ctrl+V
                        "AcceleratorKeyPressed leaves standard <input> typing and clipboard keys (A, Ctrl+A, Ctrl+C, Ctrl+V) untouched");

                    // 1. Zoom via AcceleratorKeyPressed while WebView2 <input> has focus: Ctrl+Plus (0xBB) -> 110%, Ctrl+Minus (0xBD) -> 100% -> 90%, Ctrl+0 (0x30) -> hidden at 100%.
                    check(formA.SimulateWebViewAcceleratorChordForTests(0, 0xBB, ctrl: true),
                        "AcceleratorKeyPressed marks Ctrl+Plus handled");
                    await WaitForConditionAsync(
                        () => formA.ZoomBadgeForTests.Visible && formA.ZoomBadgeForTests.Text == "110%",
                        TimeSpan.FromSeconds(8),
                        "AcceleratorKeyPressed Ctrl+Plus zoom to 110%");
                    check(formA.ZoomBadgeForTests.Visible && formA.ZoomBadgeForTests.Text == "110%",
                        "AcceleratorKeyPressed Ctrl+Plus zooms active WebView2 tab and displays 110% ZoomBadge");

                    _ = formA.SimulateWebViewAcceleratorChordForTests(0, 0xBD, ctrl: true);
                    _ = formA.SimulateWebViewAcceleratorChordForTests(0, 0xBD, ctrl: true);
                    await WaitForConditionAsync(
                        () => formA.ZoomBadgeForTests.Visible && formA.ZoomBadgeForTests.Text == "90%",
                        TimeSpan.FromSeconds(8),
                        "AcceleratorKeyPressed Ctrl+Minus zoom to 90%");
                    check(formA.ZoomBadgeForTests.Visible && formA.ZoomBadgeForTests.Text == "90%",
                        "AcceleratorKeyPressed Ctrl+Minus zooms out and updates ZoomBadge to 90%");

                    check(formA.SimulateWebViewAcceleratorChordForTests(0, 0x30, ctrl: true),
                        "AcceleratorKeyPressed marks Ctrl+0 handled");
                    await WaitForConditionAsync(
                        () => !formA.ZoomBadgeForTests.Visible,
                        TimeSpan.FromSeconds(8),
                        "AcceleratorKeyPressed Ctrl+0 zoom reset to 100%");
                    check(!formA.ZoomBadgeForTests.Visible,
                        "AcceleratorKeyPressed Ctrl+0 resets zoom to 100% and hides ZoomBadge");

                    // 2. One-click Bookmark toggle via AcceleratorKeyPressed Ctrl+D (0x44) + Bookmarks Bar toggle via Ctrl+Shift+B (0x42).
                    var starBtn = formA.Controls.Find("BookmarkStar", true).OfType<WinForms.Button>().Single();
                    check(starBtn.Text == "\u2606" && formA.BookmarksBarForTests.Visible,
                        "BookmarkStar starts empty (☆) and BookmarksBar is visible for Profile A");

                    check(formA.SimulateWebViewAcceleratorChordForTests(0, 0x44, ctrl: true),
                        "AcceleratorKeyPressed marks Ctrl+D handled");
                    await WaitForConditionAsync(
                        () => starBtn.Text == "\u2605" &&
                              formA.BookmarksBarForTests.Controls.OfType<WinForms.Button>().Any(b => b.Text == "Chrome Focus Host"),
                        TimeSpan.FromSeconds(8),
                        "AcceleratorKeyPressed Ctrl+D one-click bookmark add");
                    check(starBtn.Text == "\u2605" &&
                          formA.BookmarksBarForTests.Controls.OfType<WinForms.Button>().Any(b => b.Text == "Chrome Focus Host"),
                        "AcceleratorKeyPressed Ctrl+D bookmarks the active page in one click and populates the Bookmarks Bar");

                    _ = formA.SimulateWebViewAcceleratorChordForTests(0, 0x42, ctrl: true, shift: true);
                    await WaitForConditionAsync(() => !formA.BookmarksBarForTests.Visible, TimeSpan.FromSeconds(8), "Ctrl+Shift+B hide BookmarksBar");
                    _ = formA.SimulateWebViewAcceleratorChordForTests(0, 0x42, ctrl: true, shift: true);
                    await WaitForConditionAsync(() => formA.BookmarksBarForTests.Visible, TimeSpan.FromSeconds(8), "Ctrl+Shift+B show BookmarksBar");
                    check(formA.BookmarksBarForTests.Visible,
                        "AcceleratorKeyPressed Ctrl+Shift+B toggles Bookmarks Bar visibility");

                    // 3. Downloads panel via AcceleratorKeyPressed Ctrl+J (0x4A) showing Profile A's DownloadHistoryStore record.
                    check(formA.SimulateWebViewAcceleratorChordForTests(0, 0x4A, ctrl: true),
                        "AcceleratorKeyPressed marks Ctrl+J handled");
                    await WaitForConditionAsync(() => formA.DownloadsWindowForTests is not null, TimeSpan.FromSeconds(8), "Ctrl+J DownloadsForm open");
                    var dlFormA = formA.DownloadsWindowForTests!;
                    var dlListA = dlFormA.Controls.Find("DownloadsList", true).OfType<WinForms.ListView>().Single();
                    check(dlListA.Items.Count == 1 && dlListA.Items[0].Text == "survey-report.pdf",
                        "AcceleratorKeyPressed Ctrl+J opens DownloadsForm backed by active profile's DownloadHistoryStore");
                    dlFormA.Close();

                    // 4. AcceleratorKeyPressed Ctrl+L (0x4C) focuses and selects full omnibox URL; verify <input> value wasn't corrupted.
                    tab0Control.Focus();
                    await EvalUserGestureAsync(tab0Core, "document.getElementById('focus-trap').focus(); true;");
                    var inputValAfterChords = (await EvalAsyncScriptAsync(tab0Core, "document.getElementById('focus-trap').value")).GetString();
                    check(formA.SimulateWebViewAcceleratorChordForTests(0, 0x4C, ctrl: true),
                        "AcceleratorKeyPressed marks Ctrl+L handled");
                    await WaitForConditionAsync(
                        () => formA.IsAddressBarFocusedForTests && formA.AddressBarSelectionLengthForTests == formA.AddressBarTextForTests.Length,
                        TimeSpan.FromSeconds(8),
                        "AcceleratorKeyPressed Ctrl+L address bar focus & select-all");
                    check(inputValAfterChords == "keep-intact" &&
                          formA.IsAddressBarFocusedForTests &&
                          formA.AddressBarSelectionLengthForTests == formA.AddressBarTextForTests.Length,
                        "AcceleratorKeyPressed Ctrl+L focuses and selects full omnibox URL without leaking chord characters into the focused webpage <input>");

                    // 5. Iframe NewWindowRequested audit: <a target="_blank"> and window.open(...) inside an <iframe> open as tabs in the same MainForm.
                    await EvalUserGestureAsync(tab0Core, "document.getElementById('child-iframe').contentWindow.document.getElementById('iframe-blank-link').click(); true;");
                    await WaitForConditionAsync(
                        () => formA.StandardTabCountForTests == 2 && formA.GetStandardTabTitleForTests(1) == "Blank Target Child",
                        TimeSpan.FromSeconds(12),
                        "iframe <a target=\"_blank\"> in-window tab creation");

                    formA.TriggerShortcutForTests(WinForms.Keys.Control | WinForms.Keys.D1);
                    await EvalUserGestureAsync(tab0Core, "document.getElementById('child-iframe').contentWindow.open('/tabs-grandchild', '_blank'); true;");
                    await WaitForConditionAsync(
                        () => formA.StandardTabCountForTests == 3 && formA.GetStandardTabTitleForTests(2) == "Grandchild Tab",
                        TimeSpan.FromSeconds(12),
                        "iframe window.open in-window tab creation");
                    check(formA.StandardTabCountForTests == 3 && formA.OwnedForms.Length == 0,
                        "links with target=\"_blank\" and window.open(...) inside an <iframe> open as tabs inside the same MainForm without spawning external windows");

                    // 6. Focused WebView2 AcceleratorKeyPressed Ctrl+1..9, Ctrl+T, Ctrl+W, and Ctrl+Shift+T.
                    _ = formA.SimulateWebViewAcceleratorChordForTests(2, 0x31, ctrl: true); // Ctrl+1 -> index 0
                    await WaitForConditionAsync(() => formA.SelectedStandardTabIndexForTests == 0, TimeSpan.FromSeconds(8), "AcceleratorKeyPressed Ctrl+1");
                    _ = formA.SimulateWebViewAcceleratorChordForTests(0, 0x39, ctrl: true); // Ctrl+9 -> last tab (index 2)
                    await WaitForConditionAsync(() => formA.SelectedStandardTabIndexForTests == 2, TimeSpan.FromSeconds(8), "AcceleratorKeyPressed Ctrl+9");

                    _ = formA.SimulateWebViewAcceleratorChordForTests(2, 0x57, ctrl: true); // Ctrl+W -> closes Grandchild Tab (index 2)
                    await WaitForConditionAsync(() => formA.StandardTabCountForTests == 2, TimeSpan.FromSeconds(8), "AcceleratorKeyPressed Ctrl+W");

                    _ = formA.SimulateWebViewAcceleratorChordForTests(formA.SelectedStandardTabIndexForTests, 0x54, ctrl: true, shift: true); // Ctrl+Shift+T
                    await WaitForConditionAsync(
                        () => formA.StandardTabCountForTests == 3 && formA.GetStandardTabTitleForTests(2) == "Grandchild Tab",
                        TimeSpan.FromSeconds(12),
                        "AcceleratorKeyPressed Ctrl+Shift+T reopen closed tab");
                    check(formA.StandardTabCountForTests == 3 && formA.GetStandardTabTitleForTests(2) == "Grandchild Tab",
                        "AcceleratorKeyPressed Ctrl+1, Ctrl+9, Ctrl+W, and Ctrl+Shift+T switch, close, and reopen closed tabs with original URL while WebView2 has focus");

                    // 7. Chrome-style Tab Strip: inline '+' button, '×' close on INACTIVE tab, middle-click close, Duplicate tab, Close other tabs, and >=10 closed-tab stack depth.
                    var strip = formA.TabStripForTests;
                    var plusRect = strip.GetInlineNewTabButtonRect();
                    strip.HandleHeaderMouseClickForTests(new System.Drawing.Point(plusRect.Left + plusRect.Width / 2, plusRect.Top + plusRect.Height / 2), WinForms.MouseButtons.Left);
                    check(formA.StandardTabCountForTests == 4 && formA.SelectedStandardTabIndexForTests == 3 && formA.IsAddressBarFocusedForTests,
                        "clicking inline '+' button at the end of ChromeTabStripControl opens a new tab and focuses the address bar");

                    // Close INACTIVE Tab 1 via its per-tab '×' button while Tab 3 remains active!
                    var inactiveCloseRect = strip.GetTabCloseButtonRect(1);
                    strip.HandleHeaderMouseClickForTests(
                        new System.Drawing.Point(inactiveCloseRect.Left + inactiveCloseRect.Width / 2, inactiveCloseRect.Top + inactiveCloseRect.Height / 2),
                        WinForms.MouseButtons.Left);
                    check(formA.StandardTabCountForTests == 3 && formA.SelectedStandardTabIndexForTests == 2,
                        "clicking per-tab '×' close button on an inactive tab closes that specific tab while keeping the current active tab selected");

                    // Middle-click Tab 2 header closes Tab 2.
                    var tab2HeaderRect = strip.GetTabRect(2);
                    strip.HandleHeaderMouseClickForTests(
                        new System.Drawing.Point(tab2HeaderRect.Left + 24, tab2HeaderRect.Top + tab2HeaderRect.Height / 2),
                        WinForms.MouseButtons.Middle);
                    check(formA.StandardTabCountForTests == 2,
                        "middle-clicking anywhere on a tab header closes that tab");

                    // Duplicate Tab 0 and test Close other tabs + 10-deep closed-tab history stack (Ctrl+Shift+T).
                    formA.DuplicateStandardTab(strip.TabPages[0]);
                    await WaitForConditionAsync(
                        () => formA.StandardTabCountForTests == 3 && formA.GetStandardTabTitleForTests(2) == "Chrome Focus Host",
                        TimeSpan.FromSeconds(12),
                        "Duplicate tab navigation");
                    check(formA.StandardTabCountForTests == 3 && formA.GetStandardTabTitleForTests(2) == "Chrome Focus Host",
                        "Duplicate tab opens a new tab in the same window at the source tab's URL");

                    // Open 10 distinct numbered tabs so Close other tabs pushes >=10 URLs onto the closed-tab history stack.
                    for (var n = 1; n <= 10; n++)
                    {
                        formA.TriggerShortcutForTests(WinForms.Keys.Control | WinForms.Keys.T);
                        formA.SubmitAddress($"http://127.0.0.1:{server.Port}/chrome-numbered?n={n}");
                    }
                    await WaitForConditionAsync(
                        () => formA.StandardTabCountForTests == 13 &&
                              Enumerable.Range(3, 10).All(idx => formA.GetStandardTabTitleForTests(idx).StartsWith("Numbered Tab ", StringComparison.Ordinal)),
                        TimeSpan.FromSeconds(20),
                        "10 numbered tabs loaded");

                    formA.CloseOtherStandardTabs(strip.TabPages[0]);
                    check(formA.StandardTabCountForTests == 1 && formA.ClosedTabHistoryCountForTests >= 10,
                        $"Close other tabs closes all non-target tabs and retains >=10 entries on the closed-tab stack (count={formA.ClosedTabHistoryCountForTests})");

                    for (var r = 0; r < 10; r++)
                        check(formA.ReopenClosedStandardTab(), $"Ctrl+Shift+T reopens closed tab #{r + 1} from >=10-deep history stack");
                    check(formA.StandardTabCountForTests == 11, "reopening 10 closed tabs restores all 10 tabs into MainForm");

                    // Keep 2 clean tabs open and enable per-profile session tab restore before closing Profile A.
                    formA.CloseOtherStandardTabs(strip.TabPages[0]);
                    formA.TriggerShortcutForTests(WinForms.Keys.Control | WinForms.Keys.T);
                    formA.SubmitAddress($"http://127.0.0.1:{server.Port}/tabs-blank-child");
                    await WaitForConditionAsync(
                        () => formA.StandardTabCountForTests == 2 && formA.GetStandardTabTitleForTests(1) == "Blank Target Child",
                        TimeSpan.FromSeconds(12),
                        "second tab before session save");
                    formA.RestorePreviousTabsEnabledForTests = true;
                }
                finally
                {
                    await CloseMainFormCleanlyAsync(formA);
                }
            }

            // Phase 2: Relaunch Profile A -> verify open tabs restore automatically; launch Profile B -> verify zero bookmarks, downloads, or restored tabs leak from Profile A!
            using (var leaseAReopen = new ProfileLease(pathA))
            {
                var wvFolderA = WebView2StandardProfile.PrepareUserDataFolder(profilesRoot, profA.Slug, leaseAReopen);
                var formAReopened = new MainForm(
                    profile: profA.Slug,
                    profilePath: pathA,
                    webView2UserDataFolder: wvFolderA,
                    lease: leaseAReopen,
                    webView2RuntimeVersion: liveVer,
                    compatibilityPreset: true,
                    developerGateway: gateway,
                    profilesRoot: profilesRoot,
                    deviceFingerprint: smallClampedFp)
                {
                    ShowInTaskbar = false,
                    StartPosition = WinForms.FormStartPosition.Manual,
                    Location = new System.Drawing.Point(-32000, -32000)
                };

                try
                {
                    formAReopened.Show();
                    await WaitForConditionAsync(
                        () => formAReopened.StandardTabCountForTests == 2 &&
                              formAReopened.GetStandardTabTitleForTests(0) == "Chrome Focus Host" &&
                              formAReopened.GetStandardTabTitleForTests(1) == "Blank Target Child",
                        TimeSpan.FromSeconds(15),
                        "Profile A session tab restore on relaunch");
                    check(formAReopened.StandardTabCountForTests == 2 &&
                          formAReopened.GetStandardTabTitleForTests(0) == "Chrome Focus Host" &&
                          formAReopened.GetStandardTabTitleForTests(1) == "Blank Target Child",
                        "Profile A restores its saved open tabs on relaunch when session tab restore is enabled");
                }
                finally
                {
                    await CloseMainFormCleanlyAsync(formAReopened);
                }
            }

            using (var leaseB = new ProfileLease(pathB))
            {
                var wvFolderB = WebView2StandardProfile.PrepareUserDataFolder(profilesRoot, profB.Slug, leaseB);
                var formB = new MainForm(
                    profile: profB.Slug,
                    profilePath: pathB,
                    webView2UserDataFolder: wvFolderB,
                    lease: leaseB,
                    webView2RuntimeVersion: liveVer,
                    compatibilityPreset: true,
                    developerGateway: gateway,
                    profilesRoot: profilesRoot,
                    deviceFingerprint: smallClampedFp)
                {
                    ShowInTaskbar = false,
                    StartPosition = WinForms.FormStartPosition.Manual,
                    Location = new System.Drawing.Point(-32000, -32000)
                };

                try
                {
                    formB.Show();
                    await WaitForConditionAsync(
                        () => formB.StandardTabCountForTests == 1 &&
                              formB.GetStandardTabTitleForTests(0).Contains("Local diagnostics", StringComparison.OrdinalIgnoreCase),
                        TimeSpan.FromSeconds(15),
                        "Profile B clean default startup");

                    formB.OpenDownloads();
                    var dlListB = formB.DownloadsWindowForTests!.Controls.Find("DownloadsList", true).OfType<WinForms.ListView>().Single();
                    check(!formB.RestorePreviousTabsEnabledForTests &&
                          formB.StandardTabCountForTests == 1 &&
                          !formB.BookmarksBarForTests.Controls.OfType<WinForms.Button>().Any() &&
                          dlListB.Items.Count == 0,
                        "Profile B keeps Bookmarks Bar, DownloadHistoryStore, and session tab restore strictly isolated from Profile A");
                    formB.DownloadsWindowForTests.Close();
                }
                finally
                {
                    await CloseMainFormCleanlyAsync(formB);
                }
            }
        }
        finally
        {
            await DeleteTempDirSafeAsync(profilesRoot);
        }
    }

    private static async Task RunEmbeddedMarkerHidingAndStartupProxyGeoGuardTestsAsync(Action<bool, string> check)
    {
        using var origin = new ProbeHttpServer();
        using var publicSocks = new MultiHostSocks5hServer(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["public-audit.qa.invalid"] = origin.Port
        });
        using var usHttpProxy = new HostnameCapturingHttpProxyServer(origin.Port, allowLoopbackTarget: true);
        using var auth407Proxy = new Always407HttpProxyServer();

        var liveVer = WebView2RegionalQa.TryGetAvailableBrowserVersion() ?? "Evergreen";
        var expectedMajor = DeviceFingerprintProfile.ResolveMajorVersion(liveVer);
        var expectedMajorStr = expectedMajor.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var profilesRoot = CreateTempDir("aegis-wv2-markers-geosync-");

        try
        {
            var profileRepo = new ProfileRepository(profilesRoot);
            var proxyRepo = new ProxyRepository(profilesRoot);
            var vault = new ProxyCredentialVault(profilesRoot);
            var proxyEditor = new ProxyConfigurationEditor(profilesRoot, proxyRepo, vault);

            // 1. Embedded-browser marker hiding & brand audit on public HTTP origin + secure loopback origin
            //    even when FingerprintIsolationMode is Off (where native WebView2 would otherwise expose "Microsoft Edge WebView2" & chrome.webview).
            var offProfile = profileRepo.Create("markers-off-profile");
            var offFp = profileRepo.SetDeviceFingerprintMode(offProfile, FingerprintIsolationMode.Off);
            var offPath = BrowserPolicy.ProfilePath(profilesRoot, offProfile.Slug);
            await using (var gateway1 = LoopbackProxyGateway.StartStandardProfile())
            {
                gateway1.SwitchToUpstream(ProxyProtocol.Socks5, publicSocks.Endpoint);
                using var lease1 = new ProfileLease(offPath);
                var wvFolder1 = WebView2StandardProfile.PrepareUserDataFolder(profilesRoot, offProfile.Slug, lease1);
                var form1 = new MainForm(
                    profile: offProfile.Slug,
                    profilePath: offPath,
                    webView2UserDataFolder: wvFolder1,
                    lease: lease1,
                    webView2RuntimeVersion: liveVer,
                    compatibilityPreset: true,
                    developerGateway: gateway1,
                    profilesRoot: profilesRoot,
                    initialProxyStatus: ProfileProxyStatus.ActiveUpstream(ProxyProtocol.Socks5, "127.0.0.1", publicSocks.Endpoint.Port),
                    deviceFingerprint: offFp)
                {
                    ShowInTaskbar = false,
                    StartPosition = WinForms.FormStartPosition.Manual,
                    Location = new System.Drawing.Point(-32000, -32000)
                };

                try
                {
                    form1.Show();
                    await WaitForConditionAsync(
                        () => form1.StandardTabCountForTests == 1 &&
                              form1.GetStandardTabCoreForTests(0) is not null &&
                              form1.GetStandardTabTitleForTests(0).Contains("Local diagnostics", StringComparison.OrdinalIgnoreCase),
                        TimeSpan.FromSeconds(15),
                        "MainForm diagnostics startup in FingerprintIsolationMode.Off");

                    var core1 = form1.GetStandardTabCoreForTests(0)!;
                    var diagText = await EvalStringAsync(core1, "document.getElementById('engine-state')?.textContent || ''");
                    check(diagText.Contains("\"profile\": \"markers-off-profile\"", StringComparison.Ordinal),
                        "internal aegis-diagnostics.invalid page continues rendering cleanly with WebView2 marker hiding active");

                    // Public HTTP origin check through SOCKS5h proxy:
                    check(await SubmitAddressAndWaitAsync(form1, core1, $"http://public-audit.qa.invalid:{origin.Port}/chrome-focus-host", TimeSpan.FromSeconds(12)),
                        "public HTTP page loads through SOCKS5h proxy for embedded-marker audit");

                    var publicMarkerObs = await EvalAsyncScriptAsync(core1, """
                        (async () => {
                            const net = await fetch('/headers-echo').then(r => r.json());
                            const iframeWin = document.getElementById('child-iframe')?.contentWindow;
                            const blankFrame = document.createElement('iframe');
                            document.body.appendChild(blankFrame);
                            const blankWin = blankFrame.contentWindow;
                            return {
                                webviewType: typeof window.chrome?.webview,
                                webviewInChrome: !!(window.chrome && ('webview' in window.chrome)),
                                iframeWebviewType: iframeWin ? typeof iframeWin.chrome?.webview : 'undefined',
                                blankWebviewType: blankWin ? typeof blankWin.chrome?.webview : 'undefined',
                                jsUa: navigator.userAgent,
                                httpUa: net.ua
                            };
                        })()
                        """);

                    check(publicMarkerObs.GetProperty("webviewType").GetString() == "undefined" &&
                          !publicMarkerObs.GetProperty("webviewInChrome").GetBoolean() &&
                          publicMarkerObs.GetProperty("iframeWebviewType").GetString() == "undefined" &&
                          publicMarkerObs.GetProperty("blankWebviewType").GetString() == "undefined",
                        "typeof window.chrome?.webview === 'undefined' across public HTTP pages and child iframes");

                    // Secure-context [SecureContext] check for Client Hints brands & Sec-CH-UA / Sec-CH-UA-Full-Version-List headers:
                    gateway1.SwitchToDirect();
                    check(await SubmitAddressAndWaitAsync(form1, core1, $"http://127.0.0.1:{origin.Port}/echo-page", TimeSpan.FromSeconds(12)),
                        "secure-context page loads with Accept-CH for full Client Hints header audit");

                    var brandAuditObs = await EvalAsyncScriptAsync(core1, """
                        (async () => {
                            const net = await fetch('/headers-echo').then(r => r.json());
                            const brands = navigator.userAgentData ? navigator.userAgentData.brands : [];
                            const he = navigator.userAgentData
                                ? await navigator.userAgentData.getHighEntropyValues(['fullVersionList'])
                                : { fullVersionList: [] };
                            return {
                                webviewType: typeof window.chrome?.webview,
                                jsUa: navigator.userAgent,
                                httpUa: net.ua,
                                secChUa: net.secChUa,
                                secChUaFull: net.secChUaFull,
                                brands: brands.map(b => b.brand + ':' + b.version).join('|'),
                                fullBrands: (he.fullVersionList || []).map(b => b.brand + ':' + b.version).join('|')
                            };
                        })()
                        """);

                    var jsUa = brandAuditObs.GetProperty("jsUa").GetString() ?? "";
                    var httpUa = brandAuditObs.GetProperty("httpUa").GetString() ?? "";
                    var secChUa = brandAuditObs.GetProperty("secChUa").GetString() ?? "";
                    var secChUaFull = brandAuditObs.GetProperty("secChUaFull").GetString() ?? "";
                    var lowBrandsText = brandAuditObs.GetProperty("brands").GetString() ?? "";
                    var fullBrandsText = brandAuditObs.GetProperty("fullBrands").GetString() ?? "";
                    var combinedBrandSurface = string.Join(" || ", [jsUa, httpUa, secChUa, secChUaFull, lowBrandsText, fullBrandsText]);

                    check(brandAuditObs.GetProperty("webviewType").GetString() == "undefined" &&
                          !combinedBrandSurface.Contains("WebView2", StringComparison.OrdinalIgnoreCase) &&
                          !combinedBrandSurface.Contains("AegisBrowser", StringComparison.OrdinalIgnoreCase) &&
                          lowBrandsText.Contains($"Chromium:{expectedMajorStr}", StringComparison.Ordinal) &&
                          lowBrandsText.Contains($"Microsoft Edge:{expectedMajorStr}", StringComparison.Ordinal) &&
                          fullBrandsText.Contains($"Chromium:{expectedMajorStr}.", StringComparison.Ordinal) &&
                          fullBrandsText.Contains($"Microsoft Edge:{expectedMajorStr}.", StringComparison.Ordinal) &&
                          secChUa.Contains($"\"Chromium\";v=\"{expectedMajorStr}\"", StringComparison.Ordinal) &&
                          secChUa.Contains($"\"Microsoft Edge\";v=\"{expectedMajorStr}\"", StringComparison.Ordinal),
                        $"User-Agent, Sec-CH-UA, Sec-CH-UA-Full-Version-List, and navigator.userAgentData.brands contain zero WebView2 or AegisBrowser tokens and advertise standard desktop Chromium/Microsoft Edge v{expectedMajorStr} (brands={lowBrandsText})");
                }
                finally
                {
                    await CloseMainFormCleanlyAsync(form1);
                }
            }

            // 2. Automatic Startup Proxy Geo-Sync + Emulation.setGeolocationOverride US City Alignment:
            //    Seed profile with stale Europe/Belgrade settings, configure saved US NYC proxy, and verify MainForm
            //    automatically updates timezone, locale, Accept-Language, and geolocation (lat/lon + 5000m accuracy) on launch!
            var usSyncProfile = profileRepo.Create("auto-us-geosync");
            var usSyncPath = BrowserPolicy.ProfilePath(profilesRoot, usSyncProfile.Slug);
            new QaRegionalSettingsStore(usSyncPath).Save(new QaRegionalSettings
            {
                QaTimezoneId = "Europe/Belgrade",
                QaLocale = "sr-RS",
                QaAcceptLanguage = "sr-RS,sr;q=0.9",
                QaLatitude = 44.7866,
                QaLongitude = 20.4489
            });
            var savedUsProxy = proxyEditor.Save(
                usSyncProfile,
                new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", usHttpProxy.Endpoint.Port, false, null, "US NYC Exit", true),
                0,
                null).Configuration;

            await using (var gateway2 = LoopbackProxyGateway.StartStandardProfile())
            {
                var initialUsStatus = await gateway2.ApplyProfileProxyAsync(savedUsProxy, usSyncProfile.Id, vault);
                using var lease2 = new ProfileLease(usSyncPath);
                var wvFolder2 = WebView2StandardProfile.PrepareUserDataFolder(profilesRoot, usSyncProfile.Slug, lease2);
                var tester2 = new ProxyTransportTester(TimeSpan.FromSeconds(5));
                var cleanFp2 = profileRepo.SetDeviceFingerprintMode(usSyncProfile, FingerprintIsolationMode.CdpOnlyClean);

                var form2 = new MainForm(
                    profile: usSyncProfile.Slug,
                    profilePath: usSyncPath,
                    webView2UserDataFolder: wvFolder2,
                    lease: lease2,
                    webView2RuntimeVersion: liveVer,
                    compatibilityPreset: true,
                    developerGateway: gateway2,
                    qaSettings: new QaRegionalSettingsStore(usSyncPath).Load(),
                    profilesRoot: profilesRoot,
                    initialProxyStatus: initialUsStatus,
                    deviceFingerprint: cleanFp2,
                    startupGeoResolver: tester2,
                    startupGeoEndpoint: $"http://127.0.0.1:{origin.Port}/geo-us-nyc")
                {
                    ShowInTaskbar = false,
                    StartPosition = WinForms.FormStartPosition.Manual,
                    Location = new System.Drawing.Point(-32000, -32000)
                };

                try
                {
                    form2.Show();
                    var startSw = System.Diagnostics.Stopwatch.StartNew();
                    while (startSw.Elapsed < TimeSpan.FromSeconds(15))
                    {
                        if (form2.StandardTabCountForTests == 1 &&
                            form2.GetStandardTabCoreForTests(0) is not null &&
                            form2.GetStandardTabTitleForTests(0).Contains("Local diagnostics", StringComparison.OrdinalIgnoreCase))
                        {
                            break;
                        }
                        if (form2.LastTabInitializationExceptionForTests is { } initErr)
                            throw new InvalidOperationException($"US proxied MainForm tab init threw: {initErr}");
                        await Task.Delay(25);
                    }
                    await WaitForConditionAsync(
                        () => form2.StandardTabCountForTests == 1 &&
                              form2.GetStandardTabCoreForTests(0) is not null &&
                              form2.GetStandardTabTitleForTests(0).Contains("Local diagnostics", StringComparison.OrdinalIgnoreCase),
                        TimeSpan.FromSeconds(2),
                        $"US proxied MainForm startup (status={form2.StatusBarTextForTests}, proxy={form2.ProxyStatusBarLabelForTests})");
                    await form2.WaitForStartupProxyPreflightForTestsAsync().WaitAsync(TimeSpan.FromSeconds(10));

                    var autoPersistedQa = new QaRegionalSettingsStore(usSyncPath).Load();
                    check(autoPersistedQa.QaTimezoneId == "America/New_York" &&
                          autoPersistedQa.QaLocale == "en-US" &&
                          autoPersistedQa.QaAcceptLanguage == "en-US,en;q=0.9" &&
                          autoPersistedQa.QaLatitude is double nyLat && Math.Abs(nyLat - 40.7128) < 0.0001 &&
                          autoPersistedQa.QaLongitude is double nyLon && Math.Abs(nyLon - (-74.0060)) < 0.0001 &&
                          autoPersistedQa.QaAccuracyMeters == 5000.0 &&
                          form2.StatusBarTextForTests.Contains("America/New_York", StringComparison.Ordinal) &&
                          form2.ProxyStatusBarLabelForTests.Contains("America/New_York", StringComparison.Ordinal),
                        $"startup proxy geo-sync automatically detects stale Europe/Belgrade vs US proxy exit, persists America/New_York + en-US + (40.7128, -74.0060 ±5000m), and surfaces synced region in MainForm status bar ({form2.StatusBarTextForTests})");

                    var core2 = form2.GetStandardTabCoreForTests(0)!;

                    // Verify proxied public origin navigation first, then [SecureContext] loopback navigation for navigator.geolocation.
                    check(await SubmitAddressAndWaitAsync(form2, core2, $"http://us-city.qa.invalid:{origin.Port}/echo-page", TimeSpan.FromSeconds(12)),
                        "proxied navigation to us-city.qa.invalid succeeds after automatic startup geo-sync");
                    var proxiedTz = await EvalStringAsync(core2, "Intl.DateTimeFormat().resolvedOptions().timeZone");
                    check(proxiedTz == "America/New_York",
                        "first proxied page navigation immediately observes auto-synced America/New_York timezone");

                    gateway2.SwitchToDirect();
                    form2.TriggerShortcutForTests(WinForms.Keys.Control | WinForms.Keys.T);
                    await WaitForConditionAsync(
                        () => form2.StandardTabCountForTests == 2 &&
                              form2.GetStandardTabCoreForTests(1) is not null &&
                              form2.GetStandardTabTitleForTests(1).Contains("Local diagnostics", StringComparison.OrdinalIgnoreCase),
                        TimeSpan.FromSeconds(12),
                        "second tab initialization with auto-synced US Regional QA");

                    var core2Geo = form2.GetStandardTabCoreForTests(1)!;
                    core2Geo.PermissionRequested += (_, e) =>
                    {
                        if (e.PermissionKind == CoreWebView2PermissionKind.Geolocation)
                        {
                            e.State = CoreWebView2PermissionState.Allow;
                            e.SavesInProfile = false;
                            e.Handled = true;
                        }
                    };
                    check(await SubmitAddressAndWaitAsync(form2, core2Geo, $"http://127.0.0.1:{origin.Port}/echo-page", TimeSpan.FromSeconds(12)),
                        "top-level user navigation to loopback [SecureContext] test origin succeeds for geolocation verification");

                    var nyPageObs = await EvalAsyncScriptAsync(core2Geo, """
                        (async () => {
                            const net = await fetch('/headers-echo').then(r => r.json());
                            const geo = await new Promise((resolve, reject) => {
                                navigator.geolocation.getCurrentPosition(
                                    p => resolve({ lat: p.coords.latitude, lon: p.coords.longitude, acc: p.coords.accuracy }),
                                    err => reject(new Error(err.message)),
                                    { timeout: 5000 }
                                );
                            });
                            return {
                                tz: Intl.DateTimeFormat().resolvedOptions().timeZone,
                                janOffset: new Date('2026-01-15T12:00:00Z').getTimezoneOffset(),
                                julOffset: new Date('2026-07-15T12:00:00Z').getTimezoneOffset(),
                                lang: navigator.language,
                                acceptLang: net.acceptLanguage,
                                lat: geo.lat,
                                lon: geo.lon,
                                acc: geo.acc
                            };
                        })()
                        """);

                    check(nyPageObs.GetProperty("tz").GetString() == "America/New_York" &&
                          nyPageObs.GetProperty("janOffset").GetInt32() == 300 &&
                          nyPageObs.GetProperty("julOffset").GetInt32() == 240 &&
                          string.Equals(nyPageObs.GetProperty("lang").GetString(), "en-US", StringComparison.OrdinalIgnoreCase) &&
                          (nyPageObs.GetProperty("acceptLang").GetString() ?? "").StartsWith("en-US,en;q=0.9", StringComparison.OrdinalIgnoreCase) &&
                          Math.Abs(nyPageObs.GetProperty("lat").GetDouble() - 40.7128) < 0.0001 &&
                          Math.Abs(nyPageObs.GetProperty("lon").GetDouble() - (-74.0060)) < 0.0001 &&
                          Math.Abs(nyPageObs.GetProperty("acc").GetDouble() - 5000.0) < 0.1,
                        "Emulation.setGeolocationOverride aligns navigator.geolocation (40.7128, -74.0060, accuracy 5000m), Intl timezone (America/New_York), Date.getTimezoneOffset() (300/240), and navigator.language (en-US) with US proxy exit");
                }
                finally
                {
                    await CloseMainFormCleanlyAsync(form2);
                }
            }

            // 3. Pre-Flight Proxy Guard on HTTP 407 authentication failure:
            //    Verify MainForm immediately fail-closes LoopbackProxyGateway, blocks leaks, and surfaces HTTP 407 warning in status bar.
            var badAuthProfile = profileRepo.Create("preflight-407-guard");
            var badAuthPath = BrowserPolicy.ProfilePath(profilesRoot, badAuthProfile.Slug);
            var savedBadProxy = proxyEditor.Save(
                badAuthProfile,
                new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", auth407Proxy.Port, true, Guid.NewGuid(), "Bad Auth Proxy", true),
                0,
                new ProxyCredentials("wrong-user", "wrong-pass")).Configuration;

            await using (var gateway3 = LoopbackProxyGateway.StartStandardProfile())
            {
                var initial407Status = await gateway3.ApplyProfileProxyAsync(savedBadProxy, badAuthProfile.Id, vault);
                using var lease3 = new ProfileLease(badAuthPath);
                var wvFolder3 = WebView2StandardProfile.PrepareUserDataFolder(profilesRoot, badAuthProfile.Slug, lease3);
                var tester3 = new ProxyTransportTester(TimeSpan.FromSeconds(5));

                var form3 = new MainForm(
                    profile: badAuthProfile.Slug,
                    profilePath: badAuthPath,
                    webView2UserDataFolder: wvFolder3,
                    lease: lease3,
                    webView2RuntimeVersion: liveVer,
                    compatibilityPreset: true,
                    developerGateway: gateway3,
                    profilesRoot: profilesRoot,
                    initialProxyStatus: initial407Status,
                    startupGeoResolver: tester3,
                    startupGeoEndpoint: $"http://127.0.0.1:{origin.Port}/geo-us-nyc")
                {
                    ShowInTaskbar = false,
                    StartPosition = WinForms.FormStartPosition.Manual,
                    Location = new System.Drawing.Point(-32000, -32000)
                };

                try
                {
                    var hitsBefore407 = origin.RequestCount;
                    form3.Show();
                    await WaitForConditionAsync(
                        () => form3.StandardTabCountForTests == 1 && form3.GetStandardTabCoreForTests(0) is not null,
                        TimeSpan.FromSeconds(15),
                        "407-guarded MainForm startup");
                    await form3.WaitForStartupProxyPreflightForTestsAsync().WaitAsync(TimeSpan.FromSeconds(10));
                    await WaitForConditionAsync(
                        () => form3.CurrentStandardProxyStatusForTests.IsFailClosed &&
                              form3.StatusBarTextForTests.Contains("407", StringComparison.Ordinal),
                        TimeSpan.FromSeconds(8),
                        "HTTP 407 fail-closed status bar warning");

                    check(form3.CurrentStandardProxyStatusForTests.IsFailClosed &&
                          gateway3.CurrentMode == GatewayRoutingMode.FailClosed &&
                          form3.StatusBarTextForTests.Contains("407", StringComparison.Ordinal) &&
                          form3.ProxyStatusBarLabelForTests.Contains("fail-closed", StringComparison.OrdinalIgnoreCase) &&
                          origin.RequestCount == hitsBefore407,
                        $"startup pre-flight proxy guard catches HTTP 407 authentication failure, enters fail-closed mode with zero leaked origin requests, and surfaces warning in status bar ({form3.StatusBarTextForTests})");
                }
                finally
                {
                    await CloseMainFormCleanlyAsync(form3);
                }
            }
        }
        finally
        {
            await DeleteTempDirSafeAsync(profilesRoot);
        }
    }

    private static async Task RunSurveyRouterStabilityAndRecoveryTestsAsync(Action<bool, string> check)
    {
        using var routerOrigin = new ProbeHttpServer();
        using var vendorOrigin = new ProbeHttpServer();
        using var multiSocks = new MultiHostSocks5hServer(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["ups.surveyrouter.invalid"] = routerOrigin.Port,
            ["fraud-check.vendor.invalid"] = vendorOrigin.Port
        });

        var liveVer = WebView2RegionalQa.TryGetAvailableBrowserVersion() ?? "Evergreen";
        var profilesRoot = CreateTempDir("aegis-wv2-survey-router-");
        var routerQa = new QaRegionalSettings
        {
            QaTimezoneId = "America/New_York",
            QaLocale = "en-US",
            QaAcceptLanguage = "en-US,en;q=0.9"
        };

        try
        {
            var profileRepo = new ProfileRepository(profilesRoot);

            foreach (var mode in new[] { FingerprintIsolationMode.CdpOnlyClean, FingerprintIsolationMode.FullDeterministic })
            {
                var slug = mode == FingerprintIsolationMode.CdpOnlyClean ? "router-clean" : "router-full";
                var prof = profileRepo.Create(slug);
                var profPath = BrowserPolicy.ProfilePath(profilesRoot, prof.Slug);
                new QaRegionalSettingsStore(profPath).Save(routerQa);
                var fp = profileRepo.SetDeviceFingerprintMode(prof, mode);

                await using var gateway = LoopbackProxyGateway.StartStandardProfile();
                gateway.SwitchToUpstream(ProxyProtocol.Socks5, multiSocks.Endpoint);

                using var lease = new ProfileLease(profPath);
                var wvFolder = WebView2StandardProfile.PrepareUserDataFolder(profilesRoot, prof.Slug, lease);
                var form = new MainForm(
                    profile: prof.Slug,
                    profilePath: profPath,
                    webView2UserDataFolder: wvFolder,
                    lease: lease,
                    webView2RuntimeVersion: liveVer,
                    compatibilityPreset: true,
                    developerGateway: gateway,
                    qaSettings: routerQa,
                    profilesRoot: profilesRoot,
                    developerCliOverride: true,
                    deviceFingerprint: fp)
                {
                    ShowInTaskbar = false,
                    StartPosition = WinForms.FormStartPosition.Manual,
                    Location = new System.Drawing.Point(-32000, -32000)
                };

                try
                {
                    form.Show();
                    await WaitForConditionAsync(
                        () => form.StandardTabCountForTests == 1 &&
                              form.GetStandardTabCoreForTests(0) is not null &&
                              form.GetStandardTabTitleForTests(0).Contains("Local diagnostics", StringComparison.OrdinalIgnoreCase) &&
                              form.StatusBarTextForTests.StartsWith("Ready", StringComparison.Ordinal),
                        TimeSpan.FromSeconds(15),
                        $"MainForm startup for {mode}");

                    var core = form.GetStandardTabCoreForTests(0)!;
                    var routerUrl = $"http://ups.surveyrouter.invalid:{routerOrigin.Port}/survey-router?vendorPort={vendorOrigin.Port}&sid=42&token=secret-router-tok";
                    check(form.SubmitAddress(routerUrl), $"MainForm accepts survey router URL submission in {mode} mode");

                    await WaitForConditionAsync(
                        () => form.GetStandardTabTitleForTests(0) == "UPS Survey Router Ready",
                        TimeSpan.FromSeconds(15),
                        $"cross-site OOPIF + sandboxed iframe postMessage handshake in {mode} mode (status={form.StatusBarTextForTests}, diag={form.DiagnosticsLoggerForTests.ReadLogText().Replace('\r', ' ').Replace('\n', '|')})");

                    check(form.GetStandardTabTitleForTests(0) == "UPS Survey Router Ready",
                        $"survey router page with cross-site OOPIF and sandbox=\"allow-scripts\" iframe loads cleanly in {mode} mode");

                    check(ReferenceEquals(form.GetStandardTabCoreForTests(0), core) && form.StandardTabCountForTests == 1,
                        $"cross-site OOPIF attachment in {mode} mode never disposes WebView2 or disconnects DevTools");

                    var frameReport = await EvalAsyncScriptAsync(core, "window.__routerReport");
                    var oopifData = frameReport.GetProperty("oopif");
                    var sandboxData = frameReport.GetProperty("sandbox");
                    var srcdocData = frameReport.GetProperty("srcdoc");
                    check(frameReport.GetProperty("topWebviewType").GetString() == "undefined" &&
                          frameReport.GetProperty("frozenClean").GetBoolean() &&
                          oopifData.GetProperty("webviewType").GetString() == "undefined" &&
                          oopifData.GetProperty("tz").GetString() == "America/New_York" &&
                          oopifData.GetProperty("pingReceived").GetBoolean() &&
                          sandboxData.GetProperty("webviewType").GetString() == "undefined" &&
                          sandboxData.GetProperty("origin").GetString() == "null" &&
                          sandboxData.GetProperty("pingReceived").GetBoolean() &&
                          srcdocData.GetProperty("webviewType").GetString() == "undefined",
                        $"top-level page, cross-site OOPIF, opaque-origin sandbox=\"allow-scripts\" iframe, and srcdoc frame all hide window.chrome.webview without strict-mode or SecurityError failures ({mode})");

                    if (mode == FingerprintIsolationMode.FullDeterministic)
                    {
                        // 1. Guard WindowCloseRequested on main tab: open a fresh user main tab directly at routerUrl (history.length == 1,
                        //    where Chromium fires CoreWebView2.WindowCloseRequested on window.close()!) and verify script window.close()
                        //    cannot dispose WebView2 or close the user's main tab.
                        form.DuplicateStandardTab(form.TabStripForTests.TabPages[0]);
                        await WaitForConditionAsync(
                            () => form.StandardTabCountForTests == 2 &&
                                  form.GetStandardTabCoreForTests(1) is not null &&
                                  form.GetStandardTabTitleForTests(1) == "UPS Survey Router Ready",
                            TimeSpan.FromSeconds(15),
                            "direct-entry main survey tab (history.length == 1) ready");

                        var directMainCore = form.GetStandardTabCoreForTests(1)!;
                        await EvalUserGestureAsync(directMainCore, "window.close(); true;");
                        await WaitForConditionAsync(
                            () => form.StatusBarTextForTests.Contains("Blocked script window.close() on main tab", StringComparison.Ordinal),
                            TimeSpan.FromSeconds(8),
                            "main-tab window.close() status bar warning");

                        var aliveAfterClose = await EvalStringAsync(directMainCore, "document.getElementById('router-state').innerText");
                        var logAfterClose = form.DiagnosticsLoggerForTests.ReadLogText();
                        var expectedSanitizedUrl = $"http://ups.surveyrouter.invalid:{routerOrigin.Port}/survey-router?vendorPort={vendorOrigin.Port}&sid=42&token=[REDACTED]";
                        check(form.StandardTabCountForTests == 2 &&
                              ReferenceEquals(form.GetStandardTabCoreForTests(1), directMainCore) &&
                              aliveAfterClose == "router-active" &&
                              File.Exists(form.DiagnosticsLogPathForTests) &&
                              logAfterClose.Contains($"[WindowCloseBlocked] tab=main-tab url={expectedSanitizedUrl}", StringComparison.Ordinal) &&
                              !logAfterClose.Contains("secret-router-tok", StringComparison.Ordinal),
                            "survey script calling window.close() on a main tab leaves WebView2 live and interactive, warns in status bar, and logs sanitized entry to webview2-diagnostics.log");

                        // 2. Real renderer crash via CDP Page.crash -> ProcessFailed (RenderProcessExited) logging, warning, and automatic recovery!
                        // Close Tab 0 first so only Tab 1 is open (avoiding two same-site tabs sharing a single renderer process).
                        form.CloseOtherStandardTabs(form.TabStripForTests.TabPages[1]);
                        check(form.StandardTabCountForTests == 1, "isolated single active main tab before live Page.crash test");

                        var crashRecoveryNavDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        void OnCrashRecoveryCompleted(object? s, CoreWebView2NavigationCompletedEventArgs e)
                        {
                            if (!e.IsSuccess) return;
                            directMainCore.NavigationCompleted -= OnCrashRecoveryCompleted;
                            crashRecoveryNavDone.TrySetResult(true);
                        }
                        directMainCore.NavigationCompleted += OnCrashRecoveryCompleted;

                        try
                        {
                            _ = directMainCore.CallDevToolsProtocolMethodAsync("Page.crash", "{}");
                        }
                        catch
                        {
                        }

                        await WaitForConditionAsync(
                            () => form.DiagnosticsLoggerForTests.ReadLogText().Contains("kind=RenderProcessExited", StringComparison.Ordinal),
                            TimeSpan.FromSeconds(12),
                            "CoreWebView2.ProcessFailed RenderProcessExited logged");

                        await WaitForConditionAsync(
                            () => form.StatusBarTextForTests.Contains("RenderProcessExited", StringComparison.Ordinal),
                            TimeSpan.FromSeconds(12),
                            "ProcessFailed status bar warning surfaced");

                        await crashRecoveryNavDone.Task.WaitAsync(TimeSpan.FromSeconds(15));
                        await WaitForConditionAsync(
                            () => form.GetStandardTabCoreForTests(0) is not null &&
                                  form.GetStandardTabTitleForTests(0) == "UPS Survey Router Ready",
                            TimeSpan.FromSeconds(12),
                            "automatic tab recovery handshake after RenderProcessExited");

                        var recoveredCore = form.GetStandardTabCoreForTests(0)!;
                        var domAfterCrashRecovery = await EvalStringAsync(recoveredCore, "document.getElementById('router-state').innerText")
                            .WaitAsync(TimeSpan.FromSeconds(10));
                        var logAfterCrash = form.DiagnosticsLoggerForTests.ReadLogText();
                        check(domAfterCrashRecovery == "router-active" &&
                              form.StatusBarTextForTests.Contains("RenderProcessExited", StringComparison.Ordinal) &&
                              logAfterCrash.Contains("[ProcessFailed] kind=RenderProcessExited", StringComparison.Ordinal) &&
                              logAfterCrash.Contains("reason=", StringComparison.Ordinal) &&
                              logAfterCrash.Contains("exitCode=", StringComparison.Ordinal) &&
                              logAfterCrash.Contains($"url={expectedSanitizedUrl}", StringComparison.Ordinal) &&
                              logAfterCrash.Contains("recovery=AutoReload", StringComparison.Ordinal),
                            "CoreWebView2.ProcessFailed (RenderProcessExited) logs kind/reason/exitCode/URL to webview2-diagnostics.log, surfaces status bar warning, and recovers the tab without leaving a white canvas");

                        // 3. RenderProcessUnresponsive handling -> logs kind/reason/exitCode/URL, warns in status bar, and triggers clean recovery
                        //    (escalating on 2nd failure within 20s to RecreateControlAndRecoverAsync with a fresh WebView2 control!).
                        check(form.SimulateProcessFailedForTests(
                                0,
                                CoreWebView2ProcessFailedKind.RenderProcessUnresponsive,
                                CoreWebView2ProcessFailedReason.Unresponsive,
                                -1,
                                "Renderer"),
                            "SimulateProcessFailedForTests dispatches RenderProcessUnresponsive to active tab");

                        await WaitForConditionAsync(
                            () => form.DiagnosticsLoggerForTests.ReadLogText().Contains("kind=RenderProcessUnresponsive reason=Unresponsive exitCode=-1", StringComparison.Ordinal) &&
                                  form.StatusBarTextForTests.Contains("RenderProcessUnresponsive", StringComparison.Ordinal),
                            TimeSpan.FromSeconds(12),
                            "RenderProcessUnresponsive logged and warned in status bar");

                        await WaitForConditionAsync(
                            () => form.GetStandardTabCoreForTests(0) is { } freshCore &&
                                  !ReferenceEquals(freshCore, recoveredCore) &&
                                  form.GetStandardTabTitleForTests(0) == "UPS Survey Router Ready",
                            TimeSpan.FromSeconds(15),
                            "clean recovery after RenderProcessUnresponsive");

                        var domAfterUnresponsive = await EvalStringAsync(form.GetStandardTabCoreForTests(0)!, "document.getElementById('router-state').innerText")
                            .WaitAsync(TimeSpan.FromSeconds(10));
                        check(domAfterUnresponsive == "router-active",
                            "RenderProcessUnresponsive recovers cleanly back to an interactive document instead of a dead white canvas");
                    }
                }
                finally
                {
                    await CloseMainFormCleanlyAsync(form);
                }
            }
        }
        finally
        {
            await DeleteTempDirSafeAsync(profilesRoot);
        }
    }

    private static async Task RunSessionHygieneIpDriftAndProfileCloneTestsAsync(Action<bool, string> check)
    {
        using var origin = new ProbeHttpServer();
        using var transientProxy = new ScriptableHttpProxyServer(origin.Port);
        var liveVer = WebView2RegionalQa.TryGetAvailableBrowserVersion() ?? "Evergreen";
        var profilesRoot = CreateTempDir("aegis-wv2-session-hygiene-");

        try
        {
            var profileRepo = new ProfileRepository(profilesRoot);
            var proxyRepo = new ProxyRepository(profilesRoot);
            var vault = new ProxyCredentialVault(profilesRoot);
            var proxyEditor = new ProxyConfigurationEditor(profilesRoot, proxyRepo, vault);

            // 1. Default-profile subtle proxy hint in ProxySettingsForm + non-default clean hiding:
            var defaultPath = BrowserPolicy.ProfilePath(profilesRoot, "default");
            Directory.CreateDirectory(defaultPath);
            ProfileDefinition defaultDef;
            using (var defaultLease = new ProfileLease(defaultPath))
            {
                defaultDef = profileRepo.GetOrMigrate("default", defaultLease);
            }
            var dedicatedDef = profileRepo.Create("dedicated-survey");

            using (var defaultProxyDialog = new ProxySettingsForm(proxyEditor, defaultDef, null, _ => false))
            using (var dedicatedProxyDialog = new ProxySettingsForm(proxyEditor, dedicatedDef, null, _ => false))
            {
                defaultProxyDialog.ShowInTaskbar = false;
                defaultProxyDialog.StartPosition = WinForms.FormStartPosition.Manual;
                defaultProxyDialog.Location = new System.Drawing.Point(-32000, -32000);
                defaultProxyDialog.Show();

                dedicatedProxyDialog.ShowInTaskbar = false;
                dedicatedProxyDialog.StartPosition = WinForms.FormStartPosition.Manual;
                dedicatedProxyDialog.Location = new System.Drawing.Point(-32000, -32000);
                dedicatedProxyDialog.Show();

                var defHint = defaultProxyDialog.Controls.Find("DefaultProfileProxyHint", true).OfType<WinForms.Label>().Single();
                var defProto = defaultProxyDialog.Controls.Find("ProxyProtocol", true).OfType<WinForms.ComboBox>().Single();
                var dedHint = dedicatedProxyDialog.Controls.Find("DefaultProfileProxyHint", true).OfType<WinForms.Label>().Single();
                var dedProto = dedicatedProxyDialog.Controls.Find("ProxyProtocol", true).OfType<WinForms.ComboBox>().Single();

                check(!defHint.Visible, "DefaultProfileProxyHint stays hidden when default profile uses No proxy (direct)");
                defProto.SelectedIndex = (int)ProxyProtocol.Http;
                dedProto.SelectedIndex = (int)ProxyProtocol.Http;
                check(defHint.Visible &&
                      defHint.Text.Contains("default", StringComparison.OrdinalIgnoreCase) &&
                      defHint.Text.Contains("cookie", StringComparison.OrdinalIgnoreCase) &&
                      !dedHint.Visible,
                    "ProxySettingsForm shows a subtle non-blocking cookie-isolation hint when configuring a proxy on 'default' and hides it on dedicated profiles");
            }

            var savedDefaultProxy = proxyEditor.Save(
                defaultDef,
                new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", transientProxy.Endpoint.Port, true, Guid.NewGuid(), "Default Proxy", true),
                0,
                new ProxyCredentials("def_user", "def_pass")).Configuration;
            using (var savedDefaultDialog = new ProxySettingsForm(
                proxyEditor,
                defaultDef,
                savedDefaultProxy,
                _ => false,
                credentialVault: vault))
            {
                savedDefaultDialog.ShowInTaskbar = false;
                savedDefaultDialog.StartPosition = WinForms.FormStartPosition.Manual;
                savedDefaultDialog.Location = new System.Drawing.Point(-32000, -32000);
                savedDefaultDialog.Show();

                var defBodyScroll = savedDefaultDialog.Controls.Find("ProxyBodyScroll", true).OfType<WinForms.Panel>().Single();
                var defBodyLayout = savedDefaultDialog.Controls.Find("ProxyMainLayout", true).OfType<WinForms.TableLayoutPanel>().Single();
                var defSavedHint = savedDefaultDialog.Controls.Find("DefaultProfileProxyHint", true).OfType<WinForms.Label>().Single();
                var defQuickPaste = savedDefaultDialog.Controls.Find("ProxyQuickPaste", true).OfType<WinForms.TextBox>().Single();
                var defHost = savedDefaultDialog.Controls.Find("ProxyHost", true).OfType<WinForms.TextBox>().Single();
                var defPort = savedDefaultDialog.Controls.Find("ProxyPort", true).OfType<WinForms.NumericUpDown>().Single();
                var defTestBtn = savedDefaultDialog.Controls.Find("TestSavedProxy", true).OfType<WinForms.Button>().Single();
                var defSyncBtn = savedDefaultDialog.Controls.Find("SyncRegionFromProxy", true).OfType<WinForms.Button>().Single();
                var defAdvToggle = savedDefaultDialog.Controls.Find("ToggleProxyAdvanced", true).OfType<WinForms.Button>().Single();
                var defAdvPanel = savedDefaultDialog.Controls.Find("ProxyAdvancedPanel", true).OfType<WinForms.TableLayoutPanel>().Single();

                static bool IsVisibleInScrollViewport(WinForms.Panel scroll, WinForms.Control target)
                {
                    if (!target.Visible || target.Parent is null) return false;
                    var screenRect = target.Parent.RectangleToScreen(target.Bounds);
                    var clientRect = scroll.RectangleToClient(screenRect);
                    return clientRect.Top >= 0 && clientRect.Bottom <= scroll.ClientSize.Height;
                }

                var bottomEmptySpace = defBodyScroll.ClientSize.Height - defBodyLayout.Bottom;
                var activeLeaf = savedDefaultDialog.ActiveControl;
                while (activeLeaf is WinForms.ContainerControl cc && cc.ActiveControl is not null)
                    activeLeaf = cc.ActiveControl;
                var qpVis = IsVisibleInScrollViewport(defBodyScroll, defQuickPaste);
                var hostVis = IsVisibleInScrollViewport(defBodyScroll, defHost);
                var portVis = IsVisibleInScrollViewport(defBodyScroll, defPort);
                var testVis = IsVisibleInScrollViewport(defBodyScroll, defTestBtn);
                var syncVis = IsVisibleInScrollViewport(defBodyScroll, defSyncBtn);
                check(defSavedHint.Visible &&
                      !defAdvPanel.Visible &&
                      defAdvToggle.Text == "Advanced \u25b8" &&
                      !defBodyScroll.VerticalScroll.Visible &&
                      defBodyScroll.AutoScrollPosition == System.Drawing.Point.Empty &&
                      defBodyScroll.DisplayRectangle.Y == defBodyScroll.Padding.Top &&
                      ReferenceEquals(activeLeaf, defQuickPaste) &&
                      bottomEmptySpace >= 0 &&
                      bottomEmptySpace <= defBodyScroll.Padding.Bottom + 12 &&
                      qpVis && hostVis && portVis && testVis && syncVis,
                    $"ProxySettingsForm on 'default' opens at top (AutoScrollPosition={defBodyScroll.AutoScrollPosition}, displayY={defBodyScroll.DisplayRectangle.Y}, bottomGap={bottomEmptySpace}px, vScroll={defBodyScroll.VerticalScroll.Visible}, active={activeLeaf?.Name}, hint={defSavedHint.Visible}, adv={!defAdvPanel.Visible}, vis=[{qpVis},{hostVis},{portVis},{testVis},{syncVis}], scrollH={defBodyScroll.ClientSize.Height}, layoutBottom={defBodyLayout.Bottom})");
            }

            // 2. Live MainForm:
            //    (a) Startup pre-flight records verified proxy exit IP & country (198.51.100.210, US).
            //    (b) "Verify Proxy / IP" in More ▾ detects mid-session proxy IP/country rotation (198.51.100.210 -> 203.0.113.77 DE),
            //        surfaces "Proxy IP changed: 198.51.100.210 → 203.0.113.77 (DE) — re-syncing region", and updates live WebView2 Regional QA.
            //    (c) Automatic >5-minute elapsed NewTab check detects rotation to 198.51.100.99 (GB) and re-syncs Europe/London live.
            //    (d) Transient upstream HTTP 502 error in status bar auto-clears once the next request succeeds.
            //    (e) One-click "Clear session data" (More ▾ & Ctrl+Shift+Delete) wipes cookies, LocalStorage, IndexedDB, CacheStorage, and disk cache
            //        while preserving bookmarks, proxy settings, and Regional QA.
            //    (f) ProfileManagerForm exposes "Clone as Fresh Profile" and clones an active proxied profile with zero old cookies/storage.
            var hygienePath = BrowserPolicy.ProfilePath(profilesRoot, dedicatedDef.Slug);
            new QaRegionalSettingsStore(hygienePath).Save(new QaRegionalSettings
            {
                QaTimezoneId = "America/New_York",
                QaLocale = "en-US",
                QaAcceptLanguage = "en-US,en;q=0.9",
                QaLatitude = 40.7128,
                QaLongitude = -74.0060,
                QaAccuracyMeters = 5000.0
            });
            var savedProxy = proxyEditor.Save(
                dedicatedDef,
                new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", transientProxy.Endpoint.Port, true, Guid.NewGuid(), "Rotating Exit", true),
                0,
                new ProxyCredentials("rot_user", "rot_pass")).Configuration;
            var cleanFp = profileRepo.SetDeviceFingerprintMode(dedicatedDef, FingerprintIsolationMode.CdpOnlyClean);

            var simulatedNow = DateTimeOffset.UtcNow;
            var rotatingGeo = new MutableGeoResolver(
                new ProxyGeoLocationResult(
                    ProxyProtocol.Http,
                    ProxyTransportOutcome.Connected,
                    simulatedNow,
                    TimeSpan.FromMilliseconds(15),
                    "198.51.100.210",
                    "US",
                    ProxyGeoMapper.BuildRegionalSettings("America/New_York", "US", "en-US", 40.7128, -74.0060, 5000.0),
                    "Connected"));

            await using (var gateway = LoopbackProxyGateway.StartStandardProfile())
            {
                var initialStatus = await gateway.ApplyProfileProxyAsync(savedProxy, dedicatedDef.Id, vault);
                using var lease = new ProfileLease(hygienePath);
                var wvFolder = WebView2StandardProfile.PrepareUserDataFolder(profilesRoot, dedicatedDef.Slug, lease);

                var form = new MainForm(
                    profile: dedicatedDef.Slug,
                    profilePath: hygienePath,
                    webView2UserDataFolder: wvFolder,
                    lease: lease,
                    webView2RuntimeVersion: liveVer,
                    compatibilityPreset: true,
                    developerGateway: gateway,
                    qaSettings: new QaRegionalSettingsStore(hygienePath).Load(),
                    profilesRoot: profilesRoot,
                    initialProxyStatus: initialStatus,
                    deviceFingerprint: cleanFp,
                    startupGeoResolver: rotatingGeo)
                {
                    ShowInTaskbar = false,
                    StartPosition = WinForms.FormStartPosition.Manual,
                    Location = new System.Drawing.Point(-32000, -32000),
                    UtcNowProviderForTests = () => simulatedNow,
                    HeaderEchoEndpointForTests = $"http://127.0.0.1:{origin.Port}/httpbin-headers",
                    ShowPreflightDialogModelessForTests = true
                };

                try
                {
                    form.Show();
                    await WaitForConditionAsync(
                        () => form.StandardTabCountForTests == 1 &&
                              form.GetStandardTabCoreForTests(0) is not null &&
                              form.GetStandardTabTitleForTests(0).Contains("Local diagnostics", StringComparison.OrdinalIgnoreCase),
                        TimeSpan.FromSeconds(15),
                        "session hygiene MainForm startup");
                    await form.WaitForStartupProxyPreflightForTestsAsync().WaitAsync(TimeSpan.FromSeconds(10));

                    check(form.BaselineProxyExitIpForTests == "198.51.100.210" &&
                          form.BaselineProxyCountryCodeForTests == "US",
                        "startup proxy pre-flight records baseline verified exit IP (198.51.100.210) and country (US)");

                    var moreMenu = form.MoreMenuForTests;
                    check(moreMenu is not null, "MainForm exposes More ▾ ContextMenuStrip");
                    var nonNullMenu = moreMenu ?? throw new InvalidOperationException("More menu missing.");
                    var verifyItem = nonNullMenu.Items.Find("VerifyProxyIp", false).FirstOrDefault();
                    var leakCheckItem = nonNullMenu.Items.Find("RunLeakLatencyCheck", false).FirstOrDefault();
                    var clearItem = nonNullMenu.Items.Find("ClearSessionData", false).FirstOrDefault();
                    check(verifyItem is not null &&
                          verifyItem.Text == "Verify Proxy / IP" &&
                          leakCheckItem is not null &&
                          leakCheckItem.Text == "Run Leak & Latency Check" &&
                          clearItem is not null &&
                          (clearItem.Text ?? "").Contains("Clear session data", StringComparison.Ordinal),
                        "More ▾ menu exposes 'Verify Proxy / IP', 'Run Leak & Latency Check', and 'Clear session data' actions");

                    var core0 = form.GetStandardTabCoreForTests(0)!;
                    form.SubmitAddress($"http://session-hygiene.qa.invalid:{origin.Port}/session-storage-fixture");
                    await WaitForConditionAsync(
                        () => form.GetStandardTabTitleForTests(0) == "Session Fixture Ready",
                        TimeSpan.FromSeconds(15),
                        "session fixture load through proxy");

                    // Verify More ▾ -> "Verify Proxy / IP" detects rotating proxy jump to Germany (203.0.113.77, DE) and re-syncs Europe/Berlin live!
                    rotatingGeo.CurrentResult = new ProxyGeoLocationResult(
                        ProxyProtocol.Http,
                        ProxyTransportOutcome.Connected,
                        simulatedNow.AddMinutes(1),
                        TimeSpan.FromMilliseconds(18),
                        "203.0.113.77",
                        "DE",
                        ProxyGeoMapper.BuildRegionalSettings("Europe/Berlin", "DE", "de-DE", 52.5200, 13.4050, 5000.0),
                        "Connected");

                    verifyItem!.PerformClick();
                    const string expectedDeWarning = "Proxy IP changed: 198.51.100.210 \u2192 203.0.113.77 (DE) \u2014 re-syncing region";
                    await WaitForConditionAsync(
                        () => form.StatusBarTextForTests.Contains(expectedDeWarning, StringComparison.Ordinal) &&
                              form.CurrentStandardQaSettingsForTests.QaTimezoneId == "Europe/Berlin",
                        TimeSpan.FromSeconds(10),
                        "Verify Proxy / IP drift warning & Europe/Berlin re-sync");

                    var liveTzAfterDeDrift = await EvalStringAsync(core0, "Intl.DateTimeFormat().resolvedOptions().timeZone")
                        .WaitAsync(TimeSpan.FromSeconds(10));
                    check(form.StatusBarTextForTests.Contains(expectedDeWarning, StringComparison.Ordinal) &&
                          liveTzAfterDeDrift == "Europe/Berlin" &&
                          new QaRegionalSettingsStore(hygienePath).Load().QaTimezoneId == "Europe/Berlin",
                        $"Verify Proxy / IP detects exit IP/country drift, shows '{expectedDeWarning}', and live-updates WebView2 timezone to Europe/Berlin");

                    // Verify automatic >5-minute elapsed check on opening a New Tab!
                    simulatedNow = simulatedNow.AddMinutes(6);
                    rotatingGeo.CurrentResult = new ProxyGeoLocationResult(
                        ProxyProtocol.Http,
                        ProxyTransportOutcome.Connected,
                        simulatedNow,
                        TimeSpan.FromMilliseconds(16),
                        "198.51.100.99",
                        "GB",
                        ProxyGeoMapper.BuildRegionalSettings("Europe/London", "GB", "en-GB", 51.5074, -0.1278, 5000.0),
                        "Connected");

                    form.TriggerShortcutForTests(WinForms.Keys.Control | WinForms.Keys.T);
                    const string expectedGbWarning = "Proxy IP changed: 203.0.113.77 \u2192 198.51.100.99 (GB) \u2014 re-syncing region";
                    await WaitForConditionAsync(
                        () => form.StandardTabCountForTests == 2 &&
                              form.GetStandardTabCoreForTests(1) is not null &&
                              form.GetStandardTabTitleForTests(1).Contains("Local diagnostics", StringComparison.OrdinalIgnoreCase) &&
                              form.StatusBarTextForTests.Contains(expectedGbWarning, StringComparison.Ordinal) &&
                              form.ProxyStatusBarLabelForTests.Contains("Europe/London", StringComparison.Ordinal) &&
                              form.CurrentStandardQaSettingsForTests.QaTimezoneId == "Europe/London",
                        TimeSpan.FromSeconds(12),
                        "automatic >5-minute New Tab proxy drift detection and clean Tab 1 initialization");
                    check(form.StatusBarTextForTests.Contains(expectedGbWarning, StringComparison.Ordinal) &&
                          form.ProxyStatusBarLabelForTests.Contains("Europe/London", StringComparison.Ordinal),
                        $"opening a new tab after >5 minutes automatically re-verifies proxy IP and re-syncs Regional QA on drift (status={form.StatusBarTextForTests}, proxy={form.ProxyStatusBarLabelForTests})");

                    // Regression check: open another new tab after >5 minutes while background proxy check hangs (15s > 5s timeout)
                    // AND immediately submit a URL while CoreWebView2 is still initializing (CoreWebView2 == null).
                    // Verify background check runs off UI thread, never blocks EnsureCoreWebView2Async/Navigate, honors 5s timeout,
                    // and never fail-closes the active proxy!
                    var uiThreadId = Environment.CurrentManagedThreadId;
                    simulatedNow = simulatedNow.AddMinutes(6);
                    rotatingGeo.ResetCallTracking();
                    rotatingGeo.ArtificialDelay = TimeSpan.FromSeconds(15);
                    try
                    {
                        var navSw = System.Diagnostics.Stopwatch.StartNew();
                        form.TriggerShortcutForTests(WinForms.Keys.Control | WinForms.Keys.T);
                        check(form.StandardTabCountForTests == 3 &&
                              form.SubmitAddress($"http://session-hygiene.qa.invalid:{origin.Port}/session-storage-fixture"),
                            "immediate URL submission on brand-new uninitialized tab queues cleanly while background >5-min proxy check starts");

                        await WaitForConditionAsync(
                            () => form.GetStandardTabCoreForTests(2) is not null &&
                                  form.GetStandardTabTitleForTests(2) == "Session Fixture Ready",
                            TimeSpan.FromSeconds(4.5),
                            "new-tab initialization and queued URL navigation without waiting on slow background proxy verification");
                        navSw.Stop();

                        var tab2Core = form.GetStandardTabCoreForTests(2)!;
                        var tab2Tz = await EvalStringAsync(tab2Core, "Intl.DateTimeFormat().resolvedOptions().timeZone")
                            .WaitAsync(TimeSpan.FromSeconds(5));

                        await WaitForConditionAsync(
                            () => rotatingGeo.CallCount >= 1 && rotatingGeo.LastCallWasCanceled,
                            TimeSpan.FromSeconds(8),
                            "5s timeout cancellation on slow background >5-min proxy check");

                        check(tab2Tz == "Europe/London" &&
                              rotatingGeo.LastResolverThreadId != uiThreadId &&
                              rotatingGeo.LastCallWasCanceled &&
                              !form.CurrentStandardProxyStatusForTests.IsFailClosed &&
                              gateway.CurrentMode == GatewayRoutingMode.Upstream,
                            $"new-tab queued navigation completes in {navSw.ElapsedMilliseconds}ms with Europe/London timezone while slow background proxy check runs off UI thread (thread={rotatingGeo.LastResolverThreadId} vs ui={uiThreadId}), times out cleanly at ~5s, and keeps proxy active");
                    }
                    finally
                    {
                        rotatingGeo.ArtificialDelay = TimeSpan.Zero;
                    }

                    // Close Tab 2 and Tab 1 so Tab 0 (session-storage-fixture) is active again.
                    form.TriggerShortcutForTests(WinForms.Keys.Control | WinForms.Keys.W);
                    await WaitForConditionAsync(() => form.StandardTabCountForTests == 2, TimeSpan.FromSeconds(5), "close tab 2");
                    form.TriggerShortcutForTests(WinForms.Keys.Control | WinForms.Keys.W);
                    await WaitForConditionAsync(() => form.StandardTabCountForTests == 1, TimeSpan.FromSeconds(5), "close tab 1");

                    // Transient upstream HTTP 502 error in status bar auto-clears when a subsequent request succeeds!
                    transientProxy.FailNextCount = 1;
                    form.SubmitAddress($"http://session-hygiene.qa.invalid:{origin.Port}/echo-page");
                    await WaitForConditionAsync(
                        () => form.ProxyStatusBarLabelForTests.Contains("502", StringComparison.Ordinal) &&
                              form.StatusBarTextForTests.Contains("502", StringComparison.Ordinal),
                        TimeSpan.FromSeconds(10),
                        "transient HTTP 502 surfaced in proxy and main status bar");

                    form.SubmitAddress($"http://session-hygiene.qa.invalid:{origin.Port}/session-storage-fixture");
                    await WaitForConditionAsync(
                        () => form.GetStandardTabTitleForTests(0) == "Session Fixture Ready" &&
                              !form.ProxyStatusBarLabelForTests.Contains("upstream error", StringComparison.OrdinalIgnoreCase) &&
                              !form.ProxyStatusBarLabelForTests.Contains("502", StringComparison.Ordinal) &&
                              !form.StatusBarTextForTests.Contains("Proxy error (", StringComparison.Ordinal),
                        TimeSpan.FromSeconds(12),
                        "transient HTTP 502 auto-clear on subsequent successful request");
                    check(!form.ProxyStatusBarLabelForTests.Contains("502", StringComparison.Ordinal) &&
                          !form.StatusBarTextForTests.Contains("502", StringComparison.Ordinal),
                        "transient upstream HTTP 502 proxy error in status bar automatically clears back to normal proxy status once a subsequent request succeeds");

                    // Deep anti-fraud stealth + Accept-Language subresource/fetch/XHR alignment + CDP Runtime.disable trap check +
                    // Built-in "Run Leak & Latency Check" (clean PASS + transparent Via/X-Forwarded-For proxy FAIL):
                    var stealthObs = await EvalAsyncScriptAsync(core0, """
                        (async () => {
                            let cdpConsoleTrapTriggered = false;
                            const probeObj = {};
                            Object.defineProperty(probeObj, 'cdpProbe', {
                                get() { cdpConsoleTrapTriggered = true; return 'trapped'; }
                            });
                            console.debug(probeObj);

                            const fetchHeaders = (await fetch('/httpbin-headers').then(r => r.json())).headers || {};
                            const xhrHeaders = await new Promise((resolve, reject) => {
                                const x = new XMLHttpRequest();
                                x.open('GET', '/httpbin-headers');
                                x.onload = () => {
                                    try { resolve(JSON.parse(x.responseText).headers || {}); }
                                    catch (e) { reject(e); }
                                };
                                x.onerror = () => reject(new Error('xhr-failed'));
                                x.send();
                            });
                            await new Promise((resolve, reject) => {
                                const s = document.createElement('script');
                                s.src = '/script-lang-echo.js?t=' + Date.now();
                                s.onload = resolve;
                                s.onerror = () => reject(new Error('script-failed'));
                                document.head.appendChild(s);
                            });

                            return {
                                webdriver: navigator.webdriver,
                                webviewType: typeof (window.chrome && window.chrome.webview),
                                cdpConsoleTrapTriggered,
                                navLang: navigator.language,
                                navLangs: Array.from(navigator.languages || []).join(','),
                                intlTz: Intl.DateTimeFormat().resolvedOptions().timeZone,
                                fetchAcceptLang: fetchHeaders['Accept-Language'] || '',
                                xhrAcceptLang: xhrHeaders['Accept-Language'] || '',
                                scriptAcceptLang: window.__lastScriptAcceptLang || '',
                                fetchVia: fetchHeaders['Via'] || '',
                                fetchXff: fetchHeaders['X-Forwarded-For'] || '',
                                fetchProxyConn: fetchHeaders['Proxy-Connection'] || ''
                            };
                        })()
                        """);

                    check(stealthObs.GetProperty("webdriver").ValueKind == JsonValueKind.False &&
                          stealthObs.GetProperty("webviewType").GetString() == "undefined" &&
                          !stealthObs.GetProperty("cdpConsoleTrapTriggered").GetBoolean() &&
                          stealthObs.GetProperty("intlTz").GetString() == "Europe/London" &&
                          string.Equals(stealthObs.GetProperty("navLang").GetString(), "en-GB", StringComparison.OrdinalIgnoreCase) &&
                          (stealthObs.GetProperty("fetchAcceptLang").GetString() ?? "").StartsWith("en-GB", StringComparison.OrdinalIgnoreCase) &&
                          (stealthObs.GetProperty("xhrAcceptLang").GetString() ?? "").StartsWith("en-GB", StringComparison.OrdinalIgnoreCase) &&
                          (stealthObs.GetProperty("scriptAcceptLang").GetString() ?? "").StartsWith("en-GB", StringComparison.OrdinalIgnoreCase) &&
                          string.IsNullOrEmpty(stealthObs.GetProperty("fetchVia").GetString()) &&
                          string.IsNullOrEmpty(stealthObs.GetProperty("fetchXff").GetString()) &&
                          string.IsNullOrEmpty(stealthObs.GetProperty("fetchProxyConn").GetString()),
                        "anti-fraud audit verifies navigator.webdriver === false, Runtime.disable prevents console getter traps, LoopbackProxyGateway leaks zero proxy headers, and subresource/fetch/XHR Accept-Language strictly matches Europe/London (en-GB)");

                    // Trigger More ▾ -> "Run Leak & Latency Check" on clean proxy -> PASS badge + dialog:
                    leakCheckItem!.PerformClick();
                    await WaitForConditionAsync(
                        () => form.LastPreflightReportForTests is { OverallSeverity: PreflightCheckSeverity.Pass } &&
                              form.PreflightDialogForTests is not null &&
                              form.PreflightStatusBadgeTextForTests.Contains("Pre-flight: PASS", StringComparison.Ordinal),
                        TimeSpan.FromSeconds(10),
                        "Run Leak & Latency Check clean PASS");

                    var preflightDialog = form.PreflightDialogForTests!;
                    var findingsBox = preflightDialog.Controls.Find("PreflightFindingsText", true).OfType<WinForms.TextBox>().Single();
                    check(form.LastPreflightReportForTests!.OverallSeverity == PreflightCheckSeverity.Pass &&
                          findingsBox.Text.Contains("PASS: Outbound headers clean", StringComparison.Ordinal) &&
                          findingsBox.Text.Contains("Europe/London", StringComparison.Ordinal),
                        $"Run Leak & Latency Check probes active proxy off UI thread, displays clean PASS dialog, and updates status-bar badge ({form.PreflightStatusBadgeTextForTests})");

                    // Simulate a transparent/leaking upstream proxy injecting Via + X-Forwarded-For and click Re-run Check!
                    transientProxy.InjectTransparentLeakHeaders = true;
                    try
                    {
                        var rerunBtn = preflightDialog.Controls.Find("RerunPreflightCheck", true).OfType<WinForms.Button>().Single();
                        rerunBtn.PerformClick();
                        await WaitForConditionAsync(
                            () => form.LastPreflightReportForTests is { OverallSeverity: PreflightCheckSeverity.Fail } &&
                                  findingsBox.Text.Contains("FAIL: Upstream proxy exposes Via/X-Forwarded-For", StringComparison.Ordinal) &&
                                  form.PreflightStatusBadgeTextForTests.Contains("Pre-flight: FAIL", StringComparison.Ordinal),
                            TimeSpan.FromSeconds(10),
                            "Re-run Leak & Latency Check transparent proxy FAIL detection");
                        check(findingsBox.Text.Contains("FAIL: Upstream proxy exposes Via/X-Forwarded-For", StringComparison.Ordinal) &&
                              form.PreflightStatusBadgeTextForTests.Contains("Pre-flight: FAIL", StringComparison.Ordinal),
                            "Run Leak & Latency Check flags transparent upstream proxy headers with 'FAIL: Upstream proxy exposes Via/X-Forwarded-For' in dialog and status-bar badge");
                    }
                    finally
                    {
                        transientProxy.InjectTransparentLeakHeaders = false;
                        preflightDialog.Close();
                    }

                    // Populate loopback [SecureContext] CacheStorage + IndexedDB + LocalStorage + Cookies + HTTP cache + Bookmark,
                    // then trigger Ctrl+Shift+Delete (VK_DELETE = 0x2E) to test Clear session data!
                    gateway.SwitchToDirect();
                    form.SubmitAddress($"http://127.0.0.1:{origin.Port}/session-storage-fixture?seed=1");
                    await WaitForConditionAsync(
                        () => form.GetStandardTabTitleForTests(0) == "Session Fixture Seeded",
                        TimeSpan.FromSeconds(12),
                        "loopback session storage seed");

                    check(form.ToggleCurrentBookmark(), "bookmark added before Clear session data");
                    var seededSnapshot = await EvalAsyncScriptAsync(core0, "window.__readSessionState()");
                    var seededCacheToken = seededSnapshot.GetProperty("diskCacheToken").GetString();
                    check(seededSnapshot.GetProperty("hasCookie").GetBoolean() &&
                          seededSnapshot.GetProperty("ls").GetString() == "seeded-val" &&
                          seededSnapshot.GetProperty("ss").GetString() == "seeded-sess" &&
                          seededSnapshot.GetProperty("idbCount").GetInt32() > 0 &&
                          seededSnapshot.GetProperty("cacheCount").GetInt32() > 0 &&
                          !string.IsNullOrWhiteSpace(seededCacheToken),
                        "fixture populates cookies, LocalStorage, sessionStorage, IndexedDB, CacheStorage, and disk-cached HTTP resource before reset");

                    // Trigger Ctrl+Shift+Delete via focused WebView2 AcceleratorKeyPressed (VK_DELETE = 0x2E)!
                    check(form.SimulateWebViewAcceleratorChordForTests(0, 0x2E, ctrl: true, shift: true),
                        "AcceleratorKeyPressed handles Ctrl+Shift+Delete");
                    await WaitForConditionAsync(
                        () => form.StatusBarTextForTests == "Session cookies & storage cleared",
                        TimeSpan.FromSeconds(10),
                        "Session cookies & storage cleared status confirmation");

                    var clearedSnapshot = await EvalAsyncScriptAsync(core0, "window.__readSessionState()");
                    var starButton = form.Controls.Find("BookmarkStar", true).OfType<WinForms.Button>().Single();
                    var persistedQaAfterClear = new QaRegionalSettingsStore(hygienePath).Load();
                    check(form.StatusBarTextForTests == "Session cookies & storage cleared" &&
                          !clearedSnapshot.GetProperty("hasCookie").GetBoolean() &&
                          clearedSnapshot.GetProperty("httpCookieHeader").GetString() == "" &&
                          clearedSnapshot.GetProperty("ls").ValueKind == JsonValueKind.Null &&
                          clearedSnapshot.GetProperty("ss").ValueKind == JsonValueKind.Null &&
                          clearedSnapshot.GetProperty("idbCount").GetInt32() == 0 &&
                          clearedSnapshot.GetProperty("cacheCount").GetInt32() == 0 &&
                          clearedSnapshot.GetProperty("diskCacheToken").GetString() != seededCacheToken &&
                          starButton.Text == "\u2605" &&
                          persistedQaAfterClear.QaTimezoneId == "Europe/London",
                        "Clear session data (Ctrl+Shift+Delete) clears cookies, LocalStorage, sessionStorage, IndexedDB, CacheStorage, and disk cache while keeping bookmarks, proxy settings, and Regional QA intact");

                    // Verify ProfileManagerForm exposes enabled "Clone as Fresh Profile" button and clones the active proxied profile cleanly!
                    using var manager = new ProfileManagerForm(
                        profilesRoot,
                        activeProfileSlug: dedicatedDef.Slug,
                        openActiveProfileProxySettings: form.OpenStandardProxySettings,
                        activeProfileProxyEditor: form.CreateActiveStandardProfileProxyEditor(),
                        onActiveProfileProxyApplied: form.ApplyActiveStandardProfileFromBulk)
                    {
                        ShowInTaskbar = false,
                        StartPosition = WinForms.FormStartPosition.Manual,
                        Location = new System.Drawing.Point(-32000, -32000)
                    };
                    manager.Show();
                    var mgrGrid = manager.Controls.Find("ProfileGrid", true).OfType<WinForms.DataGridView>().Single();
                    var cloneBtn = manager.Controls.Find("CloneFreshProfile", true).OfType<WinForms.Button>().Single();
                    await WaitForConditionAsync(() => mgrGrid.Rows.Count >= 2, TimeSpan.FromSeconds(10), "ProfileManagerForm grid load");
                    check(cloneBtn.Text == "Clone as Fresh Profile" && cloneBtn.Enabled,
                        "ProfileManagerForm exposes enabled 'Clone as Fresh Profile' button in Profile details");

                    var activeCloner = new ProfileFreshCloner(
                        profilesRoot,
                        profileRepo,
                        proxyRepo,
                        vault,
                        activeProfileSlug: dedicatedDef.Slug,
                        activeProfileProxyEditor: form.CreateActiveStandardProfileProxyEditor());
                    var freshCloned = activeCloner.CloneAsFreshProfile(
                        profileRepo.GetBySlug(dedicatedDef.Slug)!,
                        "dedicated-survey-fresh",
                        "Dedicated Survey (Fresh)");
                    var freshClonedPath = BrowserPolicy.ProfilePath(profilesRoot, freshCloned.Slug);
                    var freshClonedProxy = proxyEditor.Load(freshCloned);
                    var freshClonedQa = new QaRegionalSettingsStore(freshClonedPath).Load();
                    var freshClonedFp = profileRepo.GetDeviceFingerprint(freshCloned.Id);
                    check(freshClonedProxy is not null &&
                          freshClonedProxy.Settings.Host == "127.0.0.1" &&
                          freshClonedProxy.Settings.Port == transientProxy.Endpoint.Port &&
                          freshClonedProxy.Settings.AuthenticationRequired &&
                          vault.Read(freshCloned.Id, freshClonedProxy.Settings.CredentialId!.Value).Username == "rot_user" &&
                          freshClonedQa.QaTimezoneId == "Europe/London" &&
                          freshClonedFp is not null &&
                          DeviceFingerprintGenerator.Serialize(freshClonedFp) == DeviceFingerprintGenerator.Serialize(cleanFp) &&
                          !Directory.Exists(Path.Combine(freshClonedPath, WebView2ProfilePaths.ProfileSubdirectoryName)),
                        "Clone as Fresh Profile copies active profile's proxy (+ independent DPAPI credentials), Regional QA, Privacy, and Fingerprint settings into a clean user-data directory with zero old cookies/storage");
                }
                finally
                {
                    await CloseMainFormCleanlyAsync(form);
                }
            }
        }
        finally
        {
            await DeleteTempDirSafeAsync(profilesRoot);
        }
    }

    private sealed class MutableGeoResolver(ProxyGeoLocationResult initial) : IProxyGeoResolver
    {
        private ProxyGeoLocationResult current = initial;
        private long artificialDelayTicks;
        private int callCount;
        private int lastResolverThreadId;
        private int lastCallWasCanceled;

        public ProxyGeoLocationResult CurrentResult
        {
            get => Volatile.Read(ref current);
            set => Volatile.Write(ref current, value);
        }

        public TimeSpan ArtificialDelay
        {
            get => TimeSpan.FromTicks(Interlocked.Read(ref artificialDelayTicks));
            set => Interlocked.Exchange(ref artificialDelayTicks, value.Ticks);
        }

        public int CallCount => Volatile.Read(ref callCount);
        public int LastResolverThreadId => Volatile.Read(ref lastResolverThreadId);
        public bool LastCallWasCanceled => Volatile.Read(ref lastCallWasCanceled) == 1;

        public void ResetCallTracking()
        {
            Interlocked.Exchange(ref callCount, 0);
            Interlocked.Exchange(ref lastResolverThreadId, 0);
            Interlocked.Exchange(ref lastCallWasCanceled, 0);
        }

        public async Task<ProxyGeoLocationResult> ResolveGeoAsync(
            ProxyDraft draft,
            ProxyCredentials? credentials,
            string? customEndpoint,
            CancellationToken cancellation)
        {
            Interlocked.Exchange(ref lastResolverThreadId, Environment.CurrentManagedThreadId);
            Interlocked.Increment(ref callCount);
            var delay = ArtificialDelay;
            if (delay > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(delay, cancellation).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    Interlocked.Exchange(ref lastCallWasCanceled, 1);
                    throw;
                }
            }
            return Volatile.Read(ref current);
        }
    }

    private sealed class ScriptableHttpProxyServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource cts = new();
        private readonly int destinationPort;
        private int failNextCount;
        private int injectLeakHeaders;
        public IPEndPoint Endpoint { get; }
        public bool InjectTransparentLeakHeaders
        {
            get => Volatile.Read(ref injectLeakHeaders) == 1;
            set => Volatile.Write(ref injectLeakHeaders, value ? 1 : 0);
        }
        public int FailNextCount
        {
            get => Volatile.Read(ref failNextCount);
            set => Volatile.Write(ref failNextCount, value);
        }

        public ScriptableHttpProxyServer(int destinationPort)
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

                    while (true)
                    {
                        var remaining = Volatile.Read(ref failNextCount);
                        if (remaining <= 0) break;
                        if (Interlocked.CompareExchange(ref failNextCount, remaining - 1, remaining) == remaining)
                        {
                            await s.WriteAsync("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), cts.Token);
                            await s.FlushAsync(cts.Token);
                            return;
                        }
                    }

                    var headerText = Encoding.ASCII.GetString(headerBytes);
                    var firstLine = headerText.Split("\r\n")[0];
                    var parts = firstLine.Split(' ');
                    if (parts.Length >= 2 && parts[0].Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
                    {
                        var host = parts[1].Split(':')[0];
                        if (!host.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase))
                        {
                            await s.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), cts.Token);
                            await s.FlushAsync(cts.Token);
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
                    if (parts.Length >= 3 && Uri.TryCreate(parts[1], UriKind.Absolute, out var targetUri))
                    {
                        if (!targetUri.Host.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase) && targetUri.Host != "127.0.0.1")
                        {
                            await s.WriteAsync("HTTP/1.1 204 No Content\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), cts.Token);
                            await s.FlushAsync(cts.Token);
                            return;
                        }
                        using var upstream = new TcpClient();
                        await upstream.ConnectAsync(IPAddress.Loopback, destinationPort, cts.Token);
                        var up = upstream.GetStream();
                        var forwardedHeaderLines = headerText.Split("\r\n")
                            .Skip(1)
                            .Where(l => l.Length > 0 && !l.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        if (InjectTransparentLeakHeaders)
                        {
                            forwardedHeaderLines.Add("Via: 1.1 transparent-proxy.example");
                            forwardedHeaderLines.Add("X-Forwarded-For: 203.0.113.199");
                        }
                        var rewritten = $"{parts[0]} {targetUri.PathAndQuery} {parts[2]}\r\n" +
                            string.Join("\r\n", forwardedHeaderLines) + "\r\n\r\n";
                        await up.WriteAsync(Encoding.ASCII.GetBytes(rewritten), cts.Token);
                        await up.CopyToAsync(s, cts.Token);
                        await s.FlushAsync(cts.Token);
                        try { client.Client.Shutdown(SocketShutdown.Send); } catch { }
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

    private sealed class Always407HttpProxyServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource cts = new();
        public int Port { get; }

        public Always407HttpProxyServer()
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
                    _ = Task.Run(async () =>
                    {
                        using (client)
                        {
                            try
                            {
                                var s = client.GetStream();
                                _ = await ReadHttpHeaderBytesAsync(s, cts.Token);
                                const string resp = "HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"AegisTest\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                                await s.WriteAsync(Encoding.ASCII.GetBytes(resp), cts.Token);
                            }
                            catch { }
                        }
                    });
                }
            }
            catch { }
        }

        public void Dispose()
        {
            cts.Cancel();
            listener.Stop();
            cts.Dispose();
        }
    }

    private static WinForms.Button FindButtonByText(WinForms.Control root, string text)
    {
        foreach (WinForms.Control child in root.Controls)
        {
            if (child is WinForms.Button btn && string.Equals(btn.Text, text, StringComparison.Ordinal))
                return btn;
            if (child.HasChildren)
            {
                try { return FindButtonByText(child, text); }
                catch (InvalidOperationException) { }
            }
        }
        throw new InvalidOperationException($"Button '{text}' not found.");
    }

    private static async Task EvalUserGestureAsync(CoreWebView2 core, string expression)
    {
        var cdpParams = JsonSerializer.Serialize(new { expression, userGesture = true, awaitPromise = true, returnByValue = true });
        var raw = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", cdpParams);
        using var doc = JsonDocument.Parse(raw);
        if (doc.RootElement.TryGetProperty("exceptionDetails", out var err))
            throw new InvalidOperationException("User-gesture script error: " + err.GetRawText());
    }

    private static async Task WaitForConditionAsync(Func<bool> predicate, TimeSpan timeout, string description)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (predicate()) return;
            await Task.Delay(25);
        }
        if (!predicate())
            throw new TimeoutException($"Timed out waiting for {description}.");
    }

    private static async Task WaitForConditionAsync(Func<Task<bool>> predicateAsync, TimeSpan timeout, string description)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (await predicateAsync()) return;
            await Task.Delay(25);
        }
        if (!await predicateAsync())
            throw new TimeoutException($"Timed out waiting for {description}.");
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
                    var clientToUp = Task.Run(async () =>
                    {
                        try
                        {
                            await s.CopyToAsync(upStream, cts.Token);
                            try { upstream.Client.Shutdown(SocketShutdown.Send); } catch { }
                        }
                        catch { }
                    });
                    await upStream.CopyToAsync(s, cts.Token);
                    await s.FlushAsync(cts.Token);
                    try { client.Client.Shutdown(SocketShutdown.Send); } catch { }
                    try { await clientToUp.WaitAsync(TimeSpan.FromMilliseconds(500)); } catch { }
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
        private readonly bool allowLoopbackTarget;
        public IPEndPoint Endpoint { get; }
        public ConcurrentBag<string> ObservedTargetHosts { get; } = [];

        public HostnameCapturingHttpProxyServer(int destinationPort, bool allowLoopbackTarget = false)
        {
            this.destinationPort = destinationPort;
            this.allowLoopbackTarget = allowLoopbackTarget;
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
                            var allowedHost = targetUri.Host.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase) ||
                                              (allowLoopbackTarget && targetUri.Host == "127.0.0.1");
                            if (!allowedHost)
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
        private int requestCount;
        public int Port { get; }
        public int CrossOriginPort { get; set; }
        public int RequestCount => Volatile.Read(ref requestCount);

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
                    Interlocked.Increment(ref requestCount);
                    var lines = req.Split("\r\n");
                    var path = lines[0].Split(' ')[1];
                    var acceptLang = lines.Skip(1)
                        .FirstOrDefault(l => l.StartsWith("Accept-Language:", StringComparison.OrdinalIgnoreCase))
                        ?["Accept-Language:".Length..].Trim() ?? "";
                    var uaHeader = lines.Skip(1)
                        .FirstOrDefault(l => l.StartsWith("User-Agent:", StringComparison.OrdinalIgnoreCase))
                        ?["User-Agent:".Length..].Trim() ?? "";
                    var secChUaHeader = lines.Skip(1)
                        .FirstOrDefault(l => l.StartsWith("Sec-CH-UA:", StringComparison.OrdinalIgnoreCase))
                        ?["Sec-CH-UA:".Length..].Trim() ?? "";
                    var secChUaFullHeader = lines.Skip(1)
                        .FirstOrDefault(l => l.StartsWith("Sec-CH-UA-Full-Version-List:", StringComparison.OrdinalIgnoreCase))
                        ?["Sec-CH-UA-Full-Version-List:".Length..].Trim() ?? "";
                    var cookieReqHeader = lines.Skip(1)
                        .FirstOrDefault(l => l.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase))
                        ?["Cookie:".Length..].Trim() ?? "";

                    var contentType = "text/html; charset=utf-8";
                    var extraResponseHeaders = "";
                    string body;
                    if (path.StartsWith("/echo-page", StringComparison.Ordinal))
                    {
                        body = "<!doctype html><body>{\"ok\":true}</body>";
                    }
                    else if (path.StartsWith("/session-cacheable-token", StringComparison.Ordinal))
                    {
                        contentType = "application/json; charset=utf-8";
                        extraResponseHeaders = "Cache-Control: public, max-age=3600\r\n";
                        body = JsonSerializer.Serialize(new { token = Guid.NewGuid().ToString("N") });
                    }
                    else if (path.StartsWith("/session-cookie-echo", StringComparison.Ordinal))
                    {
                        contentType = "application/json; charset=utf-8";
                        extraResponseHeaders = "Cache-Control: no-store\r\n";
                        body = JsonSerializer.Serialize(new { cookie = cookieReqHeader });
                    }
                    else if (path.StartsWith("/session-storage-fixture", StringComparison.Ordinal))
                    {
                        var shouldSeed = path.Contains("seed=1", StringComparison.Ordinal);
                        if (shouldSeed)
                            extraResponseHeaders = "Set-Cookie: aegis_http_sess=http-seeded; Path=/; HttpOnly\r\n";
                        body = shouldSeed
                            ? """
                              <!doctype html><html><head><title>Session Fixture Loading</title></head><body><script>
                              window.__readSessionState = async () => {
                                  const cookieEcho = await fetch('/session-cookie-echo').then(r => r.json());
                                  const cached = await fetch('/session-cacheable-token').then(r => r.json());
                                  const dbs = window.indexedDB && indexedDB.databases ? await indexedDB.databases() : [];
                                  const cacheNames = window.caches ? await caches.keys() : [];
                                  return {
                                      hasCookie: document.cookie.includes('aegis_js_sess=') || (cookieEcho.cookie || '').includes('aegis_http_sess='),
                                      httpCookieHeader: cookieEcho.cookie || '',
                                      ls: localStorage.getItem('hygiene_key'),
                                      ss: sessionStorage.getItem('hygiene_sess'),
                                      idbCount: dbs.filter(d => d && d.name === 'AegisHygieneDb').length,
                                      cacheCount: cacheNames.filter(n => n === 'aegis-hygiene-cache').length,
                                      diskCacheToken: cached.token
                                  };
                              };
                              (async () => {
                                  document.cookie = 'aegis_js_sess=js-seeded; path=/';
                                  localStorage.setItem('hygiene_key', 'seeded-val');
                                  sessionStorage.setItem('hygiene_sess', 'seeded-sess');
                                  await new Promise((resolve, reject) => {
                                      const req = indexedDB.open('AegisHygieneDb', 1);
                                      req.onupgradeneeded = () => req.result.createObjectStore('kv');
                                      req.onsuccess = () => {
                                          const db = req.result;
                                          const tx = db.transaction('kv', 'readwrite');
                                          tx.objectStore('kv').put('val1', 'k1');
                                          tx.oncomplete = () => { db.close(); resolve(); };
                                          tx.onerror = () => reject(tx.error);
                                      };
                                      req.onerror = () => reject(req.error);
                                  });
                                  if (window.caches) {
                                      const c = await caches.open('aegis-hygiene-cache');
                                      await c.put('/synthetic-item', new Response('cached-payload'));
                                  }
                                  await fetch('/session-cacheable-token');
                                  document.title = 'Session Fixture Seeded';
                              })();
                              </script></body></html>
                              """
                            : """
                              <!doctype html><html><head><title>Session Fixture Ready</title></head><body><div>session-ok</div></body></html>
                              """;
                    }
                    else if (path.StartsWith("/survey-router", StringComparison.Ordinal))
                    {
                        var vPort = CrossOriginPort;
                        var qIdx = path.IndexOf("vendorPort=", StringComparison.Ordinal);
                        if (qIdx >= 0)
                        {
                            var slice = path[(qIdx + "vendorPort=".Length)..];
                            var amp = slice.IndexOf('&');
                            var numStr = amp >= 0 ? slice[..amp] : slice;
                            if (int.TryParse(numStr, out var parsedVp))
                                vPort = parsedVp;
                        }
                        var vendorAuthority = vPort > 0 ? $"fraud-check.vendor.invalid:{vPort}" : "fraud-check.vendor.invalid";
                        body = $$"""
                            <!doctype html>
                            <html>
                            <head>
                            <title>UPS Survey Router Loading</title>
                            <script>
                            "use strict";
                            const frozenClean = (() => {
                                const fake = Object.freeze({ app: 1, webview: { marker: true } });
                                const desc = Object.getOwnPropertyDescriptor(fake, 'webview');
                                return !!desc && desc.configurable === false;
                            })();
                            window.__routerReport = {
                                topWebviewType: typeof (window.chrome && window.chrome.webview),
                                frozenClean,
                                oopif: null,
                                sandbox: null,
                                srcdoc: null
                            };
                            function checkComplete() {
                                const r = window.__routerReport;
                                if (r.oopif && r.oopif.pingReceived && r.sandbox && r.sandbox.pingReceived && r.srcdoc) {
                                    document.title = 'UPS Survey Router Ready';
                                }
                            }
                            window.addEventListener('message', (ev) => {
                                const d = ev.data;
                                if (!d || typeof d !== 'object') return;
                                if (d.kind === 'oopif-init') {
                                    const f = document.getElementById('cross-site-oopif');
                                    if (f && f.contentWindow) f.contentWindow.postMessage({ cmd: 'router-ping' }, '*');
                                } else if (d.kind === 'oopif-ack') {
                                    window.__routerReport.oopif = d;
                                    checkComplete();
                                } else if (d.kind === 'sandbox-init') {
                                    const f = document.getElementById('sandboxed-opaque');
                                    if (f && f.contentWindow) f.contentWindow.postMessage({ cmd: 'router-ping' }, '*');
                                } else if (d.kind === 'sandbox-ack') {
                                    window.__routerReport.sandbox = d;
                                    checkComplete();
                                } else if (d.kind === 'srcdoc') {
                                    window.__routerReport.srcdoc = d;
                                    checkComplete();
                                }
                            });
                            </script>
                            </head>
                            <body>
                            <div id="router-state">router-active</div>
                            <iframe id="cross-site-oopif" src="http://{{vendorAuthority}}/oopif-probe"></iframe>
                            <iframe id="sandboxed-opaque" sandbox="allow-scripts" src="http://{{vendorAuthority}}/sandbox-probe"></iframe>
                            <iframe id="same-origin-srcdoc" srcdoc="<!doctype html><script>'use strict';parent.postMessage({kind:'srcdoc',webviewType:typeof (window.chrome&&window.chrome.webview)},'*');</script>"></iframe>
                            </body>
                            </html>
                            """;
                    }
                    else if (path.StartsWith("/oopif-probe", StringComparison.Ordinal))
                    {
                        body = """
                            <!doctype html>
                            <html><body><script>
                            "use strict";
                            window.addEventListener('message', (ev) => {
                                if (ev.data && ev.data.cmd === 'router-ping') {
                                    parent.postMessage({
                                        kind: 'oopif-ack',
                                        pingReceived: true,
                                        webviewType: typeof (window.chrome && window.chrome.webview),
                                        tz: Intl.DateTimeFormat().resolvedOptions().timeZone
                                    }, '*');
                                }
                            });
                            parent.postMessage({ kind: 'oopif-init' }, '*');
                            </script></body></html>
                            """;
                    }
                    else if (path.StartsWith("/sandbox-probe", StringComparison.Ordinal))
                    {
                        body = """
                            <!doctype html>
                            <html><body><script>
                            "use strict";
                            window.addEventListener('message', (ev) => {
                                if (ev.data && ev.data.cmd === 'router-ping') {
                                    parent.postMessage({
                                        kind: 'sandbox-ack',
                                        pingReceived: true,
                                        origin: String(window.origin),
                                        webviewType: typeof (window.chrome && window.chrome.webview),
                                        tz: Intl.DateTimeFormat().resolvedOptions().timeZone
                                    }, '*');
                                }
                            });
                            parent.postMessage({ kind: 'sandbox-init' }, '*');
                            </script></body></html>
                            """;
                    }
                    else if (path.StartsWith("/tabs-parent", StringComparison.Ordinal))
                    {
                        body = """
                            <!doctype html><head><title>Parent Survey Portal</title></head><body>
                            <a id="target-blank-link" href="/tabs-blank-child" target="_blank">Open Blank Target</a>
                            <script>
                            window.__receivedFromChild = null;
                            window.addEventListener('message', e => {
                                if (e.data && e.data.type === 'child-ready') {
                                    window.__receivedFromChild = e.data.token;
                                    if (e.source) {
                                        e.source.postMessage({ type: 'parent-ack', token: 'ack-ok' }, '*');
                                    }
                                }
                            });
                            </script></body>
                            """;
                    }
                    else if (path.StartsWith("/tabs-blank-child", StringComparison.Ordinal))
                    {
                        body = "<!doctype html><head><title>Blank Target Child</title></head><body><div id=\"marker\">blank-child-ok</div></body>";
                    }
                    else if (path.StartsWith("/tabs-opener-child", StringComparison.Ordinal))
                    {
                        body = """
                            <!doctype html><head><title>Opener Child Tab</title></head><body>
                            <script>
                            window.__hasOpener = !!window.opener;
                            window.__receivedFromOpener = null;
                            window.addEventListener('message', e => {
                                if (e.data && e.data.type === 'parent-ack') {
                                    window.__receivedFromOpener = e.data.token;
                                }
                            });
                            if (window.opener) {
                                window.opener.postMessage({ type: 'child-ready', token: 'handoff-ok' }, '*');
                            }
                            </script></body>
                            """;
                    }
                    else if (path.StartsWith("/tabs-grandchild", StringComparison.Ordinal))
                    {
                        body = "<!doctype html><head><title>Grandchild Tab</title></head><body><script>window.__grandchildOpener = !!window.opener;</script></body>";
                    }
                    else if (path.StartsWith("/chrome-focus-host", StringComparison.Ordinal))
                    {
                        body = """
                            <!doctype html><head><title>Chrome Focus Host</title></head><body>
                            <input id="focus-trap" type="text" value="keep-intact" />
                            <iframe id="child-iframe" src="/chrome-iframe-links"></iframe>
                            </body>
                            """;
                    }
                    else if (path.StartsWith("/chrome-iframe-links", StringComparison.Ordinal))
                    {
                        body = """
                            <!doctype html><body>
                            <a id="iframe-blank-link" href="/tabs-blank-child" target="_blank">Iframe Blank Link</a>
                            </body>
                            """;
                    }
                    else if (path.StartsWith("/chrome-numbered", StringComparison.Ordinal))
                    {
                        var num = path.Contains("n=", StringComparison.Ordinal) ? path[(path.IndexOf("n=", StringComparison.Ordinal) + 2)..] : "0";
                        body = $"<!doctype html><head><title>Numbered Tab {num}</title></head><body>tab-{num}</body>";
                    }
                    else if (path.StartsWith("/headers-echo", StringComparison.Ordinal))
                    {
                        contentType = "application/json; charset=utf-8";
                        body = JsonSerializer.Serialize(new
                        {
                            ok = true,
                            ua = uaHeader,
                            secChUa = secChUaHeader,
                            secChUaFull = secChUaFullHeader,
                            acceptLanguage = acceptLang
                        });
                    }
                    else if (path.StartsWith("/httpbin-headers", StringComparison.Ordinal))
                    {
                        contentType = "application/json; charset=utf-8";
                        var echoed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var hLine in lines.Skip(1))
                        {
                            var colonIdx = hLine.IndexOf(':');
                            if (colonIdx <= 0) continue;
                            echoed[hLine[..colonIdx].Trim()] = hLine[(colonIdx + 1)..].Trim();
                        }
                        body = JsonSerializer.Serialize(new { headers = echoed });
                    }
                    else if (path.StartsWith("/script-lang-echo.js", StringComparison.Ordinal))
                    {
                        contentType = "application/javascript; charset=utf-8";
                        body = $"window.__lastScriptAcceptLang = {JsonSerializer.Serialize(acceptLang)};";
                    }
                    else if (path.StartsWith("/geo-us-nyc", StringComparison.Ordinal))
                    {
                        contentType = "application/json; charset=utf-8";
                        body = "{\"ip\":\"198.51.100.210\",\"success\":true,\"country_code\":\"US\",\"city\":\"New York\",\"latitude\":40.7128,\"longitude\":-74.0060,\"timezone\":{\"id\":\"America/New_York\"}}";
                    }
                    else if (path.StartsWith("/geo-json", StringComparison.Ordinal))
                    {
                        contentType = "application/json; charset=utf-8";
                        body = "{\"ip\":\"198.51.100.88\",\"success\":true,\"country_code\":\"RS\",\"latitude\":44.7866,\"longitude\":20.4489,\"timezone\":{\"id\":\"Europe/Belgrade\"}}";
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
                        $"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\n{extraResponseHeaders}Accept-CH: Sec-CH-UA, Sec-CH-UA-Full-Version-List, Sec-CH-UA-Platform, Sec-CH-UA-Platform-Version\r\nAccess-Control-Allow-Origin: *\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n");
                    var combinedResponse = new byte[header.Length + bodyBytes.Length];
                    Buffer.BlockCopy(header, 0, combinedResponse, 0, header.Length);
                    Buffer.BlockCopy(bodyBytes, 0, combinedResponse, header.Length, bodyBytes.Length);
                    await stream.WriteAsync(combinedResponse, cts.Token);
                    await stream.FlushAsync(cts.Token);
                    try { client.Client.Shutdown(SocketShutdown.Send); } catch { }
                    try
                    {
                        using var drainCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                        drainCts.CancelAfter(TimeSpan.FromMilliseconds(250));
                        var drainBuf = new byte[64];
                        while (await stream.ReadAsync(drainBuf, drainCts.Token) > 0) { }
                    }
                    catch { }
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
                    var combinedResponse = new byte[header.Length + bodyBytes.Length];
                    Buffer.BlockCopy(header, 0, combinedResponse, 0, header.Length);
                    Buffer.BlockCopy(bodyBytes, 0, combinedResponse, header.Length, bodyBytes.Length);
                    await stream.WriteAsync(combinedResponse, cts.Token);
                    await stream.FlushAsync(cts.Token);
                    try { client.Client.Shutdown(SocketShutdown.Send); } catch { }
                    try
                    {
                        using var drainCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                        drainCts.CancelAfter(TimeSpan.FromMilliseconds(250));
                        var drainBuf = new byte[64];
                        while (await stream.ReadAsync(drainBuf, drainCts.Token) > 0) { }
                    }
                    catch { }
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
