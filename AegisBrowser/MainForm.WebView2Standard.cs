using AegisBrowser.Core;
using Microsoft.Web.WebView2.Core;

namespace AegisBrowser;

public sealed partial class MainForm
{
    private readonly string? standardProfileName;
    private readonly string? standardWebViewFolder;
    private readonly string? standardWebViewVersion;
    private readonly Dictionary<TabPage, WebView2StandardTab> standardWebViewTabs = new();
    private readonly Dictionary<TabPage, TabPage> standardTabOpeners = new();
    private sealed record ClosedTabEntry(string Url, string Title);
    private readonly List<ClosedTabEntry> closedTabHistory = [];
    private const int MaxClosedTabHistory = 25;
    private bool suppressSessionSave;
    private static readonly double[] StandardZoomStops =
    [
        0.25, 0.33, 0.50, 0.67, 0.75, 0.80, 0.90, 1.00,
        1.10, 1.25, 1.50, 1.75, 2.00, 2.50, 3.00, 4.00, 5.00
    ];
    private Task<CoreWebView2Environment>? standardEnvironmentTask;
    private TaskCompletionSource? standardBrowserExited;
    private readonly PrivacyConfiguration standardStartupConfiguration = new();
    private readonly LoopbackProxyGateway? standardDeveloperGateway;
    private readonly string? standardProfilesRoot;
    private readonly ProfileLease? standardProfileLease;
    private readonly bool standardDeveloperCliOverride;
    private ProfileProxyStatus standardProxyStatus = ProfileProxyStatus.BrowserDefaults();
    private ProxySettingsForm? proxyWindow;
    private PreflightLeakCheckForm? preflightCheckWindow;
    private QaRegionalSettings standardQaSettings = new();
    private readonly DeviceFingerprintProfile? standardDeviceFingerprint;
    private readonly IProxyGeoResolver? standardStartupGeoResolver;
    private readonly string? standardStartupGeoEndpoint;
    internal IProxyHeaderEchoProbe? HeaderEchoProbeForTests;
    internal string? HeaderEchoEndpointForTests;
    internal bool ShowPreflightDialogModelessForTests;
    internal ProxyLeakLatencyReport? LastPreflightReportForTests { get; private set; }
    internal Form? PreflightDialogForTests => preflightCheckWindow is { IsDisposed: false } ? preflightCheckWindow : null;
    internal string PreflightStatusBadgeTextForTests => preflightStatusBadge.Visible ? (preflightStatusBadge.Text ?? "") : "";
    private CancellationTokenSource? startupProxyPreflightCts;
    private readonly CancellationTokenSource lifecycleProxyVerifyCts = new();
    private Task? startupProxyPreflightTask;
    private string? lastSyncedRegionStatusNote;
    private string? lastSyncedRegionShortBadge;
    private string? baselineProxyExitIp;
    private string? baselineProxyCountryCode;
    private string? lastObservedProxyExitIp;
    private string? lastObservedProxyCountryCode;
    private long lastProxyGeoVerifiedUtcTicks;
    private int backgroundProxyVerifyQueued;
    private readonly SemaphoreSlim proxyVerifyGate = new(1, 1);
    internal static readonly TimeSpan AutoNewTabProxyVerifyInterval = TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan BackgroundProxyVerifyTimeout = TimeSpan.FromSeconds(5);
    internal Func<DateTimeOffset>? UtcNowProviderForTests;
    private DateTimeOffset CurrentUtcNow => UtcNowProviderForTests?.Invoke() ?? DateTimeOffset.UtcNow;
    private static readonly SemaphoreSlim StandardEnvironmentCreationGate = new(1, 1);

    private WebView2StandardTab? StandardWebViewCurrent =>
        tabs.SelectedTab is { } page && standardWebViewTabs.TryGetValue(page, out var tab) ? tab : null;

    private Task<CoreWebView2Environment> GetOrCreateStandardEnvironmentAsync()
    {
        if (standardEnvironmentTask is not null) return standardEnvironmentTask;
        return standardEnvironmentTask = CreateStandardEnvironmentCoreAsync();
    }

    private async Task<CoreWebView2Environment> CreateStandardEnvironmentCoreAsync()
    {
        if (startupProxyPreflightTask is { IsCompleted: false } preflight)
        {
            try { await Task.WhenAny(preflight, Task.Delay(TimeSpan.FromSeconds(4))); }
            catch { }
        }

        var currentQa = Volatile.Read(ref standardQaSettings);
        var liveRuntimeVersion = DeviceFingerprintProfile.TryParseMajorVersion(standardWebViewVersion, out _)
            ? standardWebViewVersion
            : WebView2RuntimeProbe.CheckInstalledEvergreenRuntime().Version;
        var languageArgs = QaCdpProtocol.AppendBrowserLanguageArguments(
            WebView2ParityPolicy.BuildBrowserArguments(standardStartupConfiguration, standardDeveloperGateway?.Endpoint.Port),
            currentQa);
        var arguments = DeviceFingerprintProtocol.AppendBrowserArguments(
            languageArgs,
            standardDeviceFingerprint,
            liveRuntimeVersion,
            sanitizeWebViewBrands: true);
        var options = new CoreWebView2EnvironmentOptions
        {
            AdditionalBrowserArguments = arguments,
            EnableTrackingPrevention = WebView2ParityPolicy.TrackingPreventionEnabled(standardStartupConfiguration)
        };
        if (currentQa.QaLocale is { } language) options.Language = language;
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        standardBrowserExited = exited;
        // TZ is process-wide. Serialize our environment creations and restore
        // the previous value even if WebView2 initialization fails. CDP remains
        // the primary per-target time-zone override.
        await StandardEnvironmentCreationGate.WaitAsync();
        CoreWebView2Environment environment;
        var previousTimeZone = Environment.GetEnvironmentVariable("TZ");
        try
        {
            if (currentQa.QaTimezoneId is { } zone)
                Environment.SetEnvironmentVariable("TZ", zone);
            environment = await CoreWebView2Environment.CreateAsync(null, standardWebViewFolder!, options);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TZ", previousTimeZone);
            StandardEnvironmentCreationGate.Release();
        }
        environment.BrowserProcessExited += (_, _) =>
        {
            if (ReferenceEquals(standardBrowserExited, exited))
                standardEnvironmentTask = null;
            exited.TrySetResult();
        };
        return environment;
    }

    private Task<CoreWebView2Environment> RecreateStandardEnvironmentAfterCrashAsync()
    {
        standardEnvironmentTask = null;
        return GetOrCreateStandardEnvironmentAsync();
    }

    private (TabPage Page, WebView2StandardTab Tab)? CreateAndAttachStandardWebView2Tab(
        string initialUrl,
        string? adoptedTargetUri,
        TabPage? openerPage,
        bool focusAddressBar)
    {
        if (closing || IsDisposed) return null;
        if (privacyLoadBlocksTabs)
        {
            status.Text = "Privacy settings unavailable; repair or rename privacy.json and restart this profile.";
            return null;
        }

        var page = new TabPage("New tab") { Tag = "Loading…" };
        void Report(string message) => Post(() =>
        {
            if (page.IsDisposed) return;
            page.Tag = message;
            if (tabs.SelectedTab == page) UpdateNavigation();
        });

        var tab = new WebView2StandardTab(
            ownerForm: this,
            page: page,
            initialUrl: initialUrl,
            profileName: standardProfileName ?? "default",
            runtimeVersion: standardWebViewVersion ?? "Evergreen",
            privacy: privacy,
            sessionHistory: sessionHistory,
            packageSmoke: packageSmoke,
            letterboxing: letterboxingAtStartup,
            disableWebGl: disableWebGlAtStartup,
            disableRemoteFonts: disableRemoteFontsAtStartup,
            getProxyStatus: () => Volatile.Read(ref standardProxyStatus),
            startupConfiguration: standardStartupConfiguration,
            qaSettings: Volatile.Read(ref standardQaSettings),
            deviceFingerprint: standardDeviceFingerprint,
            reportStatus: Report,
            onCommittedUrl: committedUrl => Post(() =>
            {
                if (page.IsDisposed) return;
                committedUrls[page] = committedUrl;
                if (tabs.SelectedTab == page) UpdateBookmarkStar();
                SaveUiSessionState();
            }),
            onTitleUpdated: rawTitle => Post(() =>
            {
                if (page.IsDisposed) return;
                var title = string.IsNullOrWhiteSpace(rawTitle) ? "New tab" : rawTitle;
                page.Text = title.Length > 28 ? title[..28] + "…" : title;
                page.ToolTipText = title;
                pageTitles[page] = title;
                chromeTabs.Invalidate();
            }),
            onNavigationStateChanged: () => Post(() =>
            {
                if (tabs.SelectedTab == page) UpdateNavigation();
            }),
            dispatchShortcut: DispatchStandardWebView2Shortcut,
            getUpstreamProxyError: () => standardDeveloperGateway?.LastUpstreamError,
            onNavigationCompletedProxyRefresh: () => Post(UpdateStandardProxyStatusBar),
            openNewWindowAsTabAsync: (environment, targetUri) => OpenNewWindowAsStandardTabAsync(page, environment, targetUri),
            requestCloseTab: () => Post(() => CloseStandardWebView2Tab(page)),
            adoptedTargetUri: adoptedTargetUri,
            awaitBeforeExternalNavigationAsync: () => startupProxyPreflightTask ?? Task.CompletedTask,
            getLatestQaSettings: () => Volatile.Read(ref standardQaSettings),
            diagnosticsLogger: diagnosticsLogger,
            canCloseOnScriptRequest: () => adoptedTargetUri is not null && tabs.TabCount > 1,
            recreateEnvironmentAsync: RecreateStandardEnvironmentAfterCrashAsync);

        standardWebViewTabs[page] = tab;
        if (openerPage is not null && !openerPage.IsDisposed)
            standardTabOpeners[page] = openerPage;

        page.Disposed += (_, _) =>
        {
            committedUrls.Remove(page);
            pageTitles.Remove(page);
            standardTabOpeners.Remove(page);
            foreach (var child in standardTabOpeners.Where(kvp => kvp.Value == page).Select(kvp => kvp.Key).ToArray())
                standardTabOpeners.Remove(child);
            if (standardWebViewTabs.Remove(page, out var removed))
                removed.Dispose();
        };

        page.Controls.Add(tab.View);
        tabs.TabPages.Add(page);
        tabs.SelectedTab = page;
        address.Text = tab.Address;
        UpdateNavigation();
        UpdateBookmarkStar();
        if (focusAddressBar)
        {
            address.Select();
            address.SelectAll();
        }
        return (page, tab);
    }

    private void NewStandardWebView2Tab(string url, bool focusAddressBar = false)
    {
        if (CreateAndAttachStandardWebView2Tab(url, adoptedTargetUri: null, openerPage: null, focusAddressBar: focusAddressBar) is { } created)
        {
            _ = InitializeStandardWebView2TabAsync(created.Page, created.Tab);
            TriggerPeriodicNewTabProxyCheckIfElapsed();
        }
    }

    private void TriggerPeriodicNewTabProxyCheckIfElapsed()
    {
        if (closing || IsDisposed || standardDeveloperCliOverride)
            return;
        if (!Volatile.Read(ref standardProxyStatus).IsActiveProxy)
            return;
        if (startupProxyPreflightTask is { IsCompleted: false })
            return;
        var lastTicks = Interlocked.Read(ref lastProxyGeoVerifiedUtcTicks);
        if (lastTicks <= 0)
            return;
        var now = CurrentUtcNow;
        var lastVerified = new DateTimeOffset(lastTicks, TimeSpan.Zero);
        if ((now - lastVerified) < AutoNewTabProxyVerifyInterval)
            return;
        if (Interlocked.CompareExchange(ref backgroundProxyVerifyQueued, 1, 0) != 0)
            return;

        // Dispatch strictly off the UI thread so background IP/region verification never blocks,
        // cancels, or contends with EnsureCoreWebView2Async or CoreWebView2.Navigate on the new tab.
        _ = Task.Run(async () =>
        {
            try
            {
                await VerifyActiveProxyAndDetectDriftAsync(isUserInitiated: false).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Exchange(ref backgroundProxyVerifyQueued, 0);
            }
        });
    }

    private async Task<WebView2StandardTab?> OpenNewWindowAsStandardTabAsync(
        TabPage openerPage,
        CoreWebView2Environment environment,
        string? targetUri)
    {
        if (CreateAndAttachStandardWebView2Tab(initialUrl: "", adoptedTargetUri: targetUri ?? "", openerPage: openerPage, focusAddressBar: false) is not { } created)
            return null;

        if (!created.Page.IsHandleCreated)
            _ = created.Page.Handle;
        if (!created.Tab.View.IsHandleCreated)
            _ = created.Tab.View.Handle;

        await created.Tab.InitializeAsync(environment);
        if (closing || IsDisposed || created.Page.IsDisposed || created.Tab.CoreWebView2 is null)
        {
            CloseStandardWebView2Tab(created.Page);
            return null;
        }

        UpdateNavigation();
        UpdateBookmarkStar();
        return created.Tab;
    }

    private async Task InitializeStandardWebView2TabAsync(TabPage page, WebView2StandardTab tab)
    {
        try
        {
            var environment = await GetOrCreateStandardEnvironmentAsync();
            if (closing || IsDisposed || page.IsDisposed) return;
            if (!page.IsHandleCreated)
                _ = page.Handle;
            if (!tab.View.IsHandleCreated)
                _ = tab.View.Handle;
            await tab.InitializeAsync(environment);
        }
        catch (Exception ex)
        {
            LastTabInitializationExceptionForTests = ex;
            if (!closing && !IsDisposed && !page.IsDisposed)
            {
                var failure = "WebView2 initialization failed: " + ex.GetType().Name + ". Verify Microsoft Edge WebView2 Runtime is healthy.";
                tab.MarkInitializationFailed(failure);
                page.Tag = failure;
                if (tabs.SelectedTab == page) status.Text = failure;
            }
        }
    }

    private void CloseStandardWebView2Tab()
    {
        if (closing || tabs.SelectedTab is not { } page) return;
        CloseStandardWebView2Tab(page);
    }

    private void CloseStandardWebView2Tab(TabPage page)
    {
        CloseStandardWebView2TabCore(page, recordInClosedHistory: true, ensureReplacementIfEmpty: true);
    }

    private void CloseStandardWebView2TabCore(TabPage page, bool recordInClosedHistory, bool ensureReplacementIfEmpty)
    {
        if (closing || IsDisposed || page.IsDisposed || !tabs.TabPages.Contains(page)) return;
        var wasSelected = tabs.SelectedTab == page;
        var closedIndex = tabs.TabPages.IndexOf(page);
        standardTabOpeners.TryGetValue(page, out var openerPage);

        if (recordInClosedHistory)
            RecordClosedTabForReopen(page);

        committedUrls.Remove(page);
        pageTitles.Remove(page);
        standardTabOpeners.Remove(page);
        foreach (var child in standardTabOpeners.Where(kvp => kvp.Value == page).Select(kvp => kvp.Key).ToArray())
            standardTabOpeners.Remove(child);

        if (standardWebViewTabs.Remove(page, out var tab))
            tab.Dispose();
        tabs.TabPages.Remove(page);
        page.Dispose();
        chromeTabs.Invalidate();

        if (tabs.TabCount == 0 && !closing && ensureReplacementIfEmpty)
        {
            NewTab(BrowserPolicy.DiagnosticsUrl);
            SaveUiSessionState();
            return;
        }

        if (tabs.TabCount > 0)
        {
            if (wasSelected)
            {
                if (openerPage is { IsDisposed: false } && tabs.TabPages.Contains(openerPage))
                    tabs.SelectedTab = openerPage;
                else
                    tabs.SelectedIndex = Math.Clamp(closedIndex - 1, 0, tabs.TabCount - 1);
            }
            address.Text = StandardWebViewCurrent?.Address ?? "";
            UpdateNavigation();
            UpdateBookmarkStar();
        }
        SaveUiSessionState();
    }

    private void RecordClosedTabForReopen(TabPage page)
    {
        if (sessionHistory.IsPaused) return;
        var rawUrl = committedUrls.TryGetValue(page, out var committed) && !string.IsNullOrWhiteSpace(committed)
            ? committed
            : (standardWebViewTabs.TryGetValue(page, out var tab) ? tab.Address : null);
        if (string.IsNullOrWhiteSpace(rawUrl) ||
            WebView2ParityPolicy.IsDiagnosticsUrl(rawUrl) ||
            string.Equals(rawUrl, "about:blank", StringComparison.OrdinalIgnoreCase) ||
            !BrowserPolicy.IsWebUrl(rawUrl))
        {
            return;
        }

        var title = pageTitles.TryGetValue(page, out var t) && !string.IsNullOrWhiteSpace(t) ? t : page.Text;
        closedTabHistory.Add(new ClosedTabEntry(rawUrl, title));
        while (closedTabHistory.Count > MaxClosedTabHistory)
            closedTabHistory.RemoveAt(0);
    }

    internal bool CanReopenClosedStandardTab => closedTabHistory.Count > 0;
    internal int ClosedTabHistoryCountForTests => closedTabHistory.Count;

    internal bool ReopenClosedStandardTab()
    {
        if (closing || IsDisposed || closedTabHistory.Count == 0)
        {
            if (!closing && !IsDisposed)
                status.Text = "No recently closed tabs to reopen.";
            return false;
        }

        var lastIndex = closedTabHistory.Count - 1;
        var entry = closedTabHistory[lastIndex];
        closedTabHistory.RemoveAt(lastIndex);
        NewStandardWebView2Tab(entry.Url, focusAddressBar: false);
        return true;
    }

    internal void DuplicateStandardTab(TabPage sourcePage)
    {
        if (closing || IsDisposed || sourcePage.IsDisposed || !tabs.TabPages.Contains(sourcePage))
            return;
        var url = committedUrls.TryGetValue(sourcePage, out var committed) && !string.IsNullOrWhiteSpace(committed)
            ? committed
            : (standardWebViewTabs.TryGetValue(sourcePage, out var tab) && !string.IsNullOrWhiteSpace(tab.Address)
                ? tab.Address
                : BrowserPolicy.DiagnosticsUrl);
        NewStandardWebView2Tab(url, focusAddressBar: false);
    }

    internal void CloseOtherStandardTabs(TabPage keepPage)
    {
        if (closing || IsDisposed || keepPage.IsDisposed || !tabs.TabPages.Contains(keepPage))
            return;
        if (tabs.SelectedTab != keepPage)
            tabs.SelectedTab = keepPage;

        foreach (var other in tabs.TabPages.Cast<TabPage>().Where(p => p != keepPage).ToArray())
            CloseStandardWebView2TabCore(other, recordInClosedHistory: true, ensureReplacementIfEmpty: false);

        address.Text = StandardWebViewCurrent?.Address ?? "";
        UpdateNavigation();
        UpdateBookmarkStar();
        SaveUiSessionState();
    }

    internal void StepStandardZoom(bool zoomIn)
    {
        if (StandardWebViewCurrent is not { } tab) return;
        var current = tab.ZoomFactor;
        double target = current;
        if (zoomIn)
        {
            target = StandardZoomStops.FirstOrDefault(s => s > current + 0.005);
            if (target <= 0) target = StandardZoomStops[^1];
        }
        else
        {
            target = StandardZoomStops.LastOrDefault(s => s < current - 0.005);
            if (target <= 0) target = StandardZoomStops[0];
        }
        if (tab.SetZoomFactor(target))
        {
            UpdateZoomBadge(tab);
            status.Text = $"Zoom: {(int)Math.Round(target * 100)}%";
        }
    }

    internal void ResetStandardZoom()
    {
        if (StandardWebViewCurrent is not { } tab) return;
        if (tab.SetZoomFactor(1.0))
        {
            UpdateZoomBadge(tab);
            status.Text = "Zoom: 100%";
        }
    }

    private void OpenInitialStandardTabsOnStartup()
    {
        if (closing || IsDisposed) return;
        if (privacyLoadBlocksTabs)
        {
            NewTab(BrowserPolicy.DiagnosticsUrl);
            return;
        }

        if (uiSessionState.RestorePreviousTabs &&
            privacy.Configuration.Mode != PrivacyMode.Strict &&
            uiSessionState.OpenTabUrls is { Count: > 0 } savedUrls)
        {
            var targetActiveIndex = uiSessionState.ActiveTabIndex;
            var openedAny = false;
            suppressSessionSave = true;
            try
            {
                foreach (var savedUrl in savedUrls)
                {
                    if (!ProfileSessionTabStore.TrySanitizeRestorableUrl(savedUrl, out var cleanUrl))
                        continue;
                    NewTab(cleanUrl, focusAddressBar: false);
                    openedAny = true;
                }
                if (openedAny && tabs.TabCount > 0)
                    tabs.SelectedIndex = Math.Clamp(targetActiveIndex, 0, tabs.TabCount - 1);
            }
            finally
            {
                suppressSessionSave = false;
            }
            if (openedAny && tabs.TabCount > 0)
            {
                SaveUiSessionState();
                return;
            }
        }

        NewTab(BrowserPolicy.DiagnosticsUrl);
    }

    internal void ToggleRestorePreviousTabs()
    {
        uiSessionState = uiSessionState with { RestorePreviousTabs = !uiSessionState.RestorePreviousTabs };
        SaveUiSessionState();
        status.Text = uiSessionState.RestorePreviousTabs
            ? "Session restore enabled for this profile."
            : "Session restore disabled; saved startup tabs cleared.";
    }

    private void ClearSavedAndClosedTabHistory()
    {
        closedTabHistory.Clear();
        if (sessionTabStore is null) return;
        try
        {
            uiSessionState = uiSessionState with { OpenTabUrls = [], ActiveTabIndex = 0 };
            sessionTabStore.Save(uiSessionState, allowTabPersistence: false);
        }
        catch (IOException) { }
    }

    private void SaveUiSessionState()
    {
        if (sessionTabStore is null || closing || closeComplete || suppressSessionSave || IsDisposed) return;
        var allowTabUrls = uiSessionState.RestorePreviousTabs &&
                           privacy.Configuration.Mode != PrivacyMode.Strict &&
                           !sessionHistory.IsPaused;
        var urls = new List<string>();
        var activeRestoredIdx = 0;
        if (allowTabUrls)
        {
            for (var i = 0; i < tabs.TabCount; i++)
            {
                var page = tabs.TabPages[i];
                var candidate = committedUrls.TryGetValue(page, out var committed) && !string.IsNullOrWhiteSpace(committed)
                    ? committed
                    : (standardWebViewTabs.TryGetValue(page, out var tab) ? tab.Address : null);
                if (ProfileSessionTabStore.TrySanitizeRestorableUrl(candidate, out var clean))
                {
                    if (i == tabs.SelectedIndex)
                        activeRestoredIdx = urls.Count;
                    urls.Add(clean);
                }
            }
        }

        uiSessionState = uiSessionState with
        {
            ShowBookmarksBar = bookmarks is not null ? bookmarksBar.Visible : uiSessionState.ShowBookmarksBar,
            OpenTabUrls = urls,
            ActiveTabIndex = activeRestoredIdx
        };

        try
        {
            sessionTabStore.Save(uiSessionState, allowTabPersistence: allowTabUrls);
        }
        catch (IOException) { }
    }

    internal int StandardTabCountForTests => tabs.TabCount;
    internal int SelectedStandardTabIndexForTests => tabs.SelectedIndex;
    internal CoreWebView2? GetStandardTabCoreForTests(int index) =>
        index >= 0 && index < tabs.TabCount && standardWebViewTabs.TryGetValue(tabs.TabPages[index], out var tab)
            ? tab.CoreWebView2
            : null;
    internal string GetStandardTabTitleForTests(int index) =>
        index >= 0 && index < tabs.TabCount ? tabs.TabPages[index].Text : "";
    internal (bool Hooked, int Count) GetStandardTabAcceleratorStatsForTests(int index) =>
        index >= 0 && index < tabs.TabCount && standardWebViewTabs.TryGetValue(tabs.TabPages[index], out var tab)
            ? (tab.HasAcceleratorControllerHook, tab.AcceleratorEventsObservedCount)
            : (false, -1);

    internal void FocusStandardTabViewForTests(int index)
    {
        if (index >= 0 && index < tabs.TabCount && standardWebViewTabs.TryGetValue(tabs.TabPages[index], out var tab))
            tab.FocusView();
    }

    internal bool SimulateWebViewAcceleratorChordForTests(int index, uint vk, bool ctrl = false, bool shift = false, bool alt = false)
    {
        if (index < 0 || index >= tabs.TabCount || !standardWebViewTabs.TryGetValue(tabs.TabPages[index], out var tab))
            return false;

        if (ctrl) _ = tab.ProcessAcceleratorKey(CoreWebView2KeyEventKind.KeyDown, 0x11, false, false);
        if (shift) _ = tab.ProcessAcceleratorKey(CoreWebView2KeyEventKind.KeyDown, 0x10, false, false);
        if (alt) _ = tab.ProcessAcceleratorKey(CoreWebView2KeyEventKind.SystemKeyDown, 0x12, true, false);

        var downKind = alt && !ctrl ? CoreWebView2KeyEventKind.SystemKeyDown : CoreWebView2KeyEventKind.KeyDown;
        var upKind = alt && !ctrl ? CoreWebView2KeyEventKind.SystemKeyUp : CoreWebView2KeyEventKind.KeyUp;
        var handled = tab.ProcessAcceleratorKey(downKind, vk, alt, false);
        _ = tab.ProcessAcceleratorKey(upKind, vk, alt, false);

        if (alt) _ = tab.ProcessAcceleratorKey(CoreWebView2KeyEventKind.KeyUp, 0x12, false, false);
        if (shift) _ = tab.ProcessAcceleratorKey(CoreWebView2KeyEventKind.KeyUp, 0x10, false, false);
        if (ctrl) _ = tab.ProcessAcceleratorKey(CoreWebView2KeyEventKind.KeyUp, 0x11, false, false);
        return handled;
    }

    private void RefreshStandardWebView2Privacy()
    {
        foreach (var tab in standardWebViewTabs.Values.ToArray())
            tab.RefreshPrivacyConfiguration();
    }

    internal ProfileProxyStatus CurrentStandardProxyStatusForTests => Volatile.Read(ref standardProxyStatus);
    internal QaRegionalSettings CurrentStandardQaSettingsForTests => Volatile.Read(ref standardQaSettings);
    internal string? BaselineProxyExitIpForTests => Volatile.Read(ref baselineProxyExitIp);
    internal string? BaselineProxyCountryCodeForTests => Volatile.Read(ref baselineProxyCountryCode);
    internal string? LastObservedProxyExitIpForTests => Volatile.Read(ref lastObservedProxyExitIp);
    internal string StatusBarTextForTests => status.Text ?? "";
    internal string ProxyStatusBarLabelForTests => proxyStatusLabel.Text ?? "";
    internal ProfileDiagnosticsLogger DiagnosticsLoggerForTests => diagnosticsLogger;
    internal string? DiagnosticsLogPathForTests => diagnosticsLogger.FilePath;
    internal Exception? LastTabInitializationExceptionForTests { get; private set; }
    internal Task WaitForStartupProxyPreflightForTestsAsync() => startupProxyPreflightTask ?? Task.CompletedTask;

    internal async Task<bool> ClearStandardSessionDataAsync()
    {
        if (closing || IsDisposed) return false;

        CoreWebView2? targetCore = StandardWebViewCurrent?.CoreWebView2
            ?? standardWebViewTabs.Values.Select(t => t.CoreWebView2).FirstOrDefault(c => c is not null);

        if (targetCore is null && tabs.TabCount > 0)
        {
            var waitSw = System.Diagnostics.Stopwatch.StartNew();
            while (targetCore is null && !closing && !IsDisposed && waitSw.Elapsed < TimeSpan.FromSeconds(5))
            {
                await Task.Delay(25);
                targetCore = StandardWebViewCurrent?.CoreWebView2
                    ?? standardWebViewTabs.Values.Select(t => t.CoreWebView2).FirstOrDefault(c => c is not null);
            }
        }

        if (targetCore is null || closing || IsDisposed)
        {
            if (!closing && !IsDisposed)
                status.Text = "Session data could not be cleared: browser profile is still initializing.";
            return false;
        }

        const CoreWebView2BrowsingDataKinds primaryKinds =
            CoreWebView2BrowsingDataKinds.Cookies |
            CoreWebView2BrowsingDataKinds.AllDomStorage |
            CoreWebView2BrowsingDataKinds.LocalStorage |
            CoreWebView2BrowsingDataKinds.IndexedDb |
            CoreWebView2BrowsingDataKinds.CacheStorage |
            CoreWebView2BrowsingDataKinds.ServiceWorkers |
            CoreWebView2BrowsingDataKinds.DiskCache;

        try
        {
            try
            {
                await targetCore.Profile.ClearBrowsingDataAsync(primaryKinds);
            }
            catch (ArgumentException)
            {
                await targetCore.Profile.ClearBrowsingDataAsync(
                    CoreWebView2BrowsingDataKinds.Cookies |
                    CoreWebView2BrowsingDataKinds.AllDomStorage |
                    CoreWebView2BrowsingDataKinds.DiskCache);
            }

            foreach (var liveTab in standardWebViewTabs.Values.ToArray())
            {
                if (liveTab.CoreWebView2 is { } liveCore)
                {
                    try { _ = liveCore.ExecuteScriptAsync("try { window.sessionStorage && window.sessionStorage.clear(); } catch {}"); }
                    catch { }
                }
            }

            const string confirmation = "Session cookies & storage cleared";
            if (!closing && !IsDisposed)
            {
                if (tabs.SelectedTab is { IsDisposed: false } activePage)
                    activePage.Tag = confirmation;
                status.Text = confirmation;
            }
            return true;
        }
        catch (Exception ex)
        {
            if (!closing && !IsDisposed)
                status.Text = "Could not clear session data: " + ex.GetType().Name;
            return false;
        }
    }
    internal bool SimulateProcessFailedForTests(
        int tabIndex,
        CoreWebView2ProcessFailedKind kind,
        CoreWebView2ProcessFailedReason reason,
        int exitCode,
        string? processDescription = null)
    {
        if (tabIndex < 0 || tabIndex >= tabs.TabCount || !standardWebViewTabs.TryGetValue(tabs.TabPages[tabIndex], out var tab))
            return false;
        tab.HandleProcessFailedCore(tab.CoreWebView2, kind, reason.ToString(), exitCode, processDescription);
        return true;
    }

    private void StartStartupProxyPreflightIfNeeded()
    {
        if (closing || IsDisposed || standardDeveloperCliOverride)
            return;
        if (Volatile.Read(ref standardProxyStatus).IsFailClosed)
        {
            UpdateStandardProxyStatusBar();
            UpdateNavigation();
            return;
        }
        if (standardProfilesRoot is null || standardProfileLease is null || standardProfileName is null)
            return;

        ProxyConfiguration? savedProxy;
        ProfileDefinition definition;
        try
        {
            var profileRepo = new ProfileRepository(standardProfilesRoot);
            definition = profileRepo.GetOrMigrate(standardProfileName, standardProfileLease);
            var proxyRepo = new ProxyRepository(standardProfilesRoot);
            savedProxy = proxyRepo.Get(definition, standardProfileLease);
        }
        catch
        {
            return;
        }

        if (savedProxy is null || savedProxy.Settings.Protocol == ProxyProtocol.Direct)
            return;

        startupProxyPreflightCts?.Cancel();
        startupProxyPreflightCts?.Dispose();
        startupProxyPreflightCts = CancellationTokenSource.CreateLinkedTokenSource(lifecycleProxyVerifyCts.Token);
        startupProxyPreflightCts.CancelAfter(BackgroundProxyVerifyTimeout);
        startupProxyPreflightTask = RunStartupProxyPreflightAndGeoSyncAsync(definition.Id, savedProxy, startupProxyPreflightCts.Token);
    }

    private async Task RunStartupProxyPreflightAndGeoSyncAsync(
        Guid profileId,
        ProxyConfiguration savedProxy,
        CancellationToken cancellation)
    {
        var draft = savedProxy.Settings;
        ProxyCredentials? credentials = null;
        if (draft.AuthenticationRequired)
        {
            if (standardProfilesRoot is null || draft.CredentialId is not Guid credId || credId == Guid.Empty)
            {
                ActivateProxyPreflightFailure(draft.Protocol, ProxyTransportOutcome.MissingCredentials, "Saved proxy credentials are missing.");
                return;
            }
            try
            {
                var profilesRootSnapshot = standardProfilesRoot;
                credentials = await Task.Run(() =>
                {
                    var vault = new ProxyCredentialVault(profilesRootSnapshot);
                    var read = vault.Read(profileId, credId);
                    ProxyValidation.ValidateCredentialsForProtocol(draft.Protocol, read);
                    return read;
                }, cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                ActivateProxyPreflightFailure(draft.Protocol, ProxyTransportOutcome.MissingCredentials, ex.Message);
                return;
            }
        }

        var resolver = standardStartupGeoResolver ?? new ProxyTransportTester(TimeSpan.FromSeconds(4));
        ProxyGeoLocationResult geoResult;
        try
        {
            geoResult = await Task.Run(
                () => resolver.ResolveGeoAsync(draft, credentials, standardStartupGeoEndpoint, cancellation),
                cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException)
        {
            ActivateProxyPreflightFailure(draft.Protocol, ProxyTransportOutcome.ConnectionFailed, ex.Message);
            return;
        }

        if (cancellation.IsCancellationRequested || closing || IsDisposed)
            return;

        if (geoResult.Outcome == ProxyTransportOutcome.Connected && geoResult.RegionalSettings is { } synced)
        {
            var resolvedCountry = !string.IsNullOrWhiteSpace(geoResult.CountryCode)
                ? geoResult.CountryCode.Trim().ToUpperInvariant()
                : ProxyGeoMapper.ExtractCountryFromLocale(synced.QaLocale);
            Volatile.Write(ref baselineProxyExitIp, geoResult.ReportedIp);
            Volatile.Write(ref baselineProxyCountryCode, resolvedCountry);
            Volatile.Write(ref lastObservedProxyExitIp, geoResult.ReportedIp);
            Volatile.Write(ref lastObservedProxyCountryCode, resolvedCountry);
            Interlocked.Exchange(ref lastProxyGeoVerifiedUtcTicks, CurrentUtcNow.UtcTicks);

            var currentQa = Volatile.Read(ref standardQaSettings);
            var changed = ProxyGeoMapper.NeedsRegionalSyncUpdate(currentQa, synced, resolvedCountry);
            var effectiveQa = changed ? synced : currentQa;
            if (changed)
            {
                Volatile.Write(ref standardQaSettings, synced);
                if (!string.IsNullOrWhiteSpace(standardProfileDirectory))
                {
                    try { new QaRegionalSettingsStore(standardProfileDirectory).Save(synced); }
                    catch (IOException) { }
                }
            }

            var ipSuffix = !string.IsNullOrWhiteSpace(geoResult.ReportedIp) ? $" \u2022 IP {geoResult.ReportedIp}" : "";
            var coordsSuffix = effectiveQa.QaLatitude is double lat && effectiveQa.QaLongitude is double lon
                ? string.Create(
                    System.Globalization.CultureInfo.InvariantCulture,
                    $" \u2022 {lat:0.####}, {lon:0.####} (\u00b1{effectiveQa.QaAccuracyMeters ?? QaRegionalSettings.DefaultSyncedAccuracyMeters:0}m)")
                : "";
            var note = changed
                ? $"Synced region from proxy: {effectiveQa.QaTimezoneId} \u2022 {effectiveQa.QaLocale}{coordsSuffix}{ipSuffix}"
                : $"Proxy region verified: {effectiveQa.QaTimezoneId} \u2022 {effectiveQa.QaLocale}{ipSuffix}";
            var badge = $"{effectiveQa.QaTimezoneId} ({effectiveQa.QaLocale})";

            Volatile.Write(ref lastSyncedRegionStatusNote, note);
            Volatile.Write(ref lastSyncedRegionShortBadge, badge);

            await ApplyLiveRegionalSettingsOnUiAsync(effectiveQa, changed).ConfigureAwait(false);
            return;
        }

        if (geoResult.Outcome is ProxyTransportOutcome.AuthenticationFailed or
            ProxyTransportOutcome.MissingCredentials or
            ProxyTransportOutcome.ConnectionFailed or
            ProxyTransportOutcome.NameResolutionFailed)
        {
            ActivateProxyPreflightFailure(draft.Protocol, geoResult.Outcome, geoResult.Detail);
            return;
        }

        // If default external geolocation lookup failed (e.g. air-gapped or restricted sandbox proxy),
        // run a direct proxy handshake check to distinguish a broken/407 proxy from an offline geo host.
        if (resolver is ProxyTransportTester directTester && string.IsNullOrWhiteSpace(standardStartupGeoEndpoint))
        {
            try
            {
                var handshake = await Task.Run(
                    () => directTester.TestProxyHandshakeAsync(draft, credentials, cancellation),
                    cancellation).ConfigureAwait(false);
                if (cancellation.IsCancellationRequested || closing || IsDisposed)
                    return;
                if (handshake.Outcome != ProxyTransportOutcome.Connected)
                    ActivateProxyPreflightFailure(draft.Protocol, handshake.Outcome, handshake.Detail);
            }
            catch (OperationCanceledException) { }
            return;
        }

        if (geoResult.Outcome is ProxyTransportOutcome.TimedOut or ProxyTransportOutcome.TlsFailed or ProxyTransportOutcome.EndpointOrProxyFailed)
        {
            ActivateProxyPreflightFailure(draft.Protocol, geoResult.Outcome, geoResult.Detail);
        }
    }

    internal async Task<ProxyLeakLatencyReport?> RunPreflightLeakAndLatencyCheckAsync(bool showDialog = true)
    {
        if (closing || IsDisposed)
            return null;

        PostStatusMessage("Running Pre-Flight Leak & Latency Check\u2026");

        var profileSlugSnapshot = standardProfileName ?? "default";
        var profilesRootSnapshot = standardProfilesRoot;
        var profileLeaseSnapshot = standardProfileLease;
        var proxyStatusSnapshot = Volatile.Read(ref standardProxyStatus);
        var activeQaSnapshot = Volatile.Read(ref standardQaSettings);

        using var checkCts = CancellationTokenSource.CreateLinkedTokenSource(lifecycleProxyVerifyCts.Token);
        checkCts.CancelAfter(TimeSpan.FromSeconds(8));

        ProxyDraft? draft = null;
        ProxyCredentials? credentials = null;

        if (profilesRootSnapshot is not null && profileLeaseSnapshot is not null && standardProfileName is not null)
        {
            try
            {
                (draft, credentials) = await Task.Run(() =>
                {
                    var profileRepo = new ProfileRepository(profilesRootSnapshot);
                    var def = profileRepo.GetOrMigrate(profileSlugSnapshot, profileLeaseSnapshot);
                    var proxyRepo = new ProxyRepository(profilesRootSnapshot);
                    var saved = proxyRepo.Get(def, profileLeaseSnapshot);
                    if (saved is null || saved.Settings.Protocol == ProxyProtocol.Direct)
                        return ((ProxyDraft?)null, (ProxyCredentials?)null);

                    ProxyCredentials? creds = null;
                    if (saved.Settings.AuthenticationRequired &&
                        saved.Settings.CredentialId is Guid credId &&
                        credId != Guid.Empty)
                    {
                        var vault = new ProxyCredentialVault(profilesRootSnapshot);
                        creds = vault.Read(def.Id, credId);
                        ProxyValidation.ValidateCredentialsForProtocol(saved.Settings.Protocol, creds);
                    }
                    return ((ProxyDraft?)saved.Settings, creds);
                }, checkCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                PostStatusMessage("Pre-flight leak check timed out.");
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                proxyStatusSnapshot = ProfileProxyStatus.FailClosedError(ProxyProtocol.Http, ex.Message);
            }
        }

        ProxyGeoLocationResult? geoResult = null;
        ProxyHeaderEchoResult? headerResult = null;

        if (draft is not null && draft.Protocol != ProxyProtocol.Direct && !proxyStatusSnapshot.IsFailClosed)
        {
            var defaultTester = new ProxyTransportTester(TimeSpan.FromSeconds(6));
            var geoResolver = standardStartupGeoResolver ?? defaultTester;
            var headerProbe = HeaderEchoProbeForTests ?? (standardStartupGeoResolver as IProxyHeaderEchoProbe) ?? defaultTester;
            var geoEndpoint = standardStartupGeoEndpoint;
            var echoEndpoint = HeaderEchoEndpointForTests;

            var geoTask = Task.Run(async () =>
            {
                try
                {
                    return await geoResolver.ResolveGeoAsync(draft, credentials, geoEndpoint, checkCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return new ProxyGeoLocationResult(
                        draft.Protocol,
                        ProxyTransportOutcome.TimedOut,
                        DateTimeOffset.UtcNow,
                        TimeSpan.FromSeconds(6),
                        null,
                        null,
                        null,
                        "Geolocation lookup timed out.");
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException)
                {
                    return new ProxyGeoLocationResult(
                        draft.Protocol,
                        ProxyTransportOutcome.ConnectionFailed,
                        DateTimeOffset.UtcNow,
                        TimeSpan.Zero,
                        null,
                        null,
                        null,
                        ex.Message);
                }
            });

            var echoTask = Task.Run(async () =>
            {
                try
                {
                    return await headerProbe.ProbeHeadersAsync(draft, credentials, echoEndpoint, checkCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return new ProxyHeaderEchoResult(
                        draft.Protocol,
                        ProxyTransportOutcome.TimedOut,
                        DateTimeOffset.UtcNow,
                        TimeSpan.FromSeconds(6),
                        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                        Array.Empty<string>(),
                        "Header echo lookup timed out.");
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException)
                {
                    return new ProxyHeaderEchoResult(
                        draft.Protocol,
                        ProxyTransportOutcome.ConnectionFailed,
                        DateTimeOffset.UtcNow,
                        TimeSpan.Zero,
                        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                        Array.Empty<string>(),
                        ex.Message);
                }
            });

            await Task.WhenAll(geoTask, echoTask).ConfigureAwait(false);
            geoResult = await geoTask.ConfigureAwait(false);
            headerResult = await echoTask.ConfigureAwait(false);
        }

        if (closing || IsDisposed)
            return null;

        var report = ProxyPreflightLeakEvaluator.Evaluate(
            profileSlugSnapshot,
            proxyStatusSnapshot,
            draft,
            activeQaSnapshot,
            geoResult,
            headerResult);

        LastPreflightReportForTests = report;

        var uiTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void ApplyPreflightUi()
        {
            try
            {
                if (closing || IsDisposed)
                {
                    uiTcs.TrySetResult();
                    return;
                }

                preflightStatusBadge.Text = report.StatusBarBadgeText;
                preflightStatusBadge.ToolTipText = string.Join("\n", report.Findings.Select(f => f.Message));
                if (!SystemInformation.HighContrast)
                {
                    preflightStatusBadge.ForeColor = report.OverallSeverity switch
                    {
                        PreflightCheckSeverity.Pass => Color.FromArgb(18, 94, 48),
                        PreflightCheckSeverity.Warn => Color.FromArgb(146, 84, 8),
                        _ => Color.FromArgb(164, 28, 36)
                    };
                }
                preflightStatusBadge.Visible = true;
                if (tabs.SelectedTab is { IsDisposed: false } activePage)
                    activePage.Tag = report.SummaryHeadline;
                status.Text = report.SummaryHeadline;

                if (showDialog)
                {
                    if (preflightCheckWindow is { IsDisposed: false })
                    {
                        preflightCheckWindow.ApplyReport(report);
                        preflightCheckWindow.BringToFront();
                    }
                    else if (ShowPreflightDialogModelessForTests)
                    {
                        preflightCheckWindow = new PreflightLeakCheckForm(
                            report,
                            () => RunPreflightLeakAndLatencyCheckAsync(showDialog: false))
                        {
                            ShowInTaskbar = false,
                            StartPosition = FormStartPosition.Manual,
                            Location = new Point(-32000, -32000)
                        };
                        preflightCheckWindow.Show(this);
                    }
                    else
                    {
                        using var modal = new PreflightLeakCheckForm(
                            report,
                            () => RunPreflightLeakAndLatencyCheckAsync(showDialog: false));
                        preflightCheckWindow = modal;
                        try
                        {
                            modal.ShowDialog(this);
                        }
                        finally
                        {
                            preflightCheckWindow = null;
                        }
                    }
                }

                uiTcs.TrySetResult();
            }
            catch (Exception ex)
            {
                uiTcs.TrySetException(ex);
            }
        }

        if (InvokeRequired)
        {
            if (IsHandleCreated && !closing && !IsDisposed)
            {
                Post(ApplyPreflightUi);
                await uiTcs.Task.ConfigureAwait(false);
            }
        }
        else
        {
            ApplyPreflightUi();
            await uiTcs.Task.ConfigureAwait(false);
        }

        return report;
    }

    internal async Task<ProxyGeoLocationResult?> VerifyActiveProxyAndDetectDriftAsync(
        bool isUserInitiated,
        bool resetBaseline = false)
    {
        if (closing || IsDisposed)
            return null;

        if (!isUserInitiated)
        {
            if (!await proxyVerifyGate.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false))
                return null;
        }
        else
        {
            await proxyVerifyGate.WaitAsync().ConfigureAwait(false);
        }

        try
        {
            if (closing || IsDisposed)
                return null;

            if (!isUserInitiated && !resetBaseline)
            {
                var lastTicks = Interlocked.Read(ref lastProxyGeoVerifiedUtcTicks);
                if (lastTicks > 0 && (CurrentUtcNow - new DateTimeOffset(lastTicks, TimeSpan.Zero)) < AutoNewTabProxyVerifyInterval)
                    return null;
            }
            if (!isUserInitiated)
                Interlocked.Exchange(ref lastProxyGeoVerifiedUtcTicks, CurrentUtcNow.UtcTicks);

            var profilesRootSnapshot = standardProfilesRoot;
            var profileLeaseSnapshot = standardProfileLease;
            var profileNameSnapshot = standardProfileName;
            if (profilesRootSnapshot is null || profileLeaseSnapshot is null || profileNameSnapshot is null)
            {
                if (isUserInitiated)
                    PostStatusMessage("Direct networking active (no saved profile proxy configured).");
                return null;
            }

            if (isUserInitiated)
                PostStatusMessage("Verifying proxy exit IP & region\u2026");

            using var verifyCts = CancellationTokenSource.CreateLinkedTokenSource(lifecycleProxyVerifyCts.Token);
            verifyCts.CancelAfter(BackgroundProxyVerifyTimeout);

            ProfileDefinition definition;
            ProxyConfiguration? savedProxy;
            try
            {
                (definition, savedProxy) = await Task.Run(() =>
                {
                    var profileRepo = new ProfileRepository(profilesRootSnapshot);
                    var def = profileRepo.GetOrMigrate(profileNameSnapshot, profileLeaseSnapshot);
                    var proxyRepo = new ProxyRepository(profilesRootSnapshot);
                    var cfg = proxyRepo.Get(def, profileLeaseSnapshot);
                    return (def, cfg);
                }, verifyCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (isUserInitiated && !closing && !IsDisposed)
                    PostStatusMessage("Proxy verification timed out.");
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                if (isUserInitiated)
                    PostStatusMessage("Could not read saved proxy settings: " + ex.Message);
                return null;
            }

            if (savedProxy is null || savedProxy.Settings.Protocol == ProxyProtocol.Direct)
            {
                if (isUserInitiated)
                    PostStatusMessage("Direct networking active (no proxy configured for this profile).");
                return null;
            }

            var draft = savedProxy.Settings;
            ProxyCredentials? credentials = null;
            if (draft.AuthenticationRequired)
            {
                if (draft.CredentialId is not Guid credId || credId == Guid.Empty)
                {
                    if (isUserInitiated)
                        ActivateProxyPreflightFailure(draft.Protocol, ProxyTransportOutcome.MissingCredentials, "Saved proxy credentials are missing.");
                    return null;
                }
                try
                {
                    credentials = await Task.Run(() =>
                    {
                        var vault = new ProxyCredentialVault(profilesRootSnapshot);
                        var read = vault.Read(definition.Id, credId);
                        ProxyValidation.ValidateCredentialsForProtocol(draft.Protocol, read);
                        return read;
                    }, verifyCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    if (isUserInitiated && !closing && !IsDisposed)
                        PostStatusMessage("Proxy verification timed out.");
                    return null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    if (isUserInitiated)
                        ActivateProxyPreflightFailure(draft.Protocol, ProxyTransportOutcome.MissingCredentials, ex.Message);
                    return null;
                }
            }

            var resolver = standardStartupGeoResolver ?? new ProxyTransportTester(BackgroundProxyVerifyTimeout);
            ProxyGeoLocationResult geoResult;
            try
            {
                geoResult = await Task.Run(
                    () => resolver.ResolveGeoAsync(draft, credentials, standardStartupGeoEndpoint, verifyCts.Token),
                    verifyCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (isUserInitiated && !closing && !IsDisposed)
                    PostStatusMessage("Proxy verification timed out.");
                return null;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException)
            {
                if (isUserInitiated)
                    ActivateProxyPreflightFailure(draft.Protocol, ProxyTransportOutcome.ConnectionFailed, ex.Message);
                else
                    diagnosticsLogger.LogCdpOrIsolationWarning("BackgroundProxyVerify", $"{ex.GetType().Name}: {ex.Message}");
                return null;
            }

            if (closing || IsDisposed)
                return geoResult;

            if (geoResult.Outcome == ProxyTransportOutcome.Connected && geoResult.RegionalSettings is { } synced)
            {
                Interlocked.Exchange(ref lastProxyGeoVerifiedUtcTicks, CurrentUtcNow.UtcTicks);

                if (Volatile.Read(ref standardProxyStatus).IsFailClosed && !standardDeveloperCliOverride && standardDeveloperGateway is not null)
                {
                    var vault = new ProxyCredentialVault(profilesRootSnapshot);
                    var restoredStatus = await standardDeveloperGateway.ApplyProfileProxyAsync(savedProxy, definition.Id, vault).ConfigureAwait(false);
                    Volatile.Write(ref standardProxyStatus, restoredStatus);
                }

                var newIp = geoResult.ReportedIp;
                var newCountry = !string.IsNullOrWhiteSpace(geoResult.CountryCode)
                    ? geoResult.CountryCode.Trim().ToUpperInvariant()
                    : (ProxyGeoMapper.ExtractCountryFromLocale(synced.QaLocale) ?? "??");

                var startupIp = Volatile.Read(ref baselineProxyExitIp);
                var startupCountry = Volatile.Read(ref baselineProxyCountryCode);
                var prevIp = Volatile.Read(ref lastObservedProxyExitIp) ?? startupIp;
                var prevCountry = Volatile.Read(ref lastObservedProxyCountryCode) ?? startupCountry;

                if (resetBaseline || (string.IsNullOrWhiteSpace(startupIp) && string.IsNullOrWhiteSpace(startupCountry)))
                {
                    Volatile.Write(ref baselineProxyExitIp, newIp);
                    Volatile.Write(ref baselineProxyCountryCode, newCountry);
                    Volatile.Write(ref lastObservedProxyExitIp, newIp);
                    Volatile.Write(ref lastObservedProxyCountryCode, newCountry);
                    startupIp = newIp;
                    startupCountry = newCountry;
                    prevIp = newIp;
                    prevCountry = newCountry;
                }

                var ipChangedSinceLast = !string.IsNullOrWhiteSpace(prevIp) &&
                                         !string.IsNullOrWhiteSpace(newIp) &&
                                         !string.Equals(prevIp, newIp, StringComparison.OrdinalIgnoreCase);
                var countryChangedSinceLast = !string.IsNullOrWhiteSpace(prevCountry) &&
                                              !string.IsNullOrWhiteSpace(newCountry) &&
                                              !string.Equals(prevCountry, newCountry, StringComparison.OrdinalIgnoreCase);
                var ipDriftedFromStartup = !string.IsNullOrWhiteSpace(startupIp) &&
                                           !string.IsNullOrWhiteSpace(newIp) &&
                                           !string.Equals(startupIp, newIp, StringComparison.OrdinalIgnoreCase);
                var countryDriftedFromStartup = !string.IsNullOrWhiteSpace(startupCountry) &&
                                                !string.IsNullOrWhiteSpace(newCountry) &&
                                                !string.Equals(startupCountry, newCountry, StringComparison.OrdinalIgnoreCase);

                var driftDetected = ipChangedSinceLast || countryChangedSinceLast || ipDriftedFromStartup || countryDriftedFromStartup;

                Volatile.Write(ref lastObservedProxyExitIp, newIp);
                Volatile.Write(ref lastObservedProxyCountryCode, newCountry);

                var currentQa = Volatile.Read(ref standardQaSettings);
                var regionNeedsUpdate = driftDetected || ProxyGeoMapper.NeedsRegionalSyncUpdate(currentQa, synced, newCountry);
                var effectiveQa = regionNeedsUpdate ? synced : currentQa;

                if (regionNeedsUpdate)
                {
                    Volatile.Write(ref standardQaSettings, synced);
                    if (!string.IsNullOrWhiteSpace(standardProfileDirectory))
                    {
                        try { new QaRegionalSettingsStore(standardProfileDirectory).Save(synced); }
                        catch (IOException) { }
                    }
                }

                var badge = $"{effectiveQa.QaTimezoneId} ({effectiveQa.QaLocale})";
                Volatile.Write(ref lastSyncedRegionShortBadge, badge);

                if (driftDetected)
                {
                    var oldIpLabel = ipChangedSinceLast
                        ? prevIp!
                        : (!string.IsNullOrWhiteSpace(startupIp) ? startupIp! : (prevCountry ?? "previous"));
                    var newIpLabel = !string.IsNullOrWhiteSpace(newIp) ? newIp : "updated-ip";
                    var driftWarning = $"Proxy IP changed: {oldIpLabel} \u2192 {newIpLabel} ({newCountry}) \u2014 re-syncing region";
                    Volatile.Write(ref lastSyncedRegionStatusNote, $"{driftWarning} ({effectiveQa.QaTimezoneId} \u2022 {effectiveQa.QaLocale})");
                    diagnosticsLogger.LogCdpOrIsolationWarning(
                        "ProxyIpDrift",
                        $"{driftWarning} -> {effectiveQa.QaTimezoneId}, {effectiveQa.QaLocale}");

                    await ApplyLiveRegionalSettingsOnUiAsync(effectiveQa, reapplyToOpenTabs: true, explicitStatusOverride: driftWarning).ConfigureAwait(false);
                }
                else
                {
                    var verifiedMsg = !string.IsNullOrWhiteSpace(newIp)
                        ? $"Proxy verified: {newIp} ({newCountry}) \u2022 {effectiveQa.QaTimezoneId} ({effectiveQa.QaLocale})"
                        : $"Proxy verified: {effectiveQa.QaTimezoneId} ({effectiveQa.QaLocale})";
                    Volatile.Write(ref lastSyncedRegionStatusNote, verifiedMsg);
                    await ApplyLiveRegionalSettingsOnUiAsync(
                        effectiveQa,
                        reapplyToOpenTabs: regionNeedsUpdate,
                        explicitStatusOverride: isUserInitiated ? verifiedMsg : null).ConfigureAwait(false);
                }

                return geoResult;
            }

            if (!isUserInitiated)
            {
                // Background periodic new-tab checks must never fail-close or sever an active proxy tunnel
                // when an external geo service is slow, rate-limited, or unreachable.
                diagnosticsLogger.LogCdpOrIsolationWarning(
                    "BackgroundProxyVerify",
                    $"Non-fatal background proxy geo check outcome={geoResult.Outcome}: {geoResult.Detail}");
                return geoResult;
            }

            if (geoResult.Outcome is ProxyTransportOutcome.AuthenticationFailed or
                ProxyTransportOutcome.MissingCredentials or
                ProxyTransportOutcome.ConnectionFailed or
                ProxyTransportOutcome.NameResolutionFailed)
            {
                ActivateProxyPreflightFailure(draft.Protocol, geoResult.Outcome, geoResult.Detail);
                return geoResult;
            }

            if (geoResult.Outcome is ProxyTransportOutcome.TimedOut or
                ProxyTransportOutcome.TlsFailed or
                ProxyTransportOutcome.EndpointOrProxyFailed)
            {
                if (resolver is ProxyTransportTester directTester && string.IsNullOrWhiteSpace(standardStartupGeoEndpoint))
                {
                    try
                    {
                        using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(lifecycleProxyVerifyCts.Token);
                        handshakeCts.CancelAfter(TimeSpan.FromSeconds(3));
                        var handshake = await Task.Run(
                            () => directTester.TestProxyHandshakeAsync(draft, credentials, handshakeCts.Token),
                            handshakeCts.Token).ConfigureAwait(false);
                        if (handshake.Outcome == ProxyTransportOutcome.Connected)
                        {
                            PostStatusMessage("Proxy tunnel reachable; external IP geolocation lookup timed out or was rate-limited.");
                            return geoResult;
                        }
                        ActivateProxyPreflightFailure(draft.Protocol, handshake.Outcome, handshake.Detail);
                        return geoResult;
                    }
                    catch (OperationCanceledException)
                    {
                        PostStatusMessage("Proxy verification timed out.");
                        return geoResult;
                    }
                }
                ActivateProxyPreflightFailure(draft.Protocol, geoResult.Outcome, geoResult.Detail);
            }
            else
            {
                PostStatusMessage($"Proxy check inconclusive: {geoResult.Detail}");
            }

            return geoResult;
        }
        finally
        {
            proxyVerifyGate.Release();
        }
    }

    private void PostStatusMessage(string message)
    {
        void SetUi()
        {
            if (closing || IsDisposed) return;
            if (tabs.SelectedTab is { IsDisposed: false } activePage)
                activePage.Tag = message;
            status.Text = message;
        }
        if (InvokeRequired) Post(SetUi);
        else SetUi();
    }

    private void HandleGatewayUpstreamErrorTransition()
    {
        if (closing || IsDisposed) return;
        UpdateStandardProxyStatusBar();
        if (string.IsNullOrWhiteSpace(standardDeveloperGateway?.LastUpstreamError) &&
            !Volatile.Read(ref standardProxyStatus).IsFailClosed)
        {
            foreach (var page in tabs.TabPages.Cast<TabPage>())
            {
                if (page.Tag is string tagText && tagText.StartsWith("Proxy error (", StringComparison.Ordinal))
                    page.Tag = "Ready";
            }
            if (status.Text is { } currentStatus && currentStatus.StartsWith("Proxy error (", StringComparison.Ordinal))
                UpdateNavigation();
        }
    }

    private void ActivateProxyPreflightFailure(ProxyProtocol protocol, ProxyTransportOutcome outcome, string detail)
    {
        if (closing || IsDisposed) return;
        var cleanDetail = string.IsNullOrWhiteSpace(detail) ? outcome.ToString() : detail.Trim().TrimEnd('.');
        var warning = outcome == ProxyTransportOutcome.AuthenticationFailed
            ? $"Proxy authentication failed ({cleanDetail}) — check proxy credentials"
            : $"Cannot connect to proxy ({cleanDetail}) — check proxy host/port";

        try { standardDeveloperGateway?.FailClose(); }
        catch { }

        var failedStatus = ProfileProxyStatus.FailClosedError(protocol, warning);
        Volatile.Write(ref standardProxyStatus, failedStatus);
        Volatile.Write(ref lastSyncedRegionStatusNote, null);
        Volatile.Write(ref lastSyncedRegionShortBadge, null);

        void ApplyWarningUi()
        {
            if (closing || IsDisposed) return;
            UpdateStandardProxyStatusBar();
            UpdateNavigation();
            RefreshStandardWebView2ProxyDiagnostics();
        }
        if (InvokeRequired) Post(ApplyWarningUi);
        else ApplyWarningUi();
    }

    private async Task ApplyLiveRegionalSettingsOnUiAsync(
        QaRegionalSettings updatedQa,
        bool reapplyToOpenTabs,
        string? explicitStatusOverride = null)
    {
        if (!reapplyToOpenTabs && string.IsNullOrWhiteSpace(explicitStatusOverride))
        {
            if (closing || IsDisposed) return;
            if (InvokeRequired)
            {
                if (IsHandleCreated) Post(UpdateStandardProxyStatusBar);
            }
            else
            {
                UpdateStandardProxyStatusBar();
            }
            return;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task ApplyCoreAsync()
        {
            try
            {
                if (closing || IsDisposed)
                {
                    tcs.TrySetResult();
                    return;
                }
                UpdateStandardProxyStatusBar();
                if (!string.IsNullOrWhiteSpace(explicitStatusOverride))
                {
                    if (tabs.SelectedTab is { IsDisposed: false } activePageEarly)
                        activePageEarly.Tag = explicitStatusOverride;
                    status.Text = explicitStatusOverride;
                }
                if (reapplyToOpenTabs)
                {
                    foreach (var tab in standardWebViewTabs.Values.ToArray())
                    {
                        if (closing || IsDisposed) break;
                        if (tab.CoreWebView2 is null) continue;
                        await tab.UpdateRegionalSettingsAsync(updatedQa);
                    }
                }
                UpdateStandardProxyStatusBar();
                if (!string.IsNullOrWhiteSpace(explicitStatusOverride))
                {
                    if (tabs.SelectedTab is { IsDisposed: false } activePage)
                        activePage.Tag = explicitStatusOverride;
                    status.Text = explicitStatusOverride;
                }
                else
                {
                    UpdateNavigation();
                }
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }

        if (InvokeRequired)
        {
            if (!IsHandleCreated || closing || IsDisposed) return;
            Post(() => _ = ApplyCoreAsync());
            await tcs.Task.ConfigureAwait(false);
        }
        else
        {
            await ApplyCoreAsync().ConfigureAwait(false);
        }
    }

    private void UpdateStandardProxyStatusBar()
    {
        var current = Volatile.Read(ref standardProxyStatus);
        var upstreamErr = standardDeveloperGateway?.LastUpstreamError;
        var regionBadge = Volatile.Read(ref lastSyncedRegionShortBadge);
        if (current.IsFailClosed && current.ErrorMessage is { } error)
        {
            proxyStatusLabel.Text = $"Standard application proxy — fail-closed ({error}) |";
            proxyStatusLabel.ToolTipText = $"{current.ProxyModeText}: {error}";
        }
        else if (current.IsActiveProxy && !string.IsNullOrWhiteSpace(upstreamErr))
        {
            proxyStatusLabel.Text = $"Standard application proxy — upstream error ({upstreamErr}) |";
            proxyStatusLabel.ToolTipText = $"{current.ProxyModeText}: {upstreamErr}";
        }
        else if (current.IsActiveProxy && !string.IsNullOrWhiteSpace(regionBadge))
        {
            var baseLabel = current.StatusBarLabel.TrimEnd().TrimEnd('|').TrimEnd();
            proxyStatusLabel.Text = $"{baseLabel} \u00b7 Region: {regionBadge} |";
            proxyStatusLabel.ToolTipText = $"{current.ProxyModeText} \u2022 Synced region: {regionBadge}";
        }
        else
        {
            proxyStatusLabel.Text = current.StatusBarLabel;
            proxyStatusLabel.ToolTipText = current.ProxyModeText;
        }
    }

    private void RefreshStandardWebView2ProxyDiagnostics()
    {
        foreach (var tab in standardWebViewTabs.Values.ToArray())
            tab.RefreshDiagnosticsIfActive();
    }

    internal async Task<ProfileProxyStatus> ApplyStandardProfileProxyLiveAsync(
        Guid profileId, IProxyCredentialVault vault, ProxyConfiguration saved)
    {
        if (standardDeveloperCliOverride || standardDeveloperGateway is null)
            return Volatile.Read(ref standardProxyStatus);

        var applied = await standardDeveloperGateway.ApplyProfileProxyAsync(saved, profileId, vault);
        if (!applied.IsActiveProxy)
        {
            Volatile.Write(ref baselineProxyExitIp, null);
            Volatile.Write(ref baselineProxyCountryCode, null);
            Volatile.Write(ref lastObservedProxyExitIp, null);
            Volatile.Write(ref lastObservedProxyCountryCode, null);
            Interlocked.Exchange(ref lastProxyGeoVerifiedUtcTicks, 0);
            if (!applied.IsFailClosed)
            {
                Volatile.Write(ref lastSyncedRegionStatusNote, null);
                Volatile.Write(ref lastSyncedRegionShortBadge, null);
            }
        }
        else
        {
            _ = VerifyActiveProxyAndDetectDriftAsync(isUserInitiated: false, resetBaseline: true);
        }
        void ApplyUi()
        {
            if (IsDisposed || closing) return;
            Volatile.Write(ref standardProxyStatus, applied);
            UpdateStandardProxyStatusBar();
            status.Text = applied.IsFailClosed && applied.ErrorMessage is { } error
                ? "Proxy error (fail-closed — traffic blocked): " + error
                : applied.ProxyModeText;
            RefreshStandardWebView2ProxyDiagnostics();
        }
        if (InvokeRequired) BeginInvoke((Action)ApplyUi);
        else ApplyUi();
        return applied;
    }

    internal IProxyConfigurationEditor? CreateActiveStandardProfileProxyEditor() =>
        standardProfilesRoot is not null && standardProfileLease is not null
            ? new HeldLeaseProxyConfigurationEditor(
                new ProxyRepository(standardProfilesRoot),
                new ProxyCredentialVault(standardProfilesRoot),
                standardProfileLease)
            : null;

    internal void ApplyActiveStandardProfileFromBulk(ProfileDefinition profile, ProxyConfiguration saved)
    {
        if (closing || closeComplete || IsDisposed || standardProfilesRoot is null) return;
        var vault = new ProxyCredentialVault(standardProfilesRoot);
        _ = ApplyStandardProfileProxyLiveAsync(profile.Id, vault, saved);
    }

    internal void OpenStandardProxySettings()
    {
        if (closing || closeComplete || IsDisposed || standardProfilesRoot is null ||
            standardProfileLease is null || standardProfileName is null) return;
        if (proxyWindow is not null && !proxyWindow.IsDisposed)
        {
            proxyWindow.BringToFront();
            return;
        }
        try
        {
            var definition = new ProfileRepository(standardProfilesRoot).GetOrMigrate(standardProfileName, standardProfileLease);
            var proxyRepository = new ProxyRepository(standardProfilesRoot);
            var proxyVault = new ProxyCredentialVault(standardProfilesRoot);
            var editor = new HeldLeaseProxyConfigurationEditor(proxyRepository, proxyVault, standardProfileLease);
            var transfer = new ProxyConfigurationTransfer(standardProfilesRoot, proxyRepository);
            var saved = editor.Load(definition);
            var tester = new ProxyTransportTester();
            var profilePath = BrowserPolicy.ProfilePath(standardProfilesRoot, standardProfileName);
            using var dialog = new ProxySettingsForm(
                editor: editor,
                profile: definition,
                original: saved,
                transfer: transfer,
                transportTester: tester,
                credentialVault: proxyVault,
                isLiveProfile: true,
                hasCliProxyOverride: standardDeveloperCliOverride,
                activeStatus: Volatile.Read(ref standardProxyStatus),
                onSavedLiveAsync: updated => ApplyStandardProfileProxyLiveAsync(definition.Id, proxyVault, updated),
                geoResolver: tester,
                onRegionalSettingsSynced: synced =>
                {
                    var store = new QaRegionalSettingsStore(profilePath);
                    var existingQa = store.Load();
                    var mergedQa = synced.QaLatitude.HasValue
                        ? synced
                        : synced with
                        {
                            QaLatitude = existingQa.QaLatitude,
                            QaLongitude = existingQa.QaLongitude,
                            QaAccuracyMeters = existingQa.QaAccuracyMeters
                        };
                    mergedQa.Validate();
                    store.Save(mergedQa);
                    Volatile.Write(ref standardQaSettings, mergedQa);
                    Volatile.Write(ref lastSyncedRegionShortBadge, $"{mergedQa.QaTimezoneId} ({mergedQa.QaLocale})");
                    Volatile.Write(ref lastSyncedRegionStatusNote, $"Synced region from proxy: {mergedQa.QaTimezoneId} \u2022 {mergedQa.QaLocale}");
                    _ = ApplyLiveRegionalSettingsOnUiAsync(mergedQa, reapplyToOpenTabs: true);
                },
                lastUpstreamError: standardDeveloperGateway?.LastUpstreamError);
            proxyWindow = dialog;
            if (dialog.ShowDialog(this) == DialogResult.OK && !IsDisposed && !closing && dialog.SavedMessage is { } message)
            {
                status.Text = dialog.SyncedRegionalSettings is { } syncedQa
                    ? $"{message} Synced Regional QA ({syncedQa.QaTimezoneId}, {syncedQa.QaLocale})."
                    : message;
            }
            else if (!IsDisposed && !closing && dialog.SyncedRegionalSettings is { } syncedOnly)
            {
                status.Text = $"Synced Regional QA from proxy ({syncedOnly.QaTimezoneId}, {syncedOnly.QaLocale}; takes full effect on restart).";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            if (!IsDisposed) status.Text = "Could not open proxy settings: " + ex.Message;
        }
        finally
        {
            proxyWindow = null;
        }
    }

    private bool DispatchStandardWebView2Shortcut(Keys keys)
    {
        if (closing || closeComplete || IsDisposed || !IsHandleCreated) return false;
        var bookmarksActive = bookmarks is not null;
        if (!bookmarksActive &&
            (keys == (Keys.Control | Keys.D) ||
             keys == (Keys.Control | Keys.Shift | Keys.B) ||
             keys == (Keys.Control | Keys.Shift | Keys.O)))
        {
            return false;
        }
        Keys[] supported =
        [
            Keys.Control | Keys.D,
            Keys.Control | Keys.Shift | Keys.B,
            Keys.Control | Keys.Shift | Keys.O,
            Keys.Control | Keys.H,
            Keys.Control | Keys.J,
            Keys.Control | Keys.Shift | Keys.Delete,
            Keys.Control | Keys.L,
            Keys.Alt | Keys.D,
            Keys.Control | Keys.T,
            Keys.Control | Keys.Shift | Keys.T,
            Keys.Control | Keys.W,
            Keys.Control | Keys.R,
            Keys.Control | Keys.Shift | Keys.R,
            Keys.Control | Keys.F5,
            Keys.Control | Keys.Tab,
            Keys.Control | Keys.Shift | Keys.Tab,
            Keys.Control | Keys.D1,
            Keys.Control | Keys.D2,
            Keys.Control | Keys.D3,
            Keys.Control | Keys.D4,
            Keys.Control | Keys.D5,
            Keys.Control | Keys.D6,
            Keys.Control | Keys.D7,
            Keys.Control | Keys.D8,
            Keys.Control | Keys.D9,
            Keys.Control | Keys.NumPad1,
            Keys.Control | Keys.NumPad2,
            Keys.Control | Keys.NumPad3,
            Keys.Control | Keys.NumPad4,
            Keys.Control | Keys.NumPad5,
            Keys.Control | Keys.NumPad6,
            Keys.Control | Keys.NumPad7,
            Keys.Control | Keys.NumPad8,
            Keys.Control | Keys.NumPad9,
            Keys.Control | Keys.Oemplus,
            Keys.Control | Keys.Shift | Keys.Oemplus,
            Keys.Control | Keys.Add,
            Keys.Control | Keys.OemMinus,
            Keys.Control | Keys.Shift | Keys.OemMinus,
            Keys.Control | Keys.Subtract,
            Keys.Control | Keys.D0,
            Keys.Control | Keys.NumPad0,
            Keys.F12,
            Keys.F5,
            Keys.Escape,
            Keys.Alt | Keys.Left,
            Keys.Alt | Keys.Right
        ];
        if (!supported.Contains(keys)) return false;
        Post(() => HandleShortcut(keys));
        return true;
    }

    private async void OnStandardWebView2Closing(FormClosingEventArgs e)
    {
        if (closeComplete) return;
        e.Cancel = true;
        if (closing) return;
        SaveUiSessionState();
        closing = true;
        try { lifecycleProxyVerifyCts.Cancel(); }
        catch { }
        try { startupProxyPreflightCts?.Cancel(); }
        catch { }
        startupProxyPreflightCts?.Dispose();
        startupProxyPreflightCts = null;
        lifecycleProxyVerifyCts.Dispose();
        closedTabHistory.Clear();
        historyWindow?.Close();
        bookmarksWindow?.Close();
        downloadsWindow?.Close();
        privacyWindow?.Close();
        searchWindow?.Close();
        proxyWindow?.Close();
        preflightCheckWindow?.Close();
        sessionHistory.Clear();

        var hadTabs = standardWebViewTabs.Count > 0;
        foreach (var (page, tab) in standardWebViewTabs.ToArray())
        {
            standardWebViewTabs.Remove(page);
            tab.Dispose();
            tabs.TabPages.Remove(page);
            page.Dispose();
        }

        if (hadTabs && standardEnvironmentTask is { IsCompletedSuccessfully: true } && standardBrowserExited is { } exited)
        {
            try { await exited.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { }
        }

        closeComplete = true;
        if (!IsDisposed && IsHandleCreated)
            BeginInvoke((Action)Close);
    }
}
