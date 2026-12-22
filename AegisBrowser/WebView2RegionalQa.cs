using System.Globalization;
using System.Text;
using System.Text.Json;
using AegisBrowser.Core;
using Microsoft.Web.WebView2.Core;

namespace AegisBrowser;

/// <summary>Applies opt-in regional QA and per-profile device fingerprint overrides before navigation and before workers resume.</summary>
public sealed class WebView2RegionalQa : IDisposable
{
    private readonly CoreWebView2 webView;
    private QaRegionalSettings settings;
    private readonly DeviceFingerprintProfile? deviceFingerprint;
    private readonly int majorVersion;
    private readonly string? liveBrowserVersion;
    private readonly string userAgent;
    private readonly bool sanitizeWebViewBrands;
    private readonly bool hideWebViewMarkers;
    private string? workerBootstrapPrelude;
    private readonly Action failed;
    private readonly Action<string, Exception>? diagnostic;
    private readonly CoreWebView2DevToolsProtocolEventReceiver receiver;
    private readonly CoreWebView2DevToolsProtocolEventReceiver? fetchReceiver;
    private readonly SemaphoreSlim emulationGate = new(1, 1);
    private readonly List<string> registeredDocumentScriptIds = [];
    private bool sharedRendererTimezoneDeferred;
    private bool sharedRendererLocaleDeferred;
    private bool autoAttachEnabled;
    private int runtimeDisableCallCount;
    private bool disposed;

    public QaRegionalSettings CurrentSettings => settings;
    public int RuntimeDisableCallCount => Volatile.Read(ref runtimeDisableCallCount);

    private WebView2RegionalQa(
        CoreWebView2 webView,
        QaRegionalSettings settings,
        DeviceFingerprintProfile? deviceFingerprint,
        string? runtimeVersion,
        bool sanitizeWebViewBrands,
        bool hideWebViewMarkers,
        Action failed,
        Action<string, Exception>? diagnostic)
    {
        DeviceFingerprintProfile.LiveRuntimeVersionProvider ??= TryGetAvailableBrowserVersion;
        this.webView = webView;
        this.settings = settings;
        this.deviceFingerprint = deviceFingerprint is { Enabled: true } ? deviceFingerprint : null;
        this.sanitizeWebViewBrands = sanitizeWebViewBrands;
        this.hideWebViewMarkers = hideWebViewMarkers;
        userAgent = webView.Settings.UserAgent;
        var envVersion = TryGetLiveEnvironmentVersion(webView);
        liveBrowserVersion = DeviceFingerprintProfile.TryParseMajorVersion(envVersion, out _)
            ? envVersion
            : runtimeVersion;
        majorVersion = DeviceFingerprintProfile.ResolveMajorVersion(liveBrowserVersion ?? userAgent);
        this.failed = failed;
        this.diagnostic = diagnostic;

        receiver = webView.GetDevToolsProtocolEventReceiver("Target.attachedToTarget");
        receiver.DevToolsProtocolEventReceived += Attached;

        if (this.deviceFingerprint is { UsesJsRealmHooks: true })
        {
            var voiceTags = QaCdpProtocol.ExtractVoiceLocaleTags(settings);
            workerBootstrapPrelude = DeviceFingerprintProtocol.BuildWorkerBootstrapScript(this.deviceFingerprint, majorVersion, voiceTags);
            fetchReceiver = webView.GetDevToolsProtocolEventReceiver("Fetch.requestPaused");
            fetchReceiver.DevToolsProtocolEventReceived += FetchPaused;
        }
    }

    public static string? TryGetAvailableBrowserVersion()
    {
        try { return CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch { return null; }
    }

    private static string? TryGetLiveEnvironmentVersion(CoreWebView2 webView)
    {
        try { return webView.Environment?.BrowserVersionString; }
        catch { return null; }
    }

    public static void AttachPrivateNetworkContainment(CoreWebView2 webView)
    {
        ArgumentNullException.ThrowIfNull(webView);
        try
        {
            webView.AddWebResourceRequestedFilter(
                "*",
                CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
        }
        catch
        {
            webView.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        }

        string? pendingMainFrame = null;
        webView.NavigationStarting += (_, nav) => pendingMainFrame = nav.Uri;
        webView.NavigationCompleted += (_, _) => pendingMainFrame = null;
        webView.WebResourceRequested += (_, e) =>
        {
            if (e.Response is not null) return;
            var isMainFrame = e.ResourceContext == CoreWebView2WebResourceContext.Document &&
                              !string.IsNullOrEmpty(pendingMainFrame) &&
                              string.Equals(e.Request.Uri, pendingMainFrame, StringComparison.Ordinal);
            var topUrl = isMainFrame ? null : (!string.IsNullOrEmpty(webView.Source) ? webView.Source : pendingMainFrame);
            string? initiator = null;
            try
            {
                if (e.Request.Headers.Contains("Origin"))
                {
                    var origin = e.Request.Headers.GetHeader("Origin");
                    if (!string.IsNullOrWhiteSpace(origin) && !origin.Equals("null", StringComparison.OrdinalIgnoreCase))
                        initiator = origin;
                }
                if (initiator is null && e.Request.Headers.Contains("Referer"))
                {
                    var referer = e.Request.Headers.GetHeader("Referer");
                    if (!string.IsNullOrWhiteSpace(referer))
                        initiator = referer;
                }
            }
            catch { }

            if (WebView2ParityPolicy.IsCrossOriginPrivateNetworkRequest(e.Request.Uri, topUrl, initiator))
            {
                e.Response = webView.Environment.CreateWebResourceResponse(
                    Stream.Null,
                    403,
                    "Forbidden",
                    "Content-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\n");
            }
        };
    }

    public static async Task<WebView2RegionalQa> ConfigureAsync(
        CoreWebView2 webView,
        QaRegionalSettings settings,
        Action failed,
        Action<string, Exception>? diagnostic = null,
        DeviceFingerprintProfile? deviceFingerprint = null,
        string? runtimeVersion = null,
        bool sanitizeWebViewBrands = false,
        bool? hideWebViewMarkers = null)
    {
        bool effectiveHideMarkers;
        try { effectiveHideMarkers = hideWebViewMarkers ?? !webView.Settings.IsWebMessageEnabled; }
        catch { effectiveHideMarkers = hideWebViewMarkers ?? false; }

        var qa = new WebView2RegionalQa(
            webView,
            settings,
            deviceFingerprint,
            runtimeVersion,
            sanitizeWebViewBrands,
            effectiveHideMarkers,
            failed,
            diagnostic);
        try
        {
            await QaCdpProtocol.ConfigureMainFrameAsync(
                settings,
                qa.SendAsync,
                qa.userAgent,
                qa.deviceFingerprint,
                qa.majorVersion,
                qa.sanitizeWebViewBrands,
                qa.liveBrowserVersion);

            if (effectiveHideMarkers)
                await qa.InstallHideWebViewMarkersAsync();

            qa.autoAttachEnabled = QaCdpProtocol.MainFrameOverrides(
                settings,
                qa.userAgent,
                qa.deviceFingerprint,
                qa.majorVersion,
                qa.sanitizeWebViewBrands,
                qa.liveBrowserVersion).Count > 0;

            if (settings.QaTimezoneId is not null ||
                settings.QaLocale is not null ||
                settings.QaAcceptLanguage is not null ||
                qa.deviceFingerprint is not null ||
                qa.sanitizeWebViewBrands)
            {
                var preflightSettings = (qa.sharedRendererTimezoneDeferred || qa.sharedRendererLocaleDeferred)
                    ? settings with
                    {
                        QaTimezoneId = qa.sharedRendererTimezoneDeferred ? null : settings.QaTimezoneId,
                        QaLocale = qa.sharedRendererLocaleDeferred ? null : settings.QaLocale
                    }
                    : settings;
                var observed = await webView.CallDevToolsProtocolMethodAsync(
                    "Runtime.evaluate",
                    QaCdpProtocol.PreflightParameters(preflightSettings, qa.deviceFingerprint, qa.sanitizeWebViewBrands));
                if (!QaCdpProtocol.PreflightSucceeded(observed))
                {
                    // When a new tab initializes on about:blank inside an existing CoreWebView2Environment whose
                    // startup --lang/--accept-lang predates a mid-session Regional QA / proxy-geo sync (or shares
                    // an initial renderer process with an older tab), about:blank can report the pre-sync locale
                    // until navigation commits into the target site renderer. Defer and force-reset on navigation.
                    qa.sharedRendererTimezoneDeferred = settings.QaTimezoneId is not null;
                    qa.sharedRendererLocaleDeferred = settings.QaLocale is not null;
                    qa.diagnostic?.Invoke(
                        "PreflightDeferredUntilNavigation",
                        new InvalidOperationException("Initial about:blank preflight differed after mid-session regional update; reapplying on navigation."));
                    await qa.ApplyLiveMainFrameEmulationCoreAsync(
                        forceResetOnConflict: true,
                        evaluateScriptsOnCurrentDocument: false);
                }
            }
            // Ensure V8 Runtime inspector domain is explicitly disabled once initialization finishes so
            // console / Error.prepareStackTrace anti-fraud traps see zero active Runtime hooks, while
            // Emulation (timezone/locale/geolocation/UA) and Network overrides stay active.
            await qa.DisableRuntimeDomainSafeAsync();
            return qa;
        }
        catch
        {
            qa.Dispose();
            throw;
        }
    }

    private async Task InstallHideWebViewMarkersAsync()
    {
        var hideScript = DeviceFingerprintProtocol.BuildHideWebViewMarkersScript();
        var scriptId = await webView.AddScriptToExecuteOnDocumentCreatedAsync(hideScript);
        if (!string.IsNullOrEmpty(scriptId))
            registeredDocumentScriptIds.Add(scriptId);
        await webView.CallDevToolsProtocolMethodAsync(
            "Runtime.evaluate",
            DeviceFingerprintProtocol.BuildRuntimeEvaluateParametersJson(hideScript));
    }

    public async Task UpdateRegionalSettingsAsync(
        QaRegionalSettings updatedSettings,
        bool evaluateScriptsOnCurrentDocument = true)
    {
        ArgumentNullException.ThrowIfNull(updatedSettings);
        updatedSettings.Validate();
        if (disposed) return;

        settings = updatedSettings;
        if (deviceFingerprint is { UsesJsRealmHooks: true })
        {
            var voiceTags = QaCdpProtocol.ExtractVoiceLocaleTags(updatedSettings);
            workerBootstrapPrelude = DeviceFingerprintProtocol.BuildWorkerBootstrapScript(deviceFingerprint, majorVersion, voiceTags);
        }

        await ApplyLiveMainFrameEmulationCoreAsync(
            forceResetOnConflict: true,
            evaluateScriptsOnCurrentDocument: evaluateScriptsOnCurrentDocument);
        if (!disposed && !autoAttachEnabled)
        {
            var calls = QaCdpProtocol.MainFrameOverrides(
                settings,
                userAgent,
                deviceFingerprint,
                majorVersion,
                sanitizeWebViewBrands,
                liveBrowserVersion);
            if (calls.Count > 0)
            {
                try
                {
                    await webView.CallDevToolsProtocolMethodAsync("Target.setAutoAttach", QaCdpProtocol.AutoAttach);
                    autoAttachEnabled = true;
                }
                catch (Exception ex)
                {
                    diagnostic?.Invoke("Target.setAutoAttach", ex);
                }
            }
        }
    }

    public Task ReapplyMainFrameEmulationAsync() =>
        ApplyLiveMainFrameEmulationCoreAsync(
            forceResetOnConflict: sharedRendererTimezoneDeferred || sharedRendererLocaleDeferred,
            evaluateScriptsOnCurrentDocument: false);

    private async Task ApplyLiveMainFrameEmulationCoreAsync(
        bool forceResetOnConflict,
        bool evaluateScriptsOnCurrentDocument)
    {
        if (disposed) return;
        await emulationGate.WaitAsync();
        try
        {
            if (disposed) return;
            var currentSettings = settings;
            var calls = QaCdpProtocol.MainFrameOverrides(
                currentSettings,
                userAgent,
                deviceFingerprint,
                majorVersion,
                sanitizeWebViewBrands,
                liveBrowserVersion);
            foreach (var (method, parameters) in calls)
            {
                if (method is "Page.addScriptToExecuteOnDocumentCreated" or "Fetch.enable")
                    continue;
                if (disposed) return;
                try
                {
                    await webView.CallDevToolsProtocolMethodAsync(method, parameters);
                    if (method == "Emulation.setTimezoneOverride")
                        sharedRendererTimezoneDeferred = false;
                    else if (method == "Emulation.setLocaleOverride")
                        sharedRendererLocaleDeferred = false;
                }
                catch
                {
                    if (forceResetOnConflict && method == "Emulation.setTimezoneOverride")
                    {
                        try
                        {
                            await webView.CallDevToolsProtocolMethodAsync("Emulation.setTimezoneOverride", "{\"timezoneId\":\"\"}");
                            await webView.CallDevToolsProtocolMethodAsync(method, parameters);
                            sharedRendererTimezoneDeferred = false;
                        }
                        catch
                        {
                        }
                    }
                    else if (forceResetOnConflict && method == "Emulation.setLocaleOverride")
                    {
                        try
                        {
                            await webView.CallDevToolsProtocolMethodAsync("Emulation.setLocaleOverride", "{\"locale\":\"\"}");
                            await webView.CallDevToolsProtocolMethodAsync(method, parameters);
                            sharedRendererLocaleDeferred = false;
                        }
                        catch
                        {
                        }
                    }
                }
            }

            if (!evaluateScriptsOnCurrentDocument)
                return;

            if (!disposed && hideWebViewMarkers)
            {
                try
                {
                    await webView.CallDevToolsProtocolMethodAsync(
                        "Runtime.evaluate",
                        DeviceFingerprintProtocol.BuildRuntimeEvaluateParametersJson(DeviceFingerprintProtocol.BuildHideWebViewMarkersScript()));
                }
                catch { }
            }
            if (!disposed && deviceFingerprint is { UsesJsRealmHooks: true })
            {
                try
                {
                    var voiceTags = QaCdpProtocol.ExtractVoiceLocaleTags(currentSettings);
                    var currentDocScript = DeviceFingerprintProtocol.BuildWindowBootstrapScript(deviceFingerprint, majorVersion, voiceTags);
                    await webView.CallDevToolsProtocolMethodAsync(
                        "Runtime.evaluate",
                        DeviceFingerprintProtocol.BuildRuntimeEvaluateParametersJson(currentDocScript));
                }
                catch (Exception ex)
                {
                    if (!disposed)
                        diagnostic?.Invoke("ReapplyMainFrameEmulation", ex);
                }
            }
            await DisableRuntimeDomainSafeAsync();
        }
        finally
        {
            emulationGate.Release();
        }
    }

    private async Task DisableRuntimeDomainSafeAsync(string? session = null)
    {
        if (disposed) return;
        try
        {
            if (string.IsNullOrEmpty(session))
                await webView.CallDevToolsProtocolMethodAsync("Runtime.disable", "{}");
            else
                await webView.CallDevToolsProtocolMethodForSessionAsync(session, "Runtime.disable", "{}");
            Interlocked.Increment(ref runtimeDisableCallCount);
        }
        catch
        {
            // Ignore if Runtime domain is already disabled or target type does not expose V8 Runtime.
        }
    }

    private async Task SendAsync(string? session, string method, string parameters)
    {
        _ = await SendWithResultAsync(session, method, parameters);
    }

    private async Task<string> SendWithResultAsync(string? session, string method, string parameters)
    {
        try
        {
            if (method == "Page.addScriptToExecuteOnDocumentCreated")
            {
                if (session is null)
                {
                    using var doc = JsonDocument.Parse(parameters);
                    var source = doc.RootElement.GetProperty("source").GetString()
                        ?? throw new InvalidDataException("Missing document bootstrap script source.");
                    var scriptId = await webView.AddScriptToExecuteOnDocumentCreatedAsync(source);
                    if (!string.IsNullOrEmpty(scriptId))
                        registeredDocumentScriptIds.Add(scriptId);
                    return JsonSerializer.Serialize(new { identifier = scriptId });
                }

                // CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync already injects into all child frames
                // and cross-origin OOPIFs before page scripts execute, while WebView2 blocks raw CDP
                // Page.addScriptToExecuteOnDocumentCreated with E_INVALIDARG.
                return "{\"identifier\":\"webview2-child-frame\"}";
            }

            if (session is null)
            {
                try
                {
                    return await webView.CallDevToolsProtocolMethodAsync(method, parameters);
                }
                catch (Exception primaryEx) when (method is "Emulation.setTimezoneOverride" or "Emulation.setLocaleOverride")
                {
                    var resetJson = method == "Emulation.setTimezoneOverride"
                        ? "{\"timezoneId\":\"\"}"
                        : "{\"locale\":\"\"}";
                    try
                    {
                        await webView.CallDevToolsProtocolMethodAsync(method, resetJson);
                        return await webView.CallDevToolsProtocolMethodAsync(method, parameters);
                    }
                    catch (Exception retryEx)
                    {
                        // When a brand-new tab initially shares an about:blank / diagnostics renderer process
                        // with an existing tab whose ICU timezone or locale was locked before a mid-session
                        // proxy/region sync, Chromium defers changing the process-wide ICU override until the
                        // new tab navigates into its target site renderer process (where ReapplyMainFrameEmulationAsync runs).
                        if (method == "Emulation.setTimezoneOverride")
                            sharedRendererTimezoneDeferred = true;
                        else
                            sharedRendererLocaleDeferred = true;
                        diagnostic?.Invoke($"{method}:SharedRendererDeferred", retryEx);
                        _ = primaryEx;
                        return "{}";
                    }
                }
            }

            return await webView.CallDevToolsProtocolMethodForSessionAsync(session, method, parameters);
        }
        catch (Exception ex)
        {
            diagnostic?.Invoke(method, ex);
            throw;
        }
    }

    private static bool IsNonFatalSubtargetOverrideMethod(string method) =>
        method is "Emulation.setTimezoneOverride"
            or "Emulation.setLocaleOverride"
            or "Emulation.setGeolocationOverride"
            or "Emulation.setDeviceMetricsOverride"
            or "Emulation.setAutomationOverride"
            or "Fetch.enable";

    private async void Attached(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        if (disposed) return;
        string? session = null;
        var type = "unknown";
        var waiting = false;
        var resumed = false;
        try
        {
            using var document = JsonDocument.Parse(e.ParameterObjectAsJson);
            var data = document.RootElement;
            session = data.GetProperty("sessionId").GetString() ?? throw new InvalidDataException();
            type = data.GetProperty("targetInfo").GetProperty("type").GetString() ?? throw new InvalidDataException();
            waiting = data.GetProperty("waitingForDebugger").GetBoolean();

            async Task SendSubtargetAsync(string? targetSession, string method, string parameters)
            {
                if (disposed) return;
                if (!string.IsNullOrEmpty(targetSession) && type == "iframe" && method == "Runtime.evaluate")
                {
                    // At Target.attachedToTarget (waitingForDebugger=true), an uncommitted OOPIF has no V8
                    // document context yet (WebView2 throws E_INVALIDARG on Runtime.evaluate), and
                    // CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync already runs automatically
                    // on OOPIF document creation before any page script executes.
                    return;
                }
                try
                {
                    _ = await SendWithResultAsync(targetSession, method, parameters);
                    if (method == "Runtime.runIfWaitingForDebugger")
                        resumed = true;
                }
                catch (Exception ex) when (!string.IsNullOrEmpty(targetSession) && IsNonFatalSubtargetOverrideMethod(method))
                {
                    // Child OOPIFs/workers sharing an existing renderer process or restricted target capabilities
                    // may reject top-level/shared-process Emulation commands; log and continue remaining overrides.
                    diagnostic?.Invoke($"{type}:{method}", ex);
                }
            }

            if ((type is "worker" or "shared_worker") && !waiting)
            {
                // An already-running SharedWorker from another same-origin tab/frame was already initialized;
                // apply worker overrides best-effort without tearing down the active browser tab.
                diagnostic?.Invoke(
                    $"Target.attachedToTarget:{type}",
                    new InvalidOperationException("Attached to an already-running worker; applying overrides best-effort."));
                var currentSettings = settings;
                var workerCalls = QaCdpProtocol.WorkerOverrides(
                    currentSettings,
                    userAgent,
                    deviceFingerprint,
                    majorVersion,
                    sanitizeWebViewBrands,
                    liveBrowserVersion);
                foreach (var (method, parameters) in workerCalls)
                {
                    try { await SendSubtargetAsync(session, method, parameters); }
                    catch { }
                }
                try { await SendSubtargetAsync(session, "Target.setAutoAttach", QaCdpProtocol.AutoAttach); }
                catch { }
                await DisableRuntimeDomainSafeAsync(session);
                return;
            }

            await QaCdpProtocol.ConfigureAttachedTargetAsync(
                settings,
                session,
                type,
                waiting,
                SendSubtargetAsync,
                userAgent,
                deviceFingerprint,
                majorVersion,
                sanitizeWebViewBrands,
                liveBrowserVersion);

            if (type is "iframe" or "page" or "worker" or "shared_worker")
                await DisableRuntimeDomainSafeAsync(session);
        }
        catch (Exception ex)
        {
            // Short-lived cross-origin iframes and redirect workers can detach while async CDP setup is in flight.
            // Log diagnostics without disposing the main tab's WebView2 control or disconnecting DevTools.
            diagnostic?.Invoke($"Target.attachedToTarget:{type}", ex);
        }
        finally
        {
            if (waiting && !resumed && !disposed && !string.IsNullOrEmpty(session))
            {
                try
                {
                    await webView.CallDevToolsProtocolMethodForSessionAsync(session, "Runtime.runIfWaitingForDebugger", "{}");
                }
                catch
                {
                }
            }
        }
    }

    private async void FetchPaused(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        if (disposed || workerBootstrapPrelude is null) return;
        var evSession = string.IsNullOrEmpty(e.SessionId) ? null : e.SessionId;
        string? requestId = null;
        try
        {
            using var doc = JsonDocument.Parse(e.ParameterObjectAsJson);
            var root = doc.RootElement;
            requestId = root.GetProperty("requestId").GetString();
            if (string.IsNullOrEmpty(requestId)) return;

            var statusCode = root.TryGetProperty("responseStatusCode", out var sc) && sc.ValueKind == JsonValueKind.Number
                ? sc.GetInt32()
                : 0;
            var shouldInject = false;
            if (statusCode is >= 200 and < 300 &&
                root.TryGetProperty("request", out var reqObj) &&
                reqObj.TryGetProperty("headers", out var reqHeaders) &&
                reqHeaders.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in reqHeaders.EnumerateObject())
                {
                    if (prop.Name.Equals("Sec-Fetch-Dest", StringComparison.OrdinalIgnoreCase))
                    {
                        var dest = prop.Value.GetString() ?? "";
                        if (dest.Equals("sharedworker", StringComparison.OrdinalIgnoreCase) ||
                            dest.Equals("serviceworker", StringComparison.OrdinalIgnoreCase))
                        {
                            shouldInject = true;
                        }
                        break;
                    }
                }
            }

            if (!shouldInject)
            {
                await SendWithResultAsync(evSession, "Fetch.continueRequest", JsonSerializer.Serialize(new { requestId }));
                return;
            }

            var bodyRes = await SendWithResultAsync(evSession, "Fetch.getResponseBody", JsonSerializer.Serialize(new { requestId }));
            using var bodyDoc = JsonDocument.Parse(bodyRes);
            var rawBody = bodyDoc.RootElement.GetProperty("body").GetString() ?? "";
            var isBase64 = bodyDoc.RootElement.GetProperty("base64Encoded").GetBoolean();
            var scriptText = isBase64
                ? Encoding.UTF8.GetString(Convert.FromBase64String(rawBody))
                : rawBody;
            var combinedBytes = Encoding.UTF8.GetBytes(workerBootstrapPrelude + "\n" + scriptText);

            var rebuiltHeaders = new List<object>();
            if (root.TryGetProperty("responseHeaders", out var respHeaders) && respHeaders.ValueKind == JsonValueKind.Array)
            {
                foreach (var h in respHeaders.EnumerateArray())
                {
                    var hName = h.GetProperty("name").GetString() ?? "";
                    if (hName.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var hVal = h.TryGetProperty("value", out var hv) ? (hv.GetString() ?? "") : "";
                    rebuiltHeaders.Add(new { name = hName, value = hVal });
                }
            }
            rebuiltHeaders.Add(new { name = "Content-Length", value = combinedBytes.Length.ToString(CultureInfo.InvariantCulture) });

            await SendWithResultAsync(evSession, "Fetch.fulfillRequest", JsonSerializer.Serialize(new
            {
                requestId,
                responseCode = statusCode,
                responseHeaders = rebuiltHeaders,
                body = Convert.ToBase64String(combinedBytes)
            }));
        }
        catch (Exception ex)
        {
            diagnostic?.Invoke("Fetch.requestPaused", ex);
            if (!disposed && !string.IsNullOrEmpty(requestId))
            {
                try { await SendWithResultAsync(evSession, "Fetch.continueRequest", JsonSerializer.Serialize(new { requestId })); }
                catch { }
            }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        receiver.DevToolsProtocolEventReceived -= Attached;
        if (fetchReceiver is not null)
            fetchReceiver.DevToolsProtocolEventReceived -= FetchPaused;
        foreach (var scriptId in registeredDocumentScriptIds)
        {
            try { webView.RemoveScriptToExecuteOnDocumentCreated(scriptId); }
            catch { }
        }
        registeredDocumentScriptIds.Clear();
    }
}

public static class WebView2WindowGeometry
{
    public static void ApplyScreenClamping(System.Windows.Forms.Form form, DeviceFingerprintProfile? fingerprint)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (fingerprint is not { Enabled: true })
            return;

        ClampCore(form, fingerprint);
        form.DpiChanged += (_, _) =>
        {
            if (!form.IsDisposed)
                ClampCore(form, fingerprint);
        };
    }

    private static void ClampCore(System.Windows.Forms.Form form, DeviceFingerprintProfile fingerprint)
    {
        var dpiScale = form.DeviceDpi > 0 ? form.DeviceDpi / 96.0 : 1.0;
        var (maxWidth, maxHeight) = fingerprint.ComputeClampedWindowMaximumSize(dpiScale);
        if (form.MinimumSize.Width > maxWidth || form.MinimumSize.Height > maxHeight)
        {
            form.MinimumSize = new System.Drawing.Size(
                Math.Min(form.MinimumSize.Width, maxWidth),
                Math.Min(form.MinimumSize.Height, maxHeight));
        }

        if (form.WindowState == System.Windows.Forms.FormWindowState.Maximized)
            form.WindowState = System.Windows.Forms.FormWindowState.Normal;

        form.MaximumSize = new System.Drawing.Size(maxWidth, maxHeight);
        var clampedWidth = Math.Min(form.Width, maxWidth);
        var clampedHeight = Math.Min(form.Height, maxHeight);
        if (form.Width != clampedWidth || form.Height != clampedHeight)
            form.Size = new System.Drawing.Size(clampedWidth, clampedHeight);
    }
}
