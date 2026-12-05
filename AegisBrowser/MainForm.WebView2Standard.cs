using AegisBrowser.Core;
using Microsoft.Web.WebView2.Core;

namespace AegisBrowser;

public sealed partial class MainForm
{
    private readonly string? standardProfileName;
    private readonly string? standardWebViewFolder;
    private readonly string? standardWebViewVersion;
    private readonly Dictionary<TabPage, WebView2StandardTab> standardWebViewTabs = new();
    private Task<CoreWebView2Environment>? standardEnvironmentTask;
    private TaskCompletionSource? standardBrowserExited;
    private readonly PrivacyConfiguration standardStartupConfiguration = new();
    private readonly LoopbackProxyGateway? standardDeveloperGateway;
    private readonly QaRegionalSettings standardQaSettings = new();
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
        var arguments = WebView2ParityPolicy.BuildBrowserArguments(standardStartupConfiguration, standardDeveloperGateway?.Endpoint.Port);
        if (standardQaSettings.QaLocale is { } locale)
            arguments = string.IsNullOrEmpty(arguments) ? $"--lang={locale}" : $"{arguments} --lang={locale}";
        var options = new CoreWebView2EnvironmentOptions
        {
            AdditionalBrowserArguments = arguments,
            EnableTrackingPrevention = WebView2ParityPolicy.TrackingPreventionEnabled(standardStartupConfiguration)
        };
        if (standardQaSettings.QaLocale is { } language) options.Language = language;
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
            if (standardQaSettings.QaTimezoneId is { } zone)
                Environment.SetEnvironmentVariable("TZ", zone);
            environment = await CoreWebView2Environment.CreateAsync(null, standardWebViewFolder!, options);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TZ", previousTimeZone);
            StandardEnvironmentCreationGate.Release();
        }
        environment.BrowserProcessExited += (_, _) => exited.TrySetResult();
        return environment;
    }

    private void NewStandardWebView2Tab(string url)
    {
        if (closing) return;
        if (privacyLoadBlocksTabs)
        {
            status.Text = "Privacy settings unavailable; repair or rename privacy.json and restart this profile.";
            return;
        }

        var page = new TabPage("New tab") { Tag = "Loading…" };
        void Report(string message) => Post(() =>
        {
            if (page.IsDisposed) return;
            page.Tag = message;
            if (tabs.SelectedTab == page) status.Text = message;
        });

        var tab = new WebView2StandardTab(
            ownerForm: this,
            page: page,
            initialUrl: url,
            profileName: standardProfileName ?? "default",
            runtimeVersion: standardWebViewVersion ?? "Evergreen",
            privacy: privacy,
            sessionHistory: sessionHistory,
            packageSmoke: packageSmoke,
            letterboxing: letterboxingAtStartup,
            disableWebGl: disableWebGlAtStartup,
            disableRemoteFonts: disableRemoteFontsAtStartup,
            proxyMode: standardDeveloperGateway is null ? "Browser defaults" : "Standard application proxy — no OS kill switch",
            startupConfiguration: standardStartupConfiguration,
            qaSettings: standardQaSettings,
            reportStatus: Report,
            onCommittedUrl: committedUrl => Post(() =>
            {
                if (page.IsDisposed) return;
                committedUrls[page] = committedUrl;
                if (tabs.SelectedTab == page) UpdateBookmarkStar();
            }),
            onTitleUpdated: rawTitle => Post(() =>
            {
                if (page.IsDisposed) return;
                var title = string.IsNullOrWhiteSpace(rawTitle) ? "New tab" : rawTitle;
                page.Text = title.Length > 28 ? title[..28] + "…" : title;
                page.ToolTipText = title;
                pageTitles[page] = title;
            }),
            onNavigationStateChanged: () => Post(() =>
            {
                if (tabs.SelectedTab == page) UpdateNavigation();
            }),
            dispatchShortcut: DispatchStandardWebView2Shortcut);

        standardWebViewTabs[page] = tab;
        page.Disposed += (_, _) =>
        {
            committedUrls.Remove(page);
            pageTitles.Remove(page);
            if (standardWebViewTabs.Remove(page, out var removed))
                removed.Dispose();
        };

        page.Controls.Add(tab.View);
        tabs.TabPages.Add(page);
        tabs.SelectedTab = page;
        _ = InitializeStandardWebView2TabAsync(page, tab);
    }

    private async Task InitializeStandardWebView2TabAsync(TabPage page, WebView2StandardTab tab)
    {
        try
        {
            var environment = await GetOrCreateStandardEnvironmentAsync();
            if (closing || IsDisposed || page.IsDisposed) return;
            await tab.InitializeAsync(environment);
        }
        catch (Exception ex)
        {
            if (!closing && !IsDisposed && !page.IsDisposed)
            {
                var failure = "WebView2 initialization failed: " + ex.GetType().Name + ". Verify Microsoft Edge WebView2 Runtime is healthy.";
                page.Tag = failure;
                if (tabs.SelectedTab == page) status.Text = failure;
            }
        }
    }

    private void CloseStandardWebView2Tab()
    {
        if (closing || tabs.SelectedTab is not { } page) return;
        if (standardWebViewTabs.Remove(page, out var tab))
            tab.Dispose();
        tabs.TabPages.Remove(page);
        page.Dispose();
        if (tabs.TabCount == 0 && !closing)
            NewTab(BrowserPolicy.DiagnosticsUrl);
    }

    private void RefreshStandardWebView2Privacy()
    {
        foreach (var tab in standardWebViewTabs.Values.ToArray())
            tab.RefreshPrivacyConfiguration();
    }

    private bool DispatchStandardWebView2Shortcut(Keys keys)
    {
        if (closing || closeComplete || IsDisposed || !IsHandleCreated) return false;
        var bookmarksActive = bookmarks is not null;
        if (!bookmarksActive && (keys == (Keys.Control | Keys.D) || keys == (Keys.Control | Keys.Shift | Keys.O)))
            return false;
        Keys[] supported =
        [
            Keys.Control | Keys.D,
            Keys.Control | Keys.Shift | Keys.O,
            Keys.Control | Keys.H,
            Keys.Control | Keys.L,
            Keys.Control | Keys.T,
            Keys.Control | Keys.W,
            Keys.Control | Keys.Tab,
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
        closing = true;
        historyWindow?.Close();
        bookmarksWindow?.Close();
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
