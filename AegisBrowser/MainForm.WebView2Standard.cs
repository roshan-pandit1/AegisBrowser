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
    private Task<CoreWebView2Environment>? standardEnvironmentTask;
    private TaskCompletionSource? standardBrowserExited;
    private readonly PrivacyConfiguration standardStartupConfiguration = new();
    private readonly LoopbackProxyGateway? standardDeveloperGateway;
    private readonly string? standardProfilesRoot;
    private readonly ProfileLease? standardProfileLease;
    private readonly bool standardDeveloperCliOverride;
    private ProfileProxyStatus standardProxyStatus = ProfileProxyStatus.BrowserDefaults();
    private ProxySettingsForm? proxyWindow;
    private readonly QaRegionalSettings standardQaSettings = new();
    private readonly DeviceFingerprintProfile? standardDeviceFingerprint;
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
        var liveRuntimeVersion = DeviceFingerprintProfile.TryParseMajorVersion(standardWebViewVersion, out _)
            ? standardWebViewVersion
            : WebView2RuntimeProbe.CheckInstalledEvergreenRuntime().Version;
        var languageArgs = QaCdpProtocol.AppendBrowserLanguageArguments(
            WebView2ParityPolicy.BuildBrowserArguments(standardStartupConfiguration, standardDeveloperGateway?.Endpoint.Port),
            standardQaSettings);
        var arguments = DeviceFingerprintProtocol.AppendBrowserArguments(
            languageArgs,
            standardDeviceFingerprint,
            liveRuntimeVersion);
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
            if (tabs.SelectedTab == page) status.Text = message;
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
            qaSettings: standardQaSettings,
            deviceFingerprint: standardDeviceFingerprint,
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
            dispatchShortcut: DispatchStandardWebView2Shortcut,
            getUpstreamProxyError: () => standardDeveloperGateway?.LastUpstreamError,
            onNavigationCompletedProxyRefresh: () => Post(UpdateStandardProxyStatusBar),
            openNewWindowAsTabAsync: (environment, targetUri) => OpenNewWindowAsStandardTabAsync(page, environment, targetUri),
            requestCloseTab: () => Post(() => CloseStandardWebView2Tab(page)),
            adoptedTargetUri: adoptedTargetUri);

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
            _ = InitializeStandardWebView2TabAsync(created.Page, created.Tab);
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
        CloseStandardWebView2Tab(page);
    }

    private void CloseStandardWebView2Tab(TabPage page)
    {
        if (closing || IsDisposed || page.IsDisposed || !tabs.TabPages.Contains(page)) return;
        var wasSelected = tabs.SelectedTab == page;
        var closedIndex = tabs.TabPages.IndexOf(page);
        standardTabOpeners.TryGetValue(page, out var openerPage);

        committedUrls.Remove(page);
        pageTitles.Remove(page);
        standardTabOpeners.Remove(page);
        foreach (var child in standardTabOpeners.Where(kvp => kvp.Value == page).Select(kvp => kvp.Key).ToArray())
            standardTabOpeners.Remove(child);

        if (standardWebViewTabs.Remove(page, out var tab))
            tab.Dispose();
        tabs.TabPages.Remove(page);
        page.Dispose();

        if (tabs.TabCount == 0 && !closing)
        {
            NewTab(BrowserPolicy.DiagnosticsUrl);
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
    }

    internal int StandardTabCountForTests => tabs.TabCount;
    internal int SelectedStandardTabIndexForTests => tabs.SelectedIndex;
    internal CoreWebView2? GetStandardTabCoreForTests(int index) =>
        index >= 0 && index < tabs.TabCount && standardWebViewTabs.TryGetValue(tabs.TabPages[index], out var tab)
            ? tab.CoreWebView2
            : null;
    internal string GetStandardTabTitleForTests(int index) =>
        index >= 0 && index < tabs.TabCount ? tabs.TabPages[index].Text : "";

    private void RefreshStandardWebView2Privacy()
    {
        foreach (var tab in standardWebViewTabs.Values.ToArray())
            tab.RefreshPrivacyConfiguration();
    }

    internal ProfileProxyStatus CurrentStandardProxyStatusForTests => Volatile.Read(ref standardProxyStatus);

    private void UpdateStandardProxyStatusBar()
    {
        var current = Volatile.Read(ref standardProxyStatus);
        var upstreamErr = standardDeveloperGateway?.LastUpstreamError;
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
                        : synced with { QaLatitude = existingQa.QaLatitude, QaLongitude = existingQa.QaLongitude };
                    mergedQa.Validate();
                    store.Save(mergedQa);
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
            Keys.Control | Keys.Shift | Keys.Tab,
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
        privacyWindow?.Close();
        searchWindow?.Close();
        proxyWindow?.Close();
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
