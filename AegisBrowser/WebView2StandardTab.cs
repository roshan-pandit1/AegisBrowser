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
    private readonly QaRegionalSettings qaSettings;
    private readonly DeviceFingerprintProfile? deviceFingerprint;
    private readonly Action<string> reportStatus;
    private readonly Action<string> onCommittedUrl;
    private readonly Action<string> onTitleUpdated;
    private readonly Action onNavigationStateChanged;
    private readonly Func<Keys, bool> dispatchShortcut;
    private readonly WebView2 control = new();
    private readonly Guid historyTabId = Guid.NewGuid();
    private readonly List<WebView2PopupWindow> popups = [];

    private CoreWebView2? core;
    private WebView2RegionalQa? regionalQa;
    private string pendingInitialUrl;
    private string? pendingMainFrameUrl;
    private bool pendingDiagnosticsMainFrame;
    private bool nextNavigationIsReload;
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
        Action? onNavigationCompletedProxyRefresh = null)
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

        control.Dock = letterboxing ? DockStyle.None : DockStyle.Fill;
        if (letterboxing)
        {
            control.Bounds = Rectangle.Empty;
            page.BackColor = Color.FromArgb(32, 37, 46);
            page.ClientSizeChanged += (_, _) => ResizeLetterbox();
            page.VisibleChanged += (_, _) => { if (page.Visible) ResizeLetterbox(); };
            control.ZoomFactorChanged += (_, _) => ResizeLetterbox();
        }
        control.KeyDown += (_, e) =>
        {
            if (!dispatchShortcut(e.KeyData)) return;
            e.Handled = true;
            e.SuppressKeyPress = true;
        };
    }

    internal Control View => control;
    internal string Address => displayedAddress;
    internal bool IsLoading => isLoading;
    internal bool CanGoBack => !closing && !disposed && core?.CanGoBack == true;
    internal bool CanGoForward => !closing && !disposed && core?.CanGoForward == true;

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
        ConfigureSettingsAndPolicies(webView);
        if (QaCdpProtocol.MainFrameOverrides(qaSettings, deviceFingerprint: deviceFingerprint).Count != 0)
            regionalQa = await WebView2RegionalQa.ConfigureAsync(
                webView,
                qaSettings,
                () =>
                {
                    reportStatus("Profile regional or device isolation override failed; the view was closed.");
                    Dispose();
                },
                deviceFingerprint: deviceFingerprint,
                runtimeVersion: runtimeVersion);
        if (closing || disposed || control.IsDisposed)
        {
            regionalQa?.Dispose();
            regionalQa = null;
            return;
        }
        await webView.AddScriptToExecuteOnDocumentCreatedAsync("(() => { try { if (window.chrome && 'webview' in window.chrome) { delete window.chrome.webview; } } catch {} })();");
        if (closing || disposed || control.IsDisposed) return;
        core = webView;
        if (letterboxing) ResizeLetterbox();

        var initial = pendingInitialUrl;
        pendingInitialUrl = "";
        if (!string.IsNullOrEmpty(initial))
            Navigate(initial);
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
            reportStatus("Navigation blocked: unsupported scheme or embedded credentials.");
            return;
        }
        if (core is null)
        {
            pendingInitialUrl = url;
            displayedAddress = url;
            onNavigationStateChanged();
            return;
        }
        nextNavigationIsReload = false;
        if (WebView2ParityPolicy.IsDiagnosticsUrl(url))
            pendingDiagnosticsMainFrame = true;
        pendingMainFrameUrl = url;
        core.Navigate(url);
    }

    internal void Back()
    {
        if (CanGoBack) { nextNavigationIsReload = false; core!.GoBack(); }
    }

    internal void Forward()
    {
        if (CanGoForward) { nextNavigationIsReload = false; core!.GoForward(); }
    }

    internal void Reload()
    {
        if (closing || disposed || core is null) return;
        nextNavigationIsReload = true;
        if (WebView2ParityPolicy.IsDiagnosticsUrl(displayedAddress))
            pendingDiagnosticsMainFrame = true;
        pendingMainFrameUrl = displayedAddress;
        core.Reload();
    }

    internal void Stop()
    {
        if (!closing && !disposed) core?.Stop();
    }

    internal void FocusView()
    {
        if (!closing && !disposed && !control.IsDisposed) control.Focus();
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
        CloseOwnedPopups();
        sessionHistory.CloseTab(historyTabId);
        regionalQa?.Dispose();
        regionalQa = null;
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

        webView.WebResourceRequested += (_, e) => HandleResourceRequest(webView, e);
        webView.NavigationStarting += (_, e) =>
        {
            var reload = nextNavigationIsReload;
            nextNavigationIsReload = false;
            if (!WebView2ParityPolicy.IsAllowedNavigation(e.Uri))
            {
                e.Cancel = true;
                pendingDiagnosticsMainFrame = false;
                reportStatus("Navigation blocked: unsupported scheme or embedded credentials.");
                return;
            }
            if (WebView2ParityPolicy.IsDiagnosticsUrl(e.Uri))
                pendingDiagnosticsMainFrame = true;
            pendingMainFrameUrl = e.Uri;
            activeNavigationId = e.NavigationId;
            activeHistoryGeneration = sessionHistory.BeginNavigation(historyTabId, reload);
            committedHistoryUrl = SessionHistoryService.TrySanitizeUrl(e.Uri, out var sanitized) ? sanitized : null;
            displayedAddress = e.Uri;
            isLoading = true;
            onCommittedUrl(e.Uri);
            if (packageSmoke?.Matches(e.Uri) == true) packageSmoke.Record("navigation_start");
            reportStatus("Loading…");
            onNavigationStateChanged();
        };

        webView.SourceChanged += (_, _) =>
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

        webView.NavigationCompleted += (_, e) =>
        {
            if (closing || disposed) return;
            isLoading = false;
            pendingDiagnosticsMainFrame = false;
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

            var proxyStatusNow = getProxyStatus();
            var upstreamProxyError = getUpstreamProxyError?.Invoke();
            if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
            {
                if (proxyStatusNow.IsFailClosed && !string.IsNullOrWhiteSpace(proxyStatusNow.ErrorMessage))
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
            else
            {
                reportStatus("Ready");
            }
            onNavigationCompletedProxyRefresh?.Invoke();

            if (letterboxing) ResizeLetterbox();
            onNavigationStateChanged();
        };

        webView.DocumentTitleChanged += (_, _) =>
        {
            if (closing || disposed) return;
            var title = webView.DocumentTitle;
            onTitleUpdated(title);
            if (!string.IsNullOrWhiteSpace(title))
                sessionHistory.UpdateTitle(historyTabId, activeHistoryGeneration, title);
        };

        webView.FrameNavigationStarting += (_, e) =>
        {
            if (WebView2ParityPolicy.IsDiagnosticsUrl(e.Uri) || !WebView2ParityPolicy.IsAllowedNavigation(e.Uri))
                e.Cancel = true;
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
                if (WebView2ParityPolicy.IsDiagnosticsUrl(navArgs.Uri) || !WebView2ParityPolicy.IsAllowedNavigation(navArgs.Uri))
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

        webView.LaunchingExternalUriScheme += (_, e) =>
        {
            e.Cancel = true;
            reportStatus("External application launch blocked.");
        };

        webView.NewWindowRequested += async (_, e) =>
        {
            var decision = WebView2ParityPolicy.EvaluatePopup(e.Uri, e.IsUserInitiated, closing || disposed);
            if (!decision.Allowed)
            {
                e.Handled = true;
                reportStatus(decision.StatusMessage);
                return;
            }
            CoreWebView2Deferral? deferral = null;
            WebView2PopupWindow? popup = null;
            try
            {
                deferral = e.GetDeferral();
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
                deferral?.Complete();
            }
        };

        webView.ProcessFailed += (_, e) =>
        {
            isLoading = false;
            reportStatus($"Renderer stopped: {e.ProcessFailedKind}. Reload to recover; unsaved edits may be lost.");
            onNavigationStateChanged();
        };
    }

    private void HandleResourceRequest(CoreWebView2 webView, CoreWebView2WebResourceRequestedEventArgs e)
    {
        bool isMainFrame = e.ResourceContext == CoreWebView2WebResourceContext.Document &&
            ((pendingDiagnosticsMainFrame && WebView2ParityPolicy.IsDiagnosticsUrl(e.Request.Uri)) ||
             (!string.IsNullOrEmpty(pendingMainFrameUrl) && string.Equals(e.Request.Uri, pendingMainFrameUrl, StringComparison.Ordinal)));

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
        if (QaCdpProtocol.MainFrameOverrides(qaSettings).Count != 0)
            regionalQa = await WebView2RegionalQa.ConfigureAsync(webView, qaSettings, () =>
            {
                reportStatus("Regional QA override failed; the popup was closed.");
                Close();
            });
        if (closing || IsDisposed || control.IsDisposed)
        {
            regionalQa?.Dispose();
            regionalQa = null;
            return;
        }
        webView.Settings.AreDevToolsEnabled = true;
        webView.Settings.AreHostObjectsAllowed = false;
        webView.Settings.IsWebMessageEnabled = false;
        await webView.AddScriptToExecuteOnDocumentCreatedAsync("(() => { try { if (window.chrome && 'webview' in window.chrome) { delete window.chrome.webview; } } catch {} })();");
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
            if (WebView2ParityPolicy.IsDiagnosticsUrl(e.Uri) || !WebView2ParityPolicy.IsAllowedNavigation(e.Uri))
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
                if (WebView2ParityPolicy.IsDiagnosticsUrl(navArgs.Uri) || !WebView2ParityPolicy.IsAllowedNavigation(navArgs.Uri))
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
