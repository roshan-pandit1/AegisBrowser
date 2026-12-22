using System.Reflection;
using AegisBrowser.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AegisBrowser;

internal sealed class WebView2StandardTab : IDisposable
{
    private readonly Form ownerForm;
    private readonly TabPage page;
    private readonly string profileName;
    private readonly string runtimeVersion;
    private readonly PrivacySession privacy;
    private readonly SessionHistoryService sessionHistory;
    private readonly PackageSmokeTrace? packageSmoke;
    private readonly bool letterboxing;
    private readonly bool disableWebGl;
    private readonly bool disableRemoteFonts;
    private readonly Func<ProfileProxyStatus> getProxyStatus;
    private readonly Func<string?>? getUpstreamProxyError;
    private readonly Action? onNavigationCompletedProxyRefresh;
    private readonly PrivacyConfiguration startupConfiguration;
    private QaRegionalSettings qaSettings;
    private readonly DeviceFingerprintProfile? deviceFingerprint;
    private readonly Action<string> reportStatus;
    private readonly Action<string> onCommittedUrl;
    private readonly Action<string> onTitleUpdated;
    private readonly Action onNavigationStateChanged;
    private readonly Func<Keys, bool> dispatchShortcut;
    private readonly Func<CoreWebView2Environment, string?, Task<WebView2StandardTab?>>? openNewWindowAsTabAsync;
    private readonly Action? requestCloseTab;
    private readonly Func<Task>? awaitBeforeExternalNavigationAsync;
    private readonly Func<QaRegionalSettings>? getLatestQaSettings;
    private readonly ProfileDiagnosticsLogger? diagnosticsLogger;
    private readonly Func<bool>? canCloseOnScriptRequest;
    private readonly Func<Task<CoreWebView2Environment>>? recreateEnvironmentAsync;
    private readonly bool isScriptOpenedTab;
    private readonly SemaphoreSlim regionalQaGate = new(1, 1);
    private WebView2 control = new();
    private readonly Guid historyTabId = Guid.NewGuid();
    private readonly List<WebView2PopupWindow> popups = [];

    private static readonly FieldInfo? ControllerField =
        typeof(WebView2).GetField("_coreWebView2Controller", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly TimeSpan MaxPreflightNavigationWait = TimeSpan.FromSeconds(5);

    private CoreWebView2? core;
    private CoreWebView2Controller? controller;
    private WebView2RegionalQa? regionalQa;
    private Action? detachCoreEvents;
    private Action? detachProcessFailedEvent;
    private bool trackedCtrlDown;
    private bool trackedShiftDown;
    private bool trackedAltDown;
    private uint suppressAltSystemKeyUpVk;
    private string pendingInitialUrl;
    private string? pendingMainFrameUrl;
    private bool pendingDiagnosticsMainFrame;
    private bool adoptedMainDocumentPending;
    private bool mainFrameDocumentUncommitted;
    private readonly HashSet<string> activeSubframeNavigationUrls = new(StringComparer.Ordinal);
    private long navigationRequestVersion;
    private bool nextNavigationIsReload;
    private bool recoveryNavigationInFlight;
    private string? stickyWarningNotice;
    private int consecutiveProcessFailures;
    private DateTimeOffset lastProcessFailureUtc = DateTimeOffset.MinValue;
    private bool recreatingControl;
    private ulong? activeNavigationId;
    private long activeHistoryGeneration;
    private string? committedHistoryUrl;
    private string displayedAddress = "";
    private bool isLoading;
    private bool closing;
    private bool disposed;

    internal WebView2StandardTab(
        Form ownerForm,
        TabPage page,
        string initialUrl,
        string profileName,
        string runtimeVersion,
        PrivacySession privacy,
        SessionHistoryService sessionHistory,
        PackageSmokeTrace? packageSmoke,
        bool letterboxing,
        bool disableWebGl,
        bool disableRemoteFonts,
        Func<ProfileProxyStatus> getProxyStatus,
        PrivacyConfiguration startupConfiguration,
        QaRegionalSettings qaSettings,
        DeviceFingerprintProfile? deviceFingerprint,
        Action<string> reportStatus,
        Action<string> onCommittedUrl,
        Action<string> onTitleUpdated,
        Action onNavigationStateChanged,
        Func<Keys, bool> dispatchShortcut,
        Func<string?>? getUpstreamProxyError = null,
        Action? onNavigationCompletedProxyRefresh = null,
        Func<CoreWebView2Environment, string?, Task<WebView2StandardTab?>>? openNewWindowAsTabAsync = null,
        Action? requestCloseTab = null,
        string? adoptedTargetUri = null,
        Func<Task>? awaitBeforeExternalNavigationAsync = null,
        Func<QaRegionalSettings>? getLatestQaSettings = null,
        ProfileDiagnosticsLogger? diagnosticsLogger = null,
        Func<bool>? canCloseOnScriptRequest = null,
        Func<Task<CoreWebView2Environment>>? recreateEnvironmentAsync = null)
    {
        this.ownerForm = ownerForm;
        this.page = page;
        pendingInitialUrl = initialUrl;
        this.profileName = profileName;
        this.runtimeVersion = runtimeVersion;
        this.privacy = privacy;
        this.sessionHistory = sessionHistory;
        this.packageSmoke = packageSmoke;
        this.letterboxing = letterboxing;
        this.disableWebGl = disableWebGl;
        this.disableRemoteFonts = disableRemoteFonts;
        this.getProxyStatus = getProxyStatus;
        this.getUpstreamProxyError = getUpstreamProxyError;
        this.onNavigationCompletedProxyRefresh = onNavigationCompletedProxyRefresh;
        this.startupConfiguration = startupConfiguration;
        this.qaSettings = qaSettings;
        this.deviceFingerprint = deviceFingerprint;
        this.reportStatus = reportStatus;
        this.onCommittedUrl = onCommittedUrl;
        this.onTitleUpdated = onTitleUpdated;
        this.onNavigationStateChanged = onNavigationStateChanged;
        this.dispatchShortcut = dispatchShortcut;
        this.openNewWindowAsTabAsync = openNewWindowAsTabAsync;
        this.requestCloseTab = requestCloseTab;
        this.awaitBeforeExternalNavigationAsync = awaitBeforeExternalNavigationAsync;
        this.getLatestQaSettings = getLatestQaSettings;
        this.diagnosticsLogger = diagnosticsLogger;
        this.canCloseOnScriptRequest = canCloseOnScriptRequest;
        this.recreateEnvironmentAsync = recreateEnvironmentAsync;
        isScriptOpenedTab = adoptedTargetUri is not null;

        if (adoptedTargetUri is not null)
        {
            adoptedMainDocumentPending = true;
            if (!string.IsNullOrWhiteSpace(adoptedTargetUri) &&
                !string.Equals(adoptedTargetUri, "about:blank", StringComparison.OrdinalIgnoreCase))
            {
                pendingMainFrameUrl = adoptedTargetUri;
                displayedAddress = adoptedTargetUri;
                isLoading = true;
            }
        }
        else if (!string.IsNullOrEmpty(initialUrl))
        {
            displayedAddress = initialUrl;
            isLoading = true;
        }

        if (letterboxing)
        {
            page.BackColor = Color.FromArgb(32, 37, 46);
            page.ClientSizeChanged += (_, _) => ResizeLetterbox();
            page.VisibleChanged += (_, _) => { if (page.Visible) ResizeLetterbox(); };
        }
        ConfigureControlShell(control);
    }

    private void ConfigureControlShell(WebView2 targetControl)
    {
        targetControl.Dock = letterboxing ? DockStyle.None : DockStyle.Fill;
        if (letterboxing)
            targetControl.Bounds = Rectangle.Empty;
        targetControl.ZoomFactorChanged += (_, _) =>
        {
            if (letterboxing) ResizeLetterbox();
            onNavigationStateChanged();
        };
        targetControl.KeyDown += (_, e) =>
        {
            if (!dispatchShortcut(e.KeyData)) return;
            e.Handled = true;
            e.SuppressKeyPress = true;
        };
    }

    internal Control View => control;
    internal CoreWebView2? CoreWebView2 => closing || disposed ? null : core;
    internal bool HasAcceleratorControllerHook => controller is not null;
    internal int AcceleratorEventsObservedCount { get; private set; }
    internal bool ProcessAcceleratorKey(
        CoreWebView2KeyEventKind keyEventKind,
        uint vk,
        bool isMenuKeyDown,
        bool alreadyHandled)
    {
        if (closing || disposed) return false;
        AcceleratorEventsObservedCount++;
        var isDown = keyEventKind is CoreWebView2KeyEventKind.KeyDown or CoreWebView2KeyEventKind.SystemKeyDown;
        if (vk is 0x11 or 0xA2 or 0xA3)
        {
            trackedCtrlDown = isDown;
            return false;
        }
        if (vk is 0x10 or 0xA0 or 0xA1)
        {
            trackedShiftDown = isDown;
            return false;
        }
        if (vk is 0x12 or 0xA4 or 0xA5)
        {
            trackedAltDown = isDown;
            return false;
        }

        if (keyEventKind == CoreWebView2KeyEventKind.SystemKeyUp && suppressAltSystemKeyUpVk == vk)
        {
            suppressAltSystemKeyUpVk = 0;
            return true;
        }

        if (alreadyHandled || !isDown)
            return false;

        var modifiers = Control.ModifierKeys;
        if (trackedCtrlDown) modifiers |= Keys.Control;
        if (trackedShiftDown) modifiers |= Keys.Shift;
        if (trackedAltDown || isMenuKeyDown)
            modifiers |= Keys.Alt;

        var keyData = ((Keys)vk) | modifiers;
        if (!dispatchShortcut(keyData))
            return false;

        if ((modifiers & Keys.Alt) != 0)
            suppressAltSystemKeyUpVk = vk;
        return true;
    }
    internal string Address => displayedAddress;
    internal bool IsLoading => isLoading;
    internal bool CanGoBack => !closing && !disposed && core?.CanGoBack == true;
    internal bool CanGoForward => !closing && !disposed && core?.CanGoForward == true;
    internal void RequestCloseTab() => requestCloseTab?.Invoke();

    internal double ZoomFactor
    {
        get
        {
            if (closing || disposed || control.IsDisposed) return 1.0;
            try
            {
                var factor = control.ZoomFactor;
                return double.IsFinite(factor) && factor > 0 ? factor : 1.0;
            }
            catch (Exception)
            {
                return 1.0;
            }
        }
    }

    internal bool SetZoomFactor(double factor)
    {
        if (closing || disposed || control.IsDisposed) return false;
        var clamped = Math.Clamp(factor, 0.25, 5.0);
        try
        {
            control.ZoomFactor = clamped;
            if (letterboxing) ResizeLetterbox();
            onNavigationStateChanged();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal async Task ReapplyAfterWindowAdoptionAsync()
    {
        await Task.Yield();
        if (!closing && !disposed && regionalQa is not null)
            await regionalQa.ReapplyMainFrameEmulationAsync();
    }

    internal async Task InitializeAsync(CoreWebView2Environment environment)
    {
        if (closing || disposed) return;
        await control.EnsureCoreWebView2Async(environment);
        if (closing || disposed || control.IsDisposed)
        {
            regionalQa?.Dispose();
            regionalQa = null;
            return;
        }

        var webView = control.CoreWebView2;
        controller = ControllerField?.GetValue(control) as CoreWebView2Controller;
        WireProcessFailedHandler(webView);
        ConfigureSettingsAndPolicies(webView);
        await regionalQaGate.WaitAsync();
        try
        {
            if (closing || disposed || control.IsDisposed)
                return;
            if (getLatestQaSettings is not null)
                qaSettings = getLatestQaSettings();
            regionalQa = await WebView2RegionalQa.ConfigureAsync(
                webView,
                qaSettings,
                () =>
                {
                    var currentUrl = ResolveCurrentUrlForDiagnostics(webView);
                    diagnosticsLogger?.LogCdpOrIsolationWarning(
                        "RegionalQaCallback",
                        "Isolation override callback invoked; preserving active WebView2 tab.",
                        currentUrl);
                    reportStatus("Warning: profile isolation reported a subtarget error; see webview2-diagnostics.log.");
                },
                diagnostic: (category, ex) =>
                {
                    var currentUrl = ResolveCurrentUrlForDiagnostics(webView);
                    diagnosticsLogger?.LogCdpOrIsolationWarning(
                        category,
                        $"{ex.GetType().Name}: {ex.Message}",
                        currentUrl);
                },
                deviceFingerprint: deviceFingerprint,
                runtimeVersion: runtimeVersion,
                sanitizeWebViewBrands: true,
                hideWebViewMarkers: true);
        }
        finally
        {
            regionalQaGate.Release();
        }
        if (closing || disposed || control.IsDisposed)
        {
            regionalQa?.Dispose();
            regionalQa = null;
            return;
        }
        core = webView;
        if (getLatestQaSettings is not null)
        {
            var latestQa = getLatestQaSettings();
            if (latestQa != qaSettings)
                await UpdateRegionalSettingsAsync(latestQa);
        }
        if (closing || disposed || control.IsDisposed)
        {
            regionalQa?.Dispose();
            regionalQa = null;
            core = null;
            return;
        }
        EnsureViewBoundsAndVisibility();

        var initial = pendingInitialUrl;
        pendingInitialUrl = "";
        if (!string.IsNullOrEmpty(initial))
        {
            Navigate(initial);
        }
        else if (!adoptedMainDocumentPending)
        {
            isLoading = false;
            onNavigationStateChanged();
        }
    }

    internal void EnsureViewBoundsAndVisibility()
    {
        if (closing || disposed || control.IsDisposed || page.IsDisposed)
            return;

        if (letterboxing)
        {
            ResizeLetterbox();
        }
        else if (control.Dock != DockStyle.Fill)
        {
            control.Dock = DockStyle.Fill;
        }

        var isSelectedPage = page.Parent is TabControl parentTabs && parentTabs.SelectedTab == page;
        if (isSelectedPage && controller is not null)
        {
            try
            {
                if (!controller.IsVisible)
                    controller.IsVisible = true;
                if (!letterboxing &&
                    control.ClientSize.Width > 0 &&
                    control.ClientSize.Height > 0 &&
                    controller.Bounds.Size != control.ClientSize)
                {
                    controller.Bounds = control.ClientRectangle;
                }
            }
            catch (Exception)
            {
            }
        }
    }

    internal void MarkInitializationFailed(string failureMessage)
    {
        isLoading = false;
        pendingInitialUrl = "";
        reportStatus(failureMessage);
        onNavigationStateChanged();
    }

    internal async Task UpdateRegionalSettingsAsync(QaRegionalSettings updatedSettings)
    {
        ArgumentNullException.ThrowIfNull(updatedSettings);
        qaSettings = updatedSettings;
        if (closing || disposed || core is null)
            return;
        await regionalQaGate.WaitAsync();
        try
        {
            qaSettings = updatedSettings;
            if (!closing && !disposed && regionalQa is not null)
                await regionalQa.UpdateRegionalSettingsAsync(updatedSettings, evaluateScriptsOnCurrentDocument: !isLoading);
        }
        finally
        {
            regionalQaGate.Release();
        }
    }

    internal void RefreshPrivacyConfiguration()
    {
        if (core is not null && !closing && !disposed)
            ApplyTrackingPrevention(core, privacy.Configuration);
        foreach (var popup in popups.ToArray())
            popup.RefreshPrivacyConfiguration();
    }

    internal void RefreshDiagnosticsIfActive()
    {
        if (closing || disposed || core is null || isLoading) return;
        if (WebView2ParityPolicy.IsDiagnosticsUrl(displayedAddress))
            Reload();
    }

    internal void Navigate(string url)
    {
        if (closing || disposed) return;
        if (!WebView2ParityPolicy.IsAllowedNavigation(url))
        {
            isLoading = false;
            reportStatus("Navigation blocked: unsupported scheme or embedded credentials.");
            onNavigationStateChanged();
            return;
        }
        var requestVersion = ++navigationRequestVersion;
        if (core is null)
        {
            pendingInitialUrl = url;
            displayedAddress = url;
            isLoading = true;
            reportStatus("Loading…");
            onNavigationStateChanged();
            return;
        }
        pendingInitialUrl = "";
        if (!WebView2ParityPolicy.IsDiagnosticsUrl(url) &&
            !string.Equals(url, "about:blank", StringComparison.OrdinalIgnoreCase) &&
            awaitBeforeExternalNavigationAsync is { } preflightGate)
        {
            var gateTask = preflightGate();
            if (!gateTask.IsCompleted)
            {
                displayedAddress = url;
                isLoading = true;
                reportStatus("Loading…");
                onNavigationStateChanged();
                _ = NavigateAfterPreflightAsync(url, gateTask, requestVersion);
                return;
            }
        }
        NavigateCore(url);
    }

    private async Task NavigateAfterPreflightAsync(string url, Task gateTask, long requestVersion)
    {
        try { await Task.WhenAny(gateTask, Task.Delay(MaxPreflightNavigationWait)); }
        catch { }
        if (closing || disposed || core is null || requestVersion != navigationRequestVersion)
            return;
        NavigateCore(url);
    }

    private void NavigateCore(string url)
    {
        if (closing || disposed || core is null) return;
        EnsureViewBoundsAndVisibility();
        if (!recoveryNavigationInFlight)
        {
            stickyWarningNotice = null;
            consecutiveProcessFailures = 0;
        }
        nextNavigationIsReload = false;
        activeSubframeNavigationUrls.Clear();
        pendingDiagnosticsMainFrame = WebView2ParityPolicy.IsDiagnosticsUrl(url);
        mainFrameDocumentUncommitted = !pendingDiagnosticsMainFrame;
        pendingMainFrameUrl = url;
        displayedAddress = url;
        isLoading = true;
        core.Navigate(url);
    }

    internal void Back()
    {
        if (CanGoBack)
        {
            navigationRequestVersion++;
            stickyWarningNotice = null;
            consecutiveProcessFailures = 0;
            nextNavigationIsReload = false;
            core!.GoBack();
        }
    }

    internal void Forward()
    {
        if (CanGoForward)
        {
            navigationRequestVersion++;
            stickyWarningNotice = null;
            consecutiveProcessFailures = 0;
            nextNavigationIsReload = false;
            core!.GoForward();
        }
    }

    internal void Reload()
    {
        if (closing || disposed || core is null) return;
        navigationRequestVersion++;
        if (!recoveryNavigationInFlight)
        {
            stickyWarningNotice = null;
            consecutiveProcessFailures = 0;
        }
        nextNavigationIsReload = true;
        activeSubframeNavigationUrls.Clear();
        pendingDiagnosticsMainFrame = WebView2ParityPolicy.IsDiagnosticsUrl(displayedAddress);
        mainFrameDocumentUncommitted = !pendingDiagnosticsMainFrame;
        pendingMainFrameUrl = displayedAddress;
        core.Reload();
    }

    internal void HardReload()
    {
        if (closing || disposed || core is null) return;
        navigationRequestVersion++;
        stickyWarningNotice = null;
        consecutiveProcessFailures = 0;
        nextNavigationIsReload = true;
        activeSubframeNavigationUrls.Clear();
        if (WebView2ParityPolicy.IsDiagnosticsUrl(displayedAddress))
        {
            pendingDiagnosticsMainFrame = true;
            mainFrameDocumentUncommitted = false;
            pendingMainFrameUrl = displayedAddress;
            core.Reload();
            return;
        }
        pendingDiagnosticsMainFrame = false;
        mainFrameDocumentUncommitted = true;
        pendingMainFrameUrl = displayedAddress;
        _ = HardReloadCoreAsync(core);
    }

    private static async Task HardReloadCoreAsync(CoreWebView2 target)
    {
        try
        {
            await target.CallDevToolsProtocolMethodAsync("Page.reload", "{\"ignoreCache\":true}");
        }
        catch (Exception)
        {
            try { target.Reload(); }
            catch (Exception) { }
        }
    }

    internal void Stop()
    {
        if (!closing && !disposed) core?.Stop();
    }

    internal void FocusView()
    {
        if (closing || disposed || control.IsDisposed) return;
        control.Focus();
        try { controller?.MoveFocus(CoreWebView2MoveFocusReason.Programmatic); }
        catch (Exception) { }
    }

    internal void ShowDevTools()
    {
        if (!closing && !disposed && core is not null)
        {
            try { core.OpenDevToolsWindow(); }
            catch (Exception) { reportStatus("Developer tools are unavailable in this runtime state."); }
        }
    }

    internal void CloseOwnedPopups()
    {
        closing = true;
        foreach (var popup in popups.ToArray())
        {
            try { if (!popup.IsDisposed) popup.Close(); }
            catch (Exception) { }
        }
        popups.Clear();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        closing = true;
        try { detachProcessFailedEvent?.Invoke(); }
        catch (Exception) { }
        detachProcessFailedEvent = null;
        try { detachCoreEvents?.Invoke(); }
        catch (Exception) { }
        detachCoreEvents = null;
        CloseOwnedPopups();
        sessionHistory.CloseTab(historyTabId);
        regionalQa?.Dispose();
        regionalQa = null;
        controller = null;
        core = null;
        if (!control.IsDisposed) control.Dispose();
    }

    private void ResizeLetterbox()
    {
        if (!letterboxing || page.IsDisposed || control.IsDisposed) return;
        var area = page.DisplayRectangle;
        double zoomLevel = 0;
        try
        {
            var factor = control.ZoomFactor;
            if (double.IsFinite(factor) && factor > 0)
                zoomLevel = Math.Log(factor, 1.2);
        }
        catch (Exception) { }
        var rect = ViewportLetterboxing.Calculate(Math.Max(0, area.Width), Math.Max(0, area.Height), zoomLevel);
        var bounds = new Rectangle(area.X + rect.X, area.Y + rect.Y, rect.Width, rect.Height);
        if (control.Bounds != bounds) control.Bounds = bounds;
    }

    private void ConfigureSettingsAndPolicies(CoreWebView2 webView)
    {
        webView.Settings.AreDevToolsEnabled = true;
        webView.Settings.AreHostObjectsAllowed = false;
        webView.Settings.IsWebMessageEnabled = false;
        webView.Settings.AreDefaultScriptDialogsEnabled = true;
        webView.Settings.AreBrowserAcceleratorKeysEnabled = false;
        webView.Settings.IsStatusBarEnabled = false;
        ApplyTrackingPrevention(webView, privacy.Configuration);
        RegisterResourceFilter(webView);

        EventHandler<CoreWebView2WebResourceRequestedEventArgs> onWebResourceRequested = (_, e) => HandleResourceRequest(webView, e);
        EventHandler<CoreWebView2NavigationStartingEventArgs> onNavigationStarting = (_, e) =>
        {
            var reload = nextNavigationIsReload;
            nextNavigationIsReload = false;
            if (!WebView2ParityPolicy.IsAllowedNavigation(e.Uri))
            {
                e.Cancel = true;
                pendingDiagnosticsMainFrame = false;
                mainFrameDocumentUncommitted = false;
                activeSubframeNavigationUrls.Clear();
                adoptedMainDocumentPending = false;
                isLoading = false;
                reportStatus("Navigation blocked: unsupported scheme or embedded credentials.");
                onNavigationStateChanged();
                return;
            }
            activeSubframeNavigationUrls.Clear();
            pendingDiagnosticsMainFrame = WebView2ParityPolicy.IsDiagnosticsUrl(e.Uri);
            mainFrameDocumentUncommitted = !pendingDiagnosticsMainFrame;
            pendingMainFrameUrl = e.Uri;
            activeNavigationId = e.NavigationId;
            activeHistoryGeneration = sessionHistory.BeginNavigation(historyTabId, reload);
            committedHistoryUrl = SessionHistoryService.TrySanitizeUrl(e.Uri, out var sanitized) ? sanitized : null;
            displayedAddress = e.Uri;
            isLoading = true;
            onCommittedUrl(e.Uri);
            if (packageSmoke?.Matches(e.Uri) == true) packageSmoke.Record("navigation_start");
            if (regionalQa is not null)
                _ = regionalQa.ReapplyMainFrameEmulationAsync();
            reportStatus(stickyWarningNotice ?? "Loading…");
            onNavigationStateChanged();
        };

        EventHandler<CoreWebView2ContentLoadingEventArgs> onContentLoading = (_, _) =>
        {
            if (closing || disposed) return;
            mainFrameDocumentUncommitted = false;
        };

        EventHandler<CoreWebView2SourceChangedEventArgs> onSourceChanged = (_, _) =>
        {
            if (closing || disposed) return;
            var source = webView.Source;
            if (!string.IsNullOrEmpty(source))
            {
                displayedAddress = source;
                onCommittedUrl(source);
            }
            onNavigationStateChanged();
        };

        EventHandler<CoreWebView2NavigationCompletedEventArgs> onNavigationCompleted = (_, e) =>
        {
            if (closing || disposed) return;
            if (activeNavigationId.HasValue && e.NavigationId != activeNavigationId.Value)
            {
                // Ignore stale completion events from an earlier navigation that was already
                // superseded by a rapid redirect or new address submission.
                return;
            }
            isLoading = false;
            pendingDiagnosticsMainFrame = false;
            mainFrameDocumentUncommitted = false;
            activeSubframeNavigationUrls.Clear();
            adoptedMainDocumentPending = false;
            var currentUrl = webView.Source;
            if (!string.IsNullOrEmpty(currentUrl))
            {
                displayedAddress = currentUrl;
                onCommittedUrl(currentUrl);
            }
            if (activeNavigationId == e.NavigationId)
            {
                if (e.IsSuccess && committedHistoryUrl is not null)
                {
                    var finalUrl = SessionHistoryService.TrySanitizeUrl(currentUrl, out var sanitized) ? sanitized : committedHistoryUrl;
                    if (sessionHistory.CompleteNavigation(historyTabId, activeHistoryGeneration, finalUrl, e.HttpStatusCode))
                    {
                        var docTitle = webView.DocumentTitle;
                        if (!string.IsNullOrWhiteSpace(docTitle))
                            sessionHistory.UpdateTitle(historyTabId, activeHistoryGeneration, docTitle);
                    }
                }
                else
                {
                    sessionHistory.FailNavigation(historyTabId, activeHistoryGeneration);
                }
            }

            if (packageSmoke?.Matches(currentUrl) == true)
            {
                if (e.IsSuccess)
                {
                    packageSmoke.Record("navigation_finish", e.HttpStatusCode.ToString());
                    if (PackageSmokeTrace.IsHttpControl(currentUrl))
                        packageSmoke.Record("http_ui_settled");
                }
                else
                {
                    packageSmoke.Record("navigation_error", e.WebErrorStatus.ToString());
                }
            }

            var wasRecoveryNavigation = recoveryNavigationInFlight;
            recoveryNavigationInFlight = false;
            var proxyStatusNow = getProxyStatus();
            var upstreamProxyError = getUpstreamProxyError?.Invoke();
            if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
            {
                if (!string.IsNullOrWhiteSpace(stickyWarningNotice))
                    reportStatus(stickyWarningNotice);
                else if (proxyStatusNow.IsFailClosed && !string.IsNullOrWhiteSpace(proxyStatusNow.ErrorMessage))
                    reportStatus($"Proxy fail-closed (502 Bad Gateway — {proxyStatusNow.ErrorMessage}) at {BrowserPolicy.DisplayOrigin(currentUrl)}.");
                else if (!string.IsNullOrWhiteSpace(upstreamProxyError))
                    reportStatus($"Proxy error ({upstreamProxyError}) at {BrowserPolicy.DisplayOrigin(currentUrl)}. Check proxy settings or reload to retry.");
                else
                    reportStatus($"Load failed: {e.WebErrorStatus} at {BrowserPolicy.DisplayOrigin(currentUrl)}. Reload to retry.");
            }
            else if (e.HttpStatusCode >= 400)
            {
                if (e.HttpStatusCode == 502 && !string.IsNullOrWhiteSpace(upstreamProxyError))
                    reportStatus($"Proxy error ({upstreamProxyError}) from {BrowserPolicy.DisplayOrigin(currentUrl)}. Check proxy settings or reload to retry.");
                else
                    reportStatus($"HTTP {e.HttpStatusCode} from {BrowserPolicy.DisplayOrigin(currentUrl)}. Reload to retry.");
            }
            else if (wasRecoveryNavigation && !string.IsNullOrWhiteSpace(stickyWarningNotice))
            {
                reportStatus(stickyWarningNotice);
            }
            else if (!string.IsNullOrWhiteSpace(stickyWarningNotice))
            {
                reportStatus(stickyWarningNotice);
            }
            else
            {
                reportStatus("Ready");
            }
            onNavigationCompletedProxyRefresh?.Invoke();

            if (letterboxing) ResizeLetterbox();
            if (regionalQa is not null)
                _ = regionalQa.ReapplyMainFrameEmulationAsync();
            onNavigationStateChanged();
        };

        EventHandler<object> onDocumentTitleChanged = (_, _) =>
        {
            if (closing || disposed) return;
            var title = webView.DocumentTitle;
            onTitleUpdated(title);
            if (!string.IsNullOrWhiteSpace(title))
                sessionHistory.UpdateTitle(historyTabId, activeHistoryGeneration, title);
        };

        EventHandler<CoreWebView2NavigationStartingEventArgs> onFrameNavigationStarting = (_, e) =>
        {
            if (WebView2ParityPolicy.IsDiagnosticsUrl(e.Uri) || !WebView2ParityPolicy.IsAllowedSubframeNavigation(e.Uri))
            {
                e.Cancel = true;
            }
            else if (!string.IsNullOrEmpty(e.Uri))
            {
                activeSubframeNavigationUrls.Add(e.Uri);
            }
        };

        EventHandler<CoreWebView2PermissionRequestedEventArgs> onPermissionRequested = (_, e) =>
        {
            var result = WebView2ParityPolicy.EvaluatePermission(e.PermissionKind.ToString(), e.Uri, webView.Source);
            e.SavesInProfile = result.SavesInProfile;
            if (result.Decision == WebView2PermissionDecision.Prompt)
            {
                e.State = CoreWebView2PermissionState.Default;
            }
            else
            {
                e.State = CoreWebView2PermissionState.Deny;
                e.Handled = true;
            }
            reportStatus(result.StatusMessage);
        };

        EventHandler<CoreWebView2FrameCreatedEventArgs> onFrameCreated = (_, frameArgs) =>
        {
            var frame = frameArgs.Frame;
            string? frameUri = null;
            frame.NavigationStarting += (_, navArgs) =>
            {
                if (WebView2ParityPolicy.IsDiagnosticsUrl(navArgs.Uri) || !WebView2ParityPolicy.IsAllowedSubframeNavigation(navArgs.Uri))
                {
                    navArgs.Cancel = true;
                }
                else
                {
                    frameUri = navArgs.Uri;
                    if (!string.IsNullOrEmpty(navArgs.Uri))
                        activeSubframeNavigationUrls.Add(navArgs.Uri);
                }
            };
            frame.PermissionRequested += (_, permArgs) =>
            {
                var effectiveUri = !string.IsNullOrEmpty(frameUri) ? frameUri : permArgs.Uri;
                var result = WebView2ParityPolicy.EvaluatePermission(permArgs.PermissionKind.ToString(), effectiveUri, webView.Source);
                if (result.Decision == WebView2PermissionDecision.Prompt)
                {
                    permArgs.State = CoreWebView2PermissionState.Default;
                }
                else
                {
                    permArgs.State = CoreWebView2PermissionState.Deny;
                    permArgs.Handled = true;
                }
                reportStatus(result.StatusMessage);
            };
        };

        EventHandler<CoreWebView2DownloadStartingEventArgs> onDownloadStarting = (_, e) =>
        {
            var decision = WebView2ParityPolicy.EvaluateDownload();
            e.Cancel = decision.Cancel;
            e.Handled = decision.Handled;
            reportStatus(decision.StatusMessage);
        };

        EventHandler<CoreWebView2LaunchingExternalUriSchemeEventArgs> onLaunchingExternalUriScheme = (_, e) =>
        {
            e.Cancel = true;
            reportStatus("External application launch blocked.");
        };

        EventHandler<object> onWindowCloseRequested = (_, _) =>
        {
            if (closing || disposed) return;
            var allowScriptClose = isScriptOpenedTab && (canCloseOnScriptRequest?.Invoke() ?? true);
            if (!allowScriptClose)
            {
                var currentUrl = ResolveCurrentUrlForDiagnostics(webView);
                var tabContext = isScriptOpenedTab ? "last-remaining-tab" : "main-tab";
                diagnosticsLogger?.LogWindowCloseBlocked(currentUrl, tabContext);
                var originText = string.IsNullOrWhiteSpace(currentUrl)
                    ? "current page"
                    : BrowserPolicy.DisplayOrigin(currentUrl);
                var blockedMsg = $"Blocked script window.close() on main tab ({originText}).";
                stickyWarningNotice = blockedMsg;
                reportStatus(blockedMsg);
                return;
            }
            requestCloseTab?.Invoke();
        };

        EventHandler<CoreWebView2NewWindowRequestedEventArgs> onNewWindowRequested = async (_, e) =>
        {
            if (openNewWindowAsTabAsync is not null)
            {
                var allowedTarget = !(closing || disposed) &&
                    !WebView2ParityPolicy.IsDiagnosticsUrl(e.Uri ?? "") &&
                    (string.IsNullOrEmpty(e.Uri) ||
                     string.Equals(e.Uri, "about:blank", StringComparison.OrdinalIgnoreCase) ||
                     BrowserPolicy.IsWebUrl(e.Uri));
                if (!allowedTarget)
                {
                    e.Handled = true;
                    reportStatus(WebView2ParityPolicy.EvaluatePopup(e.Uri, e.IsUserInitiated, closing || disposed).StatusMessage);
                    return;
                }

                var deferral = e.GetDeferral();
                WebView2StandardTab? childTab = null;
                var adopted = false;
                try
                {
                    childTab = await openNewWindowAsTabAsync(webView.Environment, e.Uri);
                    if (closing || disposed || childTab is null || childTab.closing || childTab.disposed || childTab.CoreWebView2 is null)
                    {
                        e.Handled = true;
                        childTab?.RequestCloseTab();
                        return;
                    }

                    e.NewWindow = childTab.CoreWebView2;
                    e.Handled = true;
                    adopted = true;
                }
                catch (Exception ex)
                {
                    e.Handled = true;
                    childTab?.RequestCloseTab();
                    reportStatus("New tab could not be opened: " + ex.GetType().Name);
                }
                finally
                {
                    deferral.Complete();
                }
                if (adopted && childTab is not null)
                    _ = childTab.ReapplyAfterWindowAdoptionAsync();
                return;
            }

            var decision = WebView2ParityPolicy.EvaluatePopup(e.Uri, e.IsUserInitiated, closing || disposed);
            if (!decision.Allowed)
            {
                e.Handled = true;
                reportStatus(decision.StatusMessage);
                return;
            }
            CoreWebView2Deferral? fallbackDeferral = null;
            WebView2PopupWindow? popup = null;
            try
            {
                fallbackDeferral = e.GetDeferral();
                popup = new WebView2PopupWindow(
                    ownerForm,
                    webView.Environment,
                    e.Uri,
                    profileName,
                    runtimeVersion,
                    privacy,
                    sessionHistory,
                    disableWebGl,
                    disableRemoteFonts,
                    qaSettings,
                    reportStatus);
                popups.Add(popup);
                popup.FormClosed += (_, _) => popups.Remove(popup);
                popup.Show(ownerForm);
                await popup.InitializeAsync();
                if (closing || disposed || popup.IsDisposed || popup.Core is null)
                {
                    e.Handled = true;
                    popup.Close();
                    return;
                }
                e.NewWindow = popup.Core;
                e.Handled = true;
            }
            catch (Exception ex)
            {
                e.Handled = true;
                popup?.Close();
                reportStatus("Popup could not be opened: " + ex.GetType().Name);
            }
            finally
            {
                fallbackDeferral?.Complete();
            }
        };

        EventHandler<CoreWebView2AcceleratorKeyPressedEventArgs>? onAcceleratorKeyPressed = null;
        EventHandler<object>? onControllerLostFocus = null;
        var attachedController = controller;
        if (attachedController is not null)
        {
            onControllerLostFocus = (_, _) =>
            {
                trackedCtrlDown = false;
                trackedShiftDown = false;
                trackedAltDown = false;
                suppressAltSystemKeyUpVk = 0;
            };
            onAcceleratorKeyPressed = (_, e) =>
            {
                if (ProcessAcceleratorKey(
                        e.KeyEventKind,
                        e.VirtualKey,
                        e.PhysicalKeyStatus.IsMenuKeyDown != 0,
                        e.Handled))
                {
                    e.Handled = true;
                }
            };
            attachedController.AcceleratorKeyPressed += onAcceleratorKeyPressed;
            attachedController.LostFocus += onControllerLostFocus;
        }

        webView.WebResourceRequested += onWebResourceRequested;
        webView.NavigationStarting += onNavigationStarting;
        webView.ContentLoading += onContentLoading;
        webView.SourceChanged += onSourceChanged;
        webView.NavigationCompleted += onNavigationCompleted;
        webView.DocumentTitleChanged += onDocumentTitleChanged;
        webView.FrameNavigationStarting += onFrameNavigationStarting;
        webView.PermissionRequested += onPermissionRequested;
        webView.FrameCreated += onFrameCreated;
        webView.DownloadStarting += onDownloadStarting;
        webView.LaunchingExternalUriScheme += onLaunchingExternalUriScheme;
        webView.WindowCloseRequested += onWindowCloseRequested;
        webView.NewWindowRequested += onNewWindowRequested;

        detachCoreEvents = () =>
        {
            if (attachedController is not null)
            {
                if (onAcceleratorKeyPressed is not null)
                    attachedController.AcceleratorKeyPressed -= onAcceleratorKeyPressed;
                if (onControllerLostFocus is not null)
                    attachedController.LostFocus -= onControllerLostFocus;
            }
            webView.WebResourceRequested -= onWebResourceRequested;
            webView.NavigationStarting -= onNavigationStarting;
            webView.ContentLoading -= onContentLoading;
            webView.SourceChanged -= onSourceChanged;
            webView.NavigationCompleted -= onNavigationCompleted;
            webView.DocumentTitleChanged -= onDocumentTitleChanged;
            webView.FrameNavigationStarting -= onFrameNavigationStarting;
            webView.PermissionRequested -= onPermissionRequested;
            webView.FrameCreated -= onFrameCreated;
            webView.DownloadStarting -= onDownloadStarting;
            webView.LaunchingExternalUriScheme -= onLaunchingExternalUriScheme;
            webView.WindowCloseRequested -= onWindowCloseRequested;
            webView.NewWindowRequested -= onNewWindowRequested;
        };
    }

    private void WireProcessFailedHandler(CoreWebView2 webView)
    {
        try { detachProcessFailedEvent?.Invoke(); }
        catch (Exception) { }
        detachProcessFailedEvent = null;

        EventHandler<CoreWebView2ProcessFailedEventArgs> onProcessFailed = (_, e) => HandleProcessFailed(webView, e);
        webView.ProcessFailed += onProcessFailed;
        detachProcessFailedEvent = () =>
        {
            try { webView.ProcessFailed -= onProcessFailed; }
            catch (Exception) { }
        };
    }

    private string? ResolveCurrentUrlForDiagnostics(CoreWebView2? webView)
    {
        if (!string.IsNullOrWhiteSpace(displayedAddress) && !string.Equals(displayedAddress, "about:blank", StringComparison.OrdinalIgnoreCase))
            return displayedAddress;
        if (!string.IsNullOrWhiteSpace(pendingMainFrameUrl))
            return pendingMainFrameUrl;
        if (webView is not null)
        {
            try
            {
                var src = webView.Source;
                if (!string.IsNullOrWhiteSpace(src))
                    return src;
            }
            catch (Exception)
            {
            }
        }
        return string.IsNullOrWhiteSpace(displayedAddress) ? null : displayedAddress;
    }

    private void HandleProcessFailed(CoreWebView2? webView, CoreWebView2ProcessFailedEventArgs e)
    {
        var kind = e.ProcessFailedKind;
        string reasonText;
        try { reasonText = e.Reason.ToString(); }
        catch (Exception) { reasonText = "Unknown"; }

        int exitCode;
        try { exitCode = e.ExitCode; }
        catch (Exception) { exitCode = 0; }

        string? processDesc = null;
        try { processDesc = e.ProcessDescription; }
        catch (Exception) { }

        HandleProcessFailedCore(webView, kind, reasonText, exitCode, processDesc);
    }

    internal void HandleProcessFailedCore(
        CoreWebView2? webView,
        CoreWebView2ProcessFailedKind kind,
        string reasonText,
        int exitCode,
        string? processDescription = null)
    {
        if (closing || disposed) return;

        isLoading = false;
        var currentUrl = ResolveCurrentUrlForDiagnostics(webView ?? core);
        var originLabel = string.IsNullOrWhiteSpace(currentUrl)
            ? "current tab"
            : BrowserPolicy.DisplayOrigin(currentUrl);

        var now = DateTimeOffset.UtcNow;
        var isRecoverableFailure = kind is CoreWebView2ProcessFailedKind.RenderProcessExited
            or CoreWebView2ProcessFailedKind.FrameRenderProcessExited
            or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive
            or CoreWebView2ProcessFailedKind.BrowserProcessExited;

        if (isRecoverableFailure)
        {
            if ((now - lastProcessFailureUtc) > TimeSpan.FromSeconds(20))
                consecutiveProcessFailures = 0;
            consecutiveProcessFailures++;
            lastProcessFailureUtc = now;
        }

        string recoveryAction;
        if (kind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.FrameRenderProcessExited)
        {
            recoveryAction = consecutiveProcessFailures <= 2 ? "AutoReload" : "FallbackRecoveryNotice";
        }
        else if (kind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
        {
            recoveryAction = consecutiveProcessFailures == 1
                ? "StopAndReload"
                : (consecutiveProcessFailures == 2 ? "RecreateWebView" : "FallbackRecoveryNotice");
        }
        else if (kind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
        {
            recoveryAction = consecutiveProcessFailures <= 2 ? "RecreateWebView" : "ManualReloadRequired";
        }
        else
        {
            recoveryAction = "ObserveOnly";
        }

        diagnosticsLogger?.LogProcessFailed(
            kind.ToString(),
            reasonText,
            exitCode,
            currentUrl,
            processDescription,
            recoveryAction);

        if (!isRecoverableFailure)
        {
            var subprocNotice = $"WebView2 subprocess restarted ({kind}, reason: {reasonText}, exit code: {exitCode}) at {originLabel}.";
            stickyWarningNotice = subprocNotice;
            reportStatus(subprocNotice);
            onNavigationStateChanged();
            return;
        }

        if (kind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
        {
            var exitWarning = consecutiveProcessFailures <= 2
                ? $"Browser process exited ({kind}, reason: {reasonText}, exit code: {exitCode}) at {originLabel} — recovering tab…"
                : $"Browser process exited repeatedly ({kind}, reason: {reasonText}, exit code: {exitCode}) at {originLabel}. Reload (Ctrl+R) to retry.";
            stickyWarningNotice = exitWarning;
            onTitleUpdated(consecutiveProcessFailures <= 2 ? "Recovering tab…" : "Browser stopped");
            reportStatus(exitWarning);
            onNavigationStateChanged();
            if (consecutiveProcessFailures <= 2)
                _ = RecreateControlAndRecoverAsync(currentUrl, kind, reasonText, exitCode, originLabel);
            return;
        }

        if (kind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive && consecutiveProcessFailures == 2)
        {
            var hangWarning = $"Renderer unresponsive ({kind}, reason: {reasonText}, exit code: {exitCode}) at {originLabel} — recreating tab view…";
            stickyWarningNotice = hangWarning;
            onTitleUpdated("Recovering tab…");
            reportStatus(hangWarning);
            onNavigationStateChanged();
            _ = RecreateControlAndRecoverAsync(currentUrl, kind, reasonText, exitCode, originLabel);
            return;
        }

        if (consecutiveProcessFailures > 2)
        {
            var repeatedWarning = $"Renderer failed repeatedly ({kind}, reason: {reasonText}, exit code: {exitCode}) at {originLabel}. Press Ctrl+R to retry.";
            stickyWarningNotice = repeatedWarning;
            onTitleUpdated("Tab paused after crash");
            reportStatus(repeatedWarning);
            onNavigationStateChanged();
            TryRenderProcessFailedFallbackNotice(webView ?? core, kind, reasonText, exitCode, currentUrl);
            return;
        }

        var recoveringWarning = $"Renderer warning ({kind}, reason: {reasonText}, exit code: {exitCode}) at {originLabel} — recovering tab…";
        stickyWarningNotice = recoveringWarning;
        onTitleUpdated("Recovering tab…");
        reportStatus(recoveringWarning);
        onNavigationStateChanged();
        _ = RecoverRendererInPlaceAsync(webView ?? core, kind, reasonText, exitCode, currentUrl, originLabel);
    }

    private async Task RecoverRendererInPlaceAsync(
        CoreWebView2? targetWebView,
        CoreWebView2ProcessFailedKind kind,
        string reasonText,
        int exitCode,
        string? recoveryUrl,
        string originLabel)
    {
        await Task.Yield();
        if (closing || disposed || targetWebView is null || !ReferenceEquals(targetWebView, core))
            return;

        var targetUrl = !string.IsNullOrWhiteSpace(recoveryUrl) &&
                        !string.Equals(recoveryUrl, "about:blank", StringComparison.OrdinalIgnoreCase) &&
                        WebView2ParityPolicy.IsAllowedNavigation(recoveryUrl)
            ? recoveryUrl
            : BrowserPolicy.DiagnosticsUrl;

        try
        {
            if (kind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
            {
                try { targetWebView.Stop(); }
                catch (Exception) { }
            }

            if (closing || disposed || !ReferenceEquals(targetWebView, core))
                return;

            // Navigate immediately to spawn a fresh renderer process; NavigationStarting and
            // NavigationCompleted re-assert CDP main-frame emulation on the new renderer.
            stickyWarningNotice = $"Recovered from {kind} (reason: {reasonText}, exit code: {exitCode}) at {originLabel}.";
            recoveryNavigationInFlight = true;
            displayedAddress = targetUrl;
            if (WebView2ParityPolicy.IsDiagnosticsUrl(targetUrl))
                pendingDiagnosticsMainFrame = true;
            pendingMainFrameUrl = targetUrl;
            targetWebView.Navigate(targetUrl);
        }
        catch (Exception ex)
        {
            recoveryNavigationInFlight = false;
            diagnosticsLogger?.LogCdpOrIsolationWarning(
                "ProcessFailedRecovery",
                $"{ex.GetType().Name}: {ex.Message}",
                targetUrl);
            if (!closing && !disposed)
                await RecreateControlAndRecoverAsync(targetUrl, kind, reasonText, exitCode, originLabel);
        }
    }

    private async Task RecreateControlAndRecoverAsync(
        string? recoveryUrl,
        CoreWebView2ProcessFailedKind kind,
        string reasonText,
        int exitCode,
        string originLabel)
    {
        if (closing || disposed || recreatingControl || recreateEnvironmentAsync is null || page.IsDisposed)
            return;

        recreatingControl = true;
        var targetUrl = !string.IsNullOrWhiteSpace(recoveryUrl) &&
                        !string.Equals(recoveryUrl, "about:blank", StringComparison.OrdinalIgnoreCase) &&
                        WebView2ParityPolicy.IsAllowedNavigation(recoveryUrl)
            ? recoveryUrl
            : BrowserPolicy.DiagnosticsUrl;

        try
        {
            await Task.Yield();
            if (closing || disposed || page.IsDisposed) return;

            var oldControl = control;
            try { detachProcessFailedEvent?.Invoke(); } catch (Exception) { }
            detachProcessFailedEvent = null;
            try { detachCoreEvents?.Invoke(); } catch (Exception) { }
            detachCoreEvents = null;
            regionalQa?.Dispose();
            regionalQa = null;
            controller = null;
            core = null;

            var replacement = new WebView2();
            ConfigureControlShell(replacement);
            control = replacement;
            page.Controls.Add(replacement);
            if (page.Controls.Contains(oldControl))
                page.Controls.Remove(oldControl);
            if (!oldControl.IsDisposed)
                oldControl.Dispose();

            if (!page.IsHandleCreated) _ = page.Handle;
            if (!replacement.IsHandleCreated) _ = replacement.Handle;

            stickyWarningNotice = $"Recovered from {kind} (reason: {reasonText}, exit code: {exitCode}) at {originLabel}.";
            recoveryNavigationInFlight = true;
            pendingInitialUrl = targetUrl;
            displayedAddress = targetUrl;

            var freshEnvironment = await recreateEnvironmentAsync();
            if (closing || disposed || page.IsDisposed) return;
            await InitializeAsync(freshEnvironment);
        }
        catch (Exception ex)
        {
            recoveryNavigationInFlight = false;
            diagnosticsLogger?.LogCdpOrIsolationWarning(
                "ProcessFailedControlRecreate",
                $"{ex.GetType().Name}: {ex.Message}",
                targetUrl);
            var failMsg = $"Tab recovery failed after {kind} (reason: {reasonText}, exit code: {exitCode}): {ex.GetType().Name}.";
            stickyWarningNotice = failMsg;
            reportStatus(failMsg);
        }
        finally
        {
            recreatingControl = false;
        }
    }

    private void TryRenderProcessFailedFallbackNotice(
        CoreWebView2? targetWebView,
        CoreWebView2ProcessFailedKind kind,
        string reasonText,
        int exitCode,
        string? rawUrl)
    {
        if (closing || disposed || targetWebView is null) return;
        try
        {
            var safeKind = System.Net.WebUtility.HtmlEncode(kind.ToString());
            var safeReason = System.Net.WebUtility.HtmlEncode(reasonText);
            var safeUrl = System.Net.WebUtility.HtmlEncode(ProfileDiagnosticsLogger.SanitizeUrl(rawUrl));
            var html = $$"""
                <!doctype html>
                <html lang="en">
                <head>
                <meta charset="utf-8">
                <title>Tab paused after repeated crash</title>
                <style>
                body { background:#181d26; color:#e6edf7; font-family:"Segoe UI",system-ui,sans-serif; margin:0; padding:48px 32px; }
                .card { max-width:640px; margin:0 auto; background:#222936; border:1px solid #364156; border-radius:8px; padding:24px 28px; }
                h1 { font-size:18px; margin:0 0 12px; color:#ffcf70; }
                p { font-size:14px; line-height:1.5; margin:8px 0; color:#c8d3e3; }
                code { background:#141820; padding:2px 6px; border-radius:4px; color:#9ecbff; word-break:break-all; }
                </style>
                </head>
                <body>
                <div class="card">
                  <h1>Renderer stopped repeatedly</h1>
                  <p>Aegis Browser paused automatic reload to prevent a crash loop and logged details to <code>webview2-diagnostics.log</code>.</p>
                  <p>Kind: <code>{{safeKind}}</code> &bull; Reason: <code>{{safeReason}}</code> &bull; Exit code: <code>{{exitCode}}</code></p>
                  <p>URL: <code>{{safeUrl}}</code></p>
                  <p>Press <strong>Ctrl+R</strong> or click <strong>Reload</strong> in the toolbar to try loading this page again.</p>
                </div>
                </body>
                </html>
                """;
            recoveryNavigationInFlight = true;
            targetWebView.NavigateToString(html);
        }
        catch (Exception)
        {
            recoveryNavigationInFlight = false;
        }
    }

    private void HandleResourceRequest(CoreWebView2 webView, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var isDiagnosticsReq = WebView2ParityPolicy.IsDiagnosticsUrl(e.Request.Uri);
        var isUncommittedRedirectMainFrame = !isDiagnosticsReq &&
            mainFrameDocumentUncommitted &&
            !activeSubframeNavigationUrls.Contains(e.Request.Uri);
        bool isMainFrame = e.ResourceContext == CoreWebView2WebResourceContext.Document &&
            ((pendingDiagnosticsMainFrame && isDiagnosticsReq) ||
             (!isDiagnosticsReq &&
              (adoptedMainDocumentPending ||
               isUncommittedRedirectMainFrame ||
               (!string.IsNullOrEmpty(pendingMainFrameUrl) && string.Equals(e.Request.Uri, pendingMainFrameUrl, StringComparison.Ordinal)))));
        if (isMainFrame && !isDiagnosticsReq)
            pendingMainFrameUrl = e.Request.Uri;

        var topUrl = isMainFrame ? e.Request.Uri : (string.IsNullOrEmpty(webView.Source) ? pendingMainFrameUrl : webView.Source);
        var initiator = ExtractInitiatorHeader(e.Request.Headers);
        var surface = WebView2ParityPolicy.BuildPrivacySurfaceSummary(startupConfiguration);
        var evaluation = WebView2ParityPolicy.EvaluateResourceRequest(
            e.Request.Uri,
            e.Request.Method,
            topUrl,
            e.ResourceContext.ToString(),
            isMainFrame,
            disableRemoteFonts,
            privacy.Evaluate,
            initiator);

        if (evaluation.Action == WebView2ResourceAction.ServeDiagnostics)
        {
            pendingDiagnosticsMainFrame = false;
            var currentProxy = getProxyStatus();
            var upstreamErr = getUpstreamProxyError?.Invoke();
            var boundaryText = !string.IsNullOrWhiteSpace(upstreamErr)
                ? $"{currentProxy.ProxyBoundaryText} · Last upstream error: {upstreamErr}"
                : currentProxy.ProxyBoundaryText;
            var body = DiagnosticsDocument.RenderWebView2Utf8(
                profileName,
                webView.Environment.BrowserVersionString ?? runtimeVersion,
                startupConfiguration,
                surface.TrackingLevel,
                letterboxing,
                disableWebGl,
                disableRemoteFonts,
                currentProxy.ProxyModeText,
                boundaryText);
            e.Response = webView.Environment.CreateWebResourceResponse(
                new MemoryStream(body),
                200,
                "OK",
                "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nContent-Security-Policy: " +
                DiagnosticsDocument.ContentSecurityPolicy + "\r\n");
        }
        else if (evaluation.Action == WebView2ResourceAction.Block)
        {
            e.Response = webView.Environment.CreateWebResourceResponse(
                Stream.Null,
                403,
                "Forbidden",
                "Content-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\n");
        }
        else if (evaluation.Action == WebView2ResourceAction.Allow && !isDiagnosticsReq)
        {
            EnforceOutboundStealthHeaders(webView, e.Request.Headers);
        }
    }

    private void EnforceOutboundStealthHeaders(CoreWebView2 webView, CoreWebView2HttpRequestHeaders headers)
    {
        try
        {
            foreach (var proxyRevealHeader in LoopbackProxyGateway.StrippedProxyRevealHeaderNames)
            {
                if (headers.Contains(proxyRevealHeader))
                    headers.RemoveHeader(proxyRevealHeader);
            }

            var activeQa = getLatestQaSettings?.Invoke() ?? qaSettings;
            var expectedAcceptLang = activeQa.QaAcceptLanguage ?? activeQa.QaLocale;
            if (!string.IsNullOrWhiteSpace(expectedAcceptLang))
            {
                headers.SetHeader("Accept-Language", expectedAcceptLang);
            }

            var liveVer = webView.Environment?.BrowserVersionString ?? runtimeVersion;
            var major = DeviceFingerprintProfile.ResolveMajorVersion(liveVer);
            if (headers.Contains("Sec-CH-UA"))
            {
                var currentCh = headers.GetHeader("Sec-CH-UA");
                if (currentCh.Contains("WebView", StringComparison.OrdinalIgnoreCase) ||
                    currentCh.Contains("Headless", StringComparison.OrdinalIgnoreCase) ||
                    currentCh.Contains("AegisBrowser", StringComparison.OrdinalIgnoreCase))
                {
                    headers.SetHeader("Sec-CH-UA", DeviceFingerprintProtocol.BuildCleanSecChUaHeader(major, deviceFingerprint));
                }
            }
            if (headers.Contains("Sec-CH-UA-Full-Version-List"))
            {
                var currentFullCh = headers.GetHeader("Sec-CH-UA-Full-Version-List");
                if (currentFullCh.Contains("WebView", StringComparison.OrdinalIgnoreCase) ||
                    currentFullCh.Contains("Headless", StringComparison.OrdinalIgnoreCase) ||
                    currentFullCh.Contains("AegisBrowser", StringComparison.OrdinalIgnoreCase))
                {
                    headers.SetHeader(
                        "Sec-CH-UA-Full-Version-List",
                        DeviceFingerprintProtocol.BuildCleanSecChUaFullVersionListHeader(major, liveVer, deviceFingerprint));
                }
            }
        }
        catch (Exception)
        {
        }
    }

    internal static void ApplyTrackingPrevention(CoreWebView2 webView, PrivacyConfiguration configuration)
    {
        try
        {
            var summary = WebView2ParityPolicy.BuildPrivacySurfaceSummary(configuration);
            webView.Profile.PreferredTrackingPreventionLevel = summary.TrackingLevel switch
            {
                WebView2TrackingLevel.Strict => CoreWebView2TrackingPreventionLevel.Strict,
                WebView2TrackingLevel.Balanced => CoreWebView2TrackingPreventionLevel.Balanced,
                _ => CoreWebView2TrackingPreventionLevel.Basic
            };
        }
        catch (Exception)
        {
            // Older installed runtimes may not expose PreferredTrackingPreventionLevel;
            // Aegis's in-process PrivacySession request filter remains active regardless.
        }
    }

    internal static string? ExtractInitiatorHeader(CoreWebView2HttpRequestHeaders headers)
    {
        try
        {
            if (headers.Contains("Origin"))
            {
                var origin = headers.GetHeader("Origin");
                if (!string.IsNullOrWhiteSpace(origin) && !origin.Equals("null", StringComparison.OrdinalIgnoreCase))
                    return origin;
            }
            if (headers.Contains("Referer"))
            {
                var referer = headers.GetHeader("Referer");
                if (!string.IsNullOrWhiteSpace(referer))
                    return referer;
            }
        }
        catch (Exception)
        {
        }
        return null;
    }

    internal static void RegisterResourceFilter(CoreWebView2 webView)
    {
        try
        {
            webView.AddWebResourceRequestedFilter(
                "*",
                CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
        }
        catch (Exception)
        {
            webView.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        }
    }
}

internal sealed class WebView2PopupWindow : Form
{
    private readonly CoreWebView2Environment environment;
    private readonly string? initialUri;
    private readonly string profileName;
    private readonly string runtimeVersion;
    private readonly PrivacySession privacy;
    private readonly SessionHistoryService sessionHistory;
    private readonly bool disableWebGl;
    private readonly bool disableRemoteFonts;
    private readonly QaRegionalSettings qaSettings;
    private WebView2RegionalQa? regionalQa;
    private readonly Action<string> reportStatus;
    private readonly TextBox originBox = new() { ReadOnly = true, Dock = DockStyle.Top, AccessibleName = "Popup address" };
    private readonly WebView2 control = new() { Dock = DockStyle.Fill };
    private readonly Guid historyTabId = Guid.NewGuid();

    private long activeHistoryGeneration;
    private string? committedHistoryUrl;
    private ulong? activeNavigationId;
    private bool mainDocumentPending = true;
    private bool closing;

    internal CoreWebView2? Core { get; private set; }

    internal WebView2PopupWindow(
        Form owner,
        CoreWebView2Environment environment,
        string? initialUri,
        string profileName,
        string runtimeVersion,
        PrivacySession privacy,
        SessionHistoryService sessionHistory,
        bool disableWebGl,
        bool disableRemoteFonts,
        QaRegionalSettings qaSettings,
        Action<string> reportStatus)
    {
        this.environment = environment;
        this.initialUri = initialUri;
        this.profileName = profileName;
        this.runtimeVersion = runtimeVersion;
        this.privacy = privacy;
        this.sessionHistory = sessionHistory;
        this.disableWebGl = disableWebGl;
        this.disableRemoteFonts = disableRemoteFonts;
        this.qaSettings = qaSettings;
        this.reportStatus = reportStatus;

        originBox.Text = initialUri ?? "";
        Text = $"{PreviewStatus.Label} — Popup — {profileName}";
        DesktopStyle.Apply(this);
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(920, 660);
        MinimumSize = new Size(420, 300);
        Controls.Add(control);
        Controls.Add(originBox);
        FormClosing += (_, _) =>
        {
            closing = true;
            regionalQa?.Dispose();
            regionalQa = null;
            sessionHistory.CloseTab(historyTabId);
        };
    }

    internal async Task InitializeAsync()
    {
        await control.EnsureCoreWebView2Async(environment);
        if (closing || IsDisposed || control.IsDisposed)
        {
            regionalQa?.Dispose();
            regionalQa = null;
            return;
        }

        var webView = control.CoreWebView2;
        Core = webView;
        webView.Settings.AreDevToolsEnabled = true;
        webView.Settings.AreHostObjectsAllowed = false;
        webView.Settings.IsWebMessageEnabled = false;
        regionalQa = await WebView2RegionalQa.ConfigureAsync(
            webView,
            qaSettings,
            () =>
            {
                reportStatus("Regional QA override failed; the popup was closed.");
                Close();
            },
            runtimeVersion: runtimeVersion,
            sanitizeWebViewBrands: true,
            hideWebViewMarkers: true);
        if (closing || IsDisposed || control.IsDisposed)
        {
            regionalQa?.Dispose();
            regionalQa = null;
            return;
        }
        webView.Settings.AreDefaultScriptDialogsEnabled = true;
        webView.Settings.AreBrowserAcceleratorKeysEnabled = false;
        webView.Settings.IsStatusBarEnabled = false;
        webView.Settings.AreDefaultContextMenusEnabled = false;
        WebView2StandardTab.ApplyTrackingPrevention(webView, privacy.Configuration);
        WebView2StandardTab.RegisterResourceFilter(webView);

        webView.WindowCloseRequested += (_, _) =>
        {
            if (!closing && !IsDisposed && IsHandleCreated)
                BeginInvoke((Action)(() => { if (!IsDisposed) Close(); }));
        };
        webView.SourceChanged += (_, _) => originBox.Text = webView.Source;
        webView.DocumentTitleChanged += (_, _) =>
        {
            var title = webView.DocumentTitle;
            Text = string.IsNullOrWhiteSpace(title)
                ? $"{PreviewStatus.Label} — Popup — {profileName}"
                : $"{title} — {PreviewStatus.Label}";
            if (!string.IsNullOrWhiteSpace(title))
                sessionHistory.UpdateTitle(historyTabId, activeHistoryGeneration, title);
        };
        webView.NavigationStarting += (_, e) =>
        {
            if (WebView2ParityPolicy.IsDiagnosticsUrl(e.Uri) || !WebView2ParityPolicy.IsAllowedNavigation(e.Uri))
            {
                e.Cancel = true;
                mainDocumentPending = false;
                reportStatus("Popup navigation blocked: unsupported scheme or embedded credentials.");
                return;
            }
            mainDocumentPending = true;
            originBox.Text = e.Uri;
            activeNavigationId = e.NavigationId;
            activeHistoryGeneration = sessionHistory.BeginNavigation(historyTabId);
            committedHistoryUrl = SessionHistoryService.TrySanitizeUrl(e.Uri, out var sanitized) ? sanitized : null;
        };
        webView.NavigationCompleted += (_, e) =>
        {
            mainDocumentPending = false;
            originBox.Text = webView.Source;
            if (activeNavigationId == e.NavigationId)
            {
                if (e.IsSuccess && committedHistoryUrl is not null)
                {
                    var finalUrl = SessionHistoryService.TrySanitizeUrl(webView.Source, out var sanitized) ? sanitized : committedHistoryUrl;
                    if (sessionHistory.CompleteNavigation(historyTabId, activeHistoryGeneration, finalUrl, e.HttpStatusCode) &&
                        !string.IsNullOrWhiteSpace(webView.DocumentTitle))
                        sessionHistory.UpdateTitle(historyTabId, activeHistoryGeneration, webView.DocumentTitle);
                }
                else
                {
                    sessionHistory.FailNavigation(historyTabId, activeHistoryGeneration);
                }
            }
        };
        webView.FrameNavigationStarting += (_, e) =>
        {
            if (WebView2ParityPolicy.IsDiagnosticsUrl(e.Uri) || !WebView2ParityPolicy.IsAllowedSubframeNavigation(e.Uri))
                e.Cancel = true;
        };
        webView.WebResourceRequested += (_, e) =>
        {
            var isMain = e.ResourceContext == CoreWebView2WebResourceContext.Document &&
                         (mainDocumentPending ||
                          string.Equals(e.Request.Uri, initialUri, StringComparison.Ordinal) ||
                          string.Equals(e.Request.Uri, originBox.Text, StringComparison.Ordinal));
            var topUrl = isMain
                ? e.Request.Uri
                : (!string.IsNullOrEmpty(webView.Source) && webView.Source != "about:blank"
                    ? webView.Source
                    : (string.IsNullOrEmpty(originBox.Text) ? initialUri : originBox.Text));
            var initiator = WebView2StandardTab.ExtractInitiatorHeader(e.Request.Headers);
            var eval = WebView2ParityPolicy.EvaluateResourceRequest(
                e.Request.Uri,
                e.Request.Method,
                topUrl,
                e.ResourceContext.ToString(),
                isMain,
                disableRemoteFonts,
                privacy.Evaluate,
                initiator);
            if (eval.Action != WebView2ResourceAction.Allow)
            {
                e.Response = webView.Environment.CreateWebResourceResponse(
                    Stream.Null,
                    403,
                    "Forbidden",
                    "Content-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\n");
            }
        };
        webView.PermissionRequested += (_, e) =>
        {
            var result = WebView2ParityPolicy.EvaluatePermission(e.PermissionKind.ToString(), e.Uri, webView.Source);
            e.SavesInProfile = result.SavesInProfile;
            if (result.Decision == WebView2PermissionDecision.Prompt)
            {
                e.State = CoreWebView2PermissionState.Default;
            }
            else
            {
                e.State = CoreWebView2PermissionState.Deny;
                e.Handled = true;
            }
            reportStatus(result.StatusMessage);
        };
        webView.FrameCreated += (_, frameArgs) =>
        {
            var frame = frameArgs.Frame;
            string? frameUri = null;
            frame.NavigationStarting += (_, navArgs) =>
            {
                if (WebView2ParityPolicy.IsDiagnosticsUrl(navArgs.Uri) || !WebView2ParityPolicy.IsAllowedSubframeNavigation(navArgs.Uri))
                    navArgs.Cancel = true;
                else
                    frameUri = navArgs.Uri;
            };
            frame.PermissionRequested += (_, permArgs) =>
            {
                var effectiveUri = !string.IsNullOrEmpty(frameUri) ? frameUri : permArgs.Uri;
                var result = WebView2ParityPolicy.EvaluatePermission(permArgs.PermissionKind.ToString(), effectiveUri, webView.Source);
                if (result.Decision == WebView2PermissionDecision.Prompt)
                {
                    permArgs.State = CoreWebView2PermissionState.Default;
                }
                else
                {
                    permArgs.State = CoreWebView2PermissionState.Deny;
                    permArgs.Handled = true;
                }
                reportStatus(result.StatusMessage);
            };
        };
        webView.DownloadStarting += (_, e) =>
        {
            var decision = WebView2ParityPolicy.EvaluateDownload();
            e.Cancel = decision.Cancel;
            e.Handled = decision.Handled;
            reportStatus(decision.StatusMessage);
        };
        webView.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        webView.NewWindowRequested += (_, e) =>
        {
            var decision = WebView2ParityPolicy.EvaluatePopup(e.Uri, e.IsUserInitiated, closing);
            e.Handled = true;
            if (decision.Allowed && !string.IsNullOrEmpty(e.Uri) && BrowserPolicy.IsWebUrl(e.Uri))
                webView.Navigate(e.Uri);
            else
                reportStatus(decision.StatusMessage);
        };
    }

    internal void RefreshPrivacyConfiguration()
    {
        if (Core is not null && !closing && !IsDisposed)
            WebView2StandardTab.ApplyTrackingPrevention(Core, privacy.Configuration);
    }
}
