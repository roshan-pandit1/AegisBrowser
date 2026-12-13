using AegisBrowser.Core;

namespace AegisBrowser;

public sealed partial class MainForm : Form
{
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill, ShowToolTips = true, AccessibleName = "Browser tabs" };
    private readonly TextBox address = new() { Dock = DockStyle.Fill, AccessibleName = "Address" };
    private readonly ToolStripStatusLabel proxyStatusLabel = new() { Name = "StandardProxyStatus", AccessibleName = "Proxy mode status" };
    private readonly ToolStripStatusLabel status = new() { Text = "Ready", Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button back;
    private readonly Button forward;
    private readonly Button reload;
    private readonly Button bookmarkStar;
    private readonly BookmarkStore? bookmarks;
    private BookmarksManagerForm? bookmarksWindow;
    private readonly Dictionary<TabPage, string> committedUrls = new();
    private readonly Dictionary<TabPage, string> pageTitles = new();
    private readonly PackageSmokeTrace? packageSmoke;
    private readonly SessionHistoryService sessionHistory = new();
    internal SessionHistoryService HistoryForTests => sessionHistory;
    internal Action<bool>? ControlLHandledForTests;
    private HistoryForm? historyWindow;
    private bool closing;
    private bool closeComplete;
    private readonly PrivacySession privacy;
    private readonly PrivacySettingsStore? privacyStore;
    private readonly bool privacyLoadBlocksTabs;
    private readonly string cookiePolicyStatus = "";
    private readonly string webRtcPolicyStatus = "";
    private readonly bool letterboxingAtStartup;
    private readonly bool disableWebGlAtStartup;
    private readonly bool disableRemoteFontsAtStartup;
    private PrivacyForm? privacyWindow;
    private SearchSettings searchSettings = new();
    private readonly SearchSettingsStore? searchStore;
    private SearchSettingsForm? searchWindow;
    internal string SearchEngineId => searchSettings.EngineId;

    public MainForm(string profile, string profilePath, string webView2UserDataFolder, ProfileLease lease, string webView2RuntimeVersion,
        bool compatibilityPreset = false, LoopbackProxyGateway? developerGateway = null, QaRegionalSettings? qaSettings = null,
        string? profilesRoot = null, bool developerCliOverride = false, ProfileProxyStatus? initialProxyStatus = null,
        DeviceFingerprintProfile? deviceFingerprint = null)
        : this(profile, profilePath, privacyLoadWarning: null, bookmarkLease: lease,
               webView2UserDataFolder: webView2UserDataFolder, webView2RuntimeVersion: webView2RuntimeVersion,
               compatibilityPreset: compatibilityPreset, developerGateway: developerGateway, qaSettings: qaSettings,
               profilesRoot: profilesRoot, developerCliOverride: developerCliOverride, initialProxyStatus: initialProxyStatus,
               deviceFingerprint: deviceFingerprint)
    {
    }

    internal MainForm(string profile, string? profilePath, Action<string>? privacyLoadWarning = null,
        ProfileLease? bookmarkLease = null, string? webView2UserDataFolder = null, string? webView2RuntimeVersion = null,
        bool compatibilityPreset = false, LoopbackProxyGateway? developerGateway = null, QaRegionalSettings? qaSettings = null,
        string? profilesRoot = null, bool developerCliOverride = false, ProfileProxyStatus? initialProxyStatus = null,
        DeviceFingerprintProfile? deviceFingerprint = null)
    {
        if (profilePath is not null && bookmarkLease is not null)
        {
            try { bookmarks = new BookmarkStore(profilePath, bookmarkLease); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Shown += (_, _) => MessageBox.Show(this, ex.Message, "Bookmarks unavailable"); }
        }
        packageSmoke = PackageSmokeTrace.Create(profile);
        var configuration = new PrivacyConfiguration();
        string? privacyWarning = null;
        if (profilePath is not null)
        {
            searchStore = new(profilePath);
            try { searchSettings = searchStore.Load(); }
            catch (IOException ex) { Shown += (_, _) => MessageBox.Show(this, ex.Message, "Search settings warning"); }
            privacyStore = new(profilePath, requireExistingDirectory: true);
            try { configuration = privacyStore.Load(); }
            catch (IOException ex) { privacyWarning = ex.Message; }
        }
        if (compatibilityPreset) configuration = (configuration with { Mode = PrivacyMode.WebCompatibility }).Effective();
        standardStartupConfiguration = configuration;
        standardDeveloperGateway = developerGateway;
        standardProfilesRoot = profilesRoot ?? (profilePath is not null ? Path.GetDirectoryName(Path.GetFullPath(profilePath)) : null);
        standardProfileLease = bookmarkLease;
        standardDeveloperCliOverride = developerCliOverride ||
            (developerGateway is not null && initialProxyStatus is null && developerGateway.CurrentMode == GatewayRoutingMode.Upstream);
        standardProxyStatus = initialProxyStatus ??
            (developerGateway is null || developerGateway.CurrentMode == GatewayRoutingMode.Direct
                ? ProfileProxyStatus.BrowserDefaults()
                : ProfileProxyStatus.DeveloperCliOverride());
        standardQaSettings = qaSettings ?? new QaRegionalSettings();
        standardDeviceFingerprint = deviceFingerprint;
        privacyLoadBlocksTabs = privacyWarning is not null;
        privacy = new(configuration);
        letterboxingAtStartup = configuration.LetterboxWebContent;
        disableWebGlAtStartup = configuration.DisableWebGl;
        disableRemoteFontsAtStartup = configuration.DisableRemoteFonts;

        standardProfileName = profile;
        standardWebViewFolder = webView2UserDataFolder;
        standardWebViewVersion = webView2RuntimeVersion ?? "Evergreen";
        var webViewSurface = WebView2ParityPolicy.BuildPrivacySurfaceSummary(configuration);
        cookiePolicyStatus = webViewSurface.CookiePolicyStatus;
        webRtcPolicyStatus = webViewSurface.WebRtcPolicyStatus;

        if (privacyWarning is not null) Shown += (_, _) =>
        {
            var message = privacyWarning + "\n\nNo browser tabs will open until the settings are repaired or renamed and this profile is restarted. " +
                "Renaming the file starts the profile with default privacy settings; review the privacy controls before browsing.";
            if (privacyLoadWarning is null) MessageBox.Show(this, message, "Privacy settings unavailable");
            else privacyLoadWarning(message);
        };

        Text = $"{PreviewStatus.Label} — Aegis Browser — {profile}";
        DesktopStyle.Apply(this);
        ClientSize = new(1150, 740);
        MinimumSize = new(570, 340);
        WebView2WindowGeometry.ApplyScreenClamping(this, standardDeviceFingerprint);

        var shell = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, RowCount = 2, Margin = Padding.Empty
        };
        shell.RowStyles.Add(new(SizeType.AutoSize));
        shell.RowStyles.Add(new(SizeType.AutoSize));
        var tabActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new(8, 4, 8, 4),
            WrapContents = false, AutoSize = true, BackColor = DesktopStyle.Header
        };
        var newTab = MakeButton("New tab", "New tab (Ctrl+T)", () => NewTab(BrowserPolicy.DiagnosticsUrl, focusAddressBar: true));
        var closeTab = MakeButton("Close tab", "Close current tab (Ctrl+W)", CloseTab);
        DesktopStyle.Button(newTab, primary: true);
        closeTab.BackColor = SystemColors.Control;
        tabActions.Controls.AddRange([newTab, closeTab]);
        shell.Controls.Add(tabActions, 0, 0);

        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 8, RowCount = 1, Margin = Padding.Empty, AutoSize = true,
            Padding = new(8, 4, 8, 4), BackColor = DesktopStyle.Surface
        };
        for (var i = 0; i < 3; i++) bar.ColumnStyles.Add(new(SizeType.AutoSize));
        bar.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (var i = 0; i < 4; i++) bar.ColumnStyles.Add(new(SizeType.AutoSize));
        back = MakeButton("←", "Back (Alt+Left)", () => StandardWebViewCurrent?.Back());
        forward = MakeButton("→", "Forward (Alt+Right)", () => StandardWebViewCurrent?.Forward());
        reload = MakeButton("Reload", "Reload (F5)", () =>
        {
            if (StandardWebViewCurrent?.IsLoading == true) StandardWebViewCurrent.Stop();
            else StandardWebViewCurrent?.Reload();
        });
        bar.Controls.Add(back, 0, 0);
        bar.Controls.Add(forward, 1, 0);
        bar.Controls.Add(reload, 2, 0);
        address.Dock = DockStyle.None;
        address.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        address.Margin = new(8, 0, 8, 0);
        bar.Controls.Add(address, 3, 0);
        bookmarkStar = MakeButton("\u2606", "Bookmark this page", EditCurrentBookmark);
        bookmarkStar.Name = "BookmarkStar";
        bookmarkStar.Visible = bookmarks is not null;
        bookmarkStar.AccessibleDescription = "Add or edit a bookmark for the current page.";
        bar.Controls.Add(bookmarkStar, 4, 0);
        var bookmarkTip = new ToolTip();
        bookmarkTip.SetToolTip(bookmarkStar, "Bookmark this page (Ctrl+D)");
        Disposed += (_, _) => bookmarkTip.Dispose();
        bar.Controls.Add(MakeButton("Privacy", "Privacy settings", () =>
        {
            var activeAddress = StandardWebViewCurrent?.Address;
            if (privacyWindow is null || privacyWindow.IsDisposed)
                privacyWindow = new PrivacyForm(privacy, activeAddress, config =>
                {
                    privacy.Apply(config, privacyStore is null ? null : privacyStore.Save);
                    RefreshStandardWebView2Privacy();
                }, cookiePolicyStatus, letterboxingAtStartup, disableWebGlAtStartup, disableRemoteFontsAtStartup, webRtcPolicyStatus);
            privacyWindow.Show(this); privacyWindow.BringToFront();
        }), 5, 0);
        var profiles = MakeButton("Profiles", $"Current profile: {profile}. Open browser profiles", () =>
        {
            var hasActiveLease = standardProfilesRoot is not null && standardProfileLease is not null;
            var manager = new ProfileManagerForm(
                standardProfilesRoot ?? ProfileCatalog.DefaultRoot,
                activeProfileSlug: standardProfileName,
                openActiveProfileProxySettings: hasActiveLease ? OpenStandardProxySettings : null,
                activeProfileProxyEditor: hasActiveLease ? CreateActiveStandardProfileProxyEditor() : null,
                onActiveProfileProxyApplied: hasActiveLease ? ApplyActiveStandardProfileFromBulk : null);
            manager.Show(this);
        });
        bar.Controls.Add(profiles, 6, 0);
        var menu = new ContextMenuStrip();
        var more = MakeButton("More ▾", "More browser actions", () => menu.Show(bar.GetControlFromPosition(7, 0)!, new Point(0, bar.GetControlFromPosition(7, 0)!.Height)));
        var previewStatus = menu.Items.Add("Preview security status", null, (_, _) =>
            MessageBox.Show(this, PreviewStatus.Details, PreviewStatus.Label, MessageBoxButtons.OK, MessageBoxIcon.Information));
        previewStatus.Name = "PreviewSecurityStatus";
        previewStatus.AccessibleName = "Release candidate security status";
        menu.Items.Add("Diagnostics", null, (_, _) => NewTab(BrowserPolicy.DiagnosticsUrl)).Name = "OpenDiagnostics";
        menu.Items.Add("Developer tools (F12)", null, (_, _) => StandardWebViewCurrent?.ShowDevTools());
        menu.Items.Add("Search settings", null, (_, _) =>
        {
            if (searchWindow is null || searchWindow.IsDisposed)
                searchWindow = new SearchSettingsForm(searchSettings, settings =>
                {
                    searchStore?.Save(settings);
                    searchSettings = settings;
                    address.PlaceholderText = "Search " + SearchEngines.Get(settings.EngineId).Name + " or enter address";
                });
            searchWindow.Show(this); searchWindow.BringToFront();
        });
        menu.Items[^1].Name = "OpenSearchSettings";
        var proxyMenu = menu.Items.Add("Proxy settings", null, (_, _) => OpenStandardProxySettings());
        proxyMenu.Name = "OpenProxySettings";
        proxyMenu.AccessibleName = "Proxy settings";
        proxyMenu.Visible = standardProfilesRoot is not null && standardProfileLease is not null;
        var bookmarkMenu = menu.Items.Add("Bookmarks", null, (_, _) => OpenBookmarks());
        bookmarkMenu.Name = "OpenBookmarks";
        bookmarkMenu.Visible = bookmarks is not null;
        menu.Items.Add("History (Ctrl+H)", null, (_, _) => OpenHistory()).Name = "OpenHistory";
        var pauseHistory = menu.Items.Add("Pause history recording", null, (_, _) => sessionHistory.SetPaused(!sessionHistory.IsPaused));
        pauseHistory.Name = "PauseHistory";
        menu.Opening += (_, _) => pauseHistory.Text = sessionHistory.IsPaused ? "Resume history recording (paused)" : "Pause history recording (active)";
        more.Name = "BrowserMore";
        more.ContextMenuStrip = menu;
        bar.Controls.Add(more, 7, 0);
        Disposed += (_, _) => menu.Dispose();
        shell.Controls.Add(bar, 0, 1);
        tabs.Margin = Padding.Empty;
        address.Name = "BrowserAddress";
        address.AccessibleName = "Search or enter address";
        address.PlaceholderText = "Search " + SearchEngines.Get(searchSettings.EngineId).Name + " or enter address";
        address.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            SubmitAddress(address.Text);
        };
        address.Leave += (_, _) => UpdateNavigation();
        var bottom = new StatusStrip();
        bottom.Items.Add(new ToolStripStatusLabel(PreviewStatus.Label)
        {
            Name = "DevelopmentPreviewStatus", AccessibleName = "Release status",
            ToolTipText = PreviewStatus.Details
        });
        bottom.Items.Add(new ToolStripStatusLabel($"Profile: {profile} | WebView2 ({standardWebViewVersion}) · Sandboxed | Permissions: ask by origin |"));
        bottom.Items.Add(proxyStatusLabel);
        bottom.Items.Add(status);
        UpdateStandardProxyStatusBar();
        Controls.Add(tabs);
        Controls.Add(shell);
        Controls.Add(bottom);
        UpdateNavigation();
        UpdateBookmarkStar();
        if (bookmarks is not null) bookmarks.Changed += (_, _) =>
        {
            if (IsDisposed || closing || !IsHandleCreated) return;
            if (InvokeRequired) Post(UpdateBookmarkStar); else UpdateBookmarkStar();
        };
        tabs.SelectedIndexChanged += (_, _) =>
        {
            address.Text = StandardWebViewCurrent?.Address ?? "";
            UpdateNavigation();
            UpdateBookmarkStar();
        };
        Shown += (_, _) => NewTab(BrowserPolicy.DiagnosticsUrl);
        FormClosing += (_, e) => OnStandardWebView2Closing(e);
    }

    internal bool SubmitAddress(string input)
    {
        var result = AddressInputResolver.Resolve(input, searchSettings.EngineId);
        var hasBrowser = StandardWebViewCurrent is not null;
        packageSmoke?.Record("address_enter",
            packageSmoke.Matches(result.Url) ? (!hasBrowser ? "no_browser" : "fixture") : "other");
        if (result.Kind == AddressInputKind.Empty) return false;
        if (result.Kind == AddressInputKind.Rejected)
        {
            status.Text = "Address rejected. Use HTTP(S), aegis:diagnostics or about:blank; credentials and other schemes are not supported.";
            return false;
        }
        StandardWebViewCurrent?.Navigate(result.Url!);
        StandardWebViewCurrent?.FocusView();
        return true;
    }

    private static Button MakeButton(string text, string accessibleName, Action action)
    {
        var button = new Button { Text = text, Dock = DockStyle.Fill, AccessibleName = accessibleName, AutoSize = true };
        DesktopStyle.Button(button);
        button.Padding = new Padding(4, 0, 4, 0);
        button.Click += (_, _) => action();
        return button;
    }

    private void Post(Action action)
    {
        if (closing || IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke((Action)(() => { if (!closing && !IsDisposed) action(); })); }
        catch (InvalidOperationException) { }
    }

    private void NewTab(string url, bool focusAddressBar = false) => NewStandardWebView2Tab(url, focusAddressBar);

    private void UpdateNavigation()
    {
        var webViewTab = StandardWebViewCurrent;
        if (!address.Focused)
        {
            if (packageSmoke?.Matches(address.Text) == true && !packageSmoke.Matches(webViewTab?.Address))
                packageSmoke.Record("address_replaced");
            address.Text = webViewTab?.Address ?? "";
        }
        var currentProxy = Volatile.Read(ref standardProxyStatus);
        status.Text = currentProxy.IsFailClosed && currentProxy.ErrorMessage is { } proxyError
            ? "Proxy error (fail-closed — traffic blocked): " + proxyError
            : (tabs.SelectedTab?.Tag as string ?? "Ready");
        back.Enabled = webViewTab?.CanGoBack == true;
        forward.Enabled = webViewTab?.CanGoForward == true;
        reload.Text = webViewTab?.IsLoading == true ? "Stop" : "Reload";
        reload.AccessibleName = webViewTab?.IsLoading == true ? "Stop loading (Esc)" : "Reload (F5)";
        reload.Enabled = webViewTab is not null;
    }

    private void CloseTab() => CloseStandardWebView2Tab();

    private string? CurrentBookmarkUrl()
    {
        if (bookmarks is null || tabs.SelectedTab is not { } page || !committedUrls.TryGetValue(page, out var url)) return null;
        try { return BookmarkStore.NormalizeUrl(url); }
        catch (ArgumentException) { return null; }
    }

    private void UpdateBookmarkStar()
    {
        var url = CurrentBookmarkUrl();
        var saved = url is not null && bookmarks!.Snapshot().Items.Any(item => item.Url == url);
        bookmarkStar.Enabled = url is not null;
        bookmarkStar.Text = saved ? "\u2605" : "\u2606";
        bookmarkStar.AccessibleName = saved ? "Edit bookmark, bookmarked" : "Bookmark this page, not bookmarked";
    }

    private void EditCurrentBookmark()
    {
        var url = CurrentBookmarkUrl();
        if (url is null || bookmarks is null) return;
        var existing = bookmarks.Snapshot().Items.FirstOrDefault(item => item.Url == url);
        var title = tabs.SelectedTab is { } page && pageTitles.TryGetValue(page, out var value) ? value : new Uri(url).Host;
        using var editor = new BookmarkEditorForm(bookmarks, existing, url, title);
        editor.ShowDialog(this);
        UpdateBookmarkStar();
    }

    private void OpenBookmarks()
    {
        if (bookmarks is null) return;
        if (bookmarksWindow is null || bookmarksWindow.IsDisposed)
            bookmarksWindow = new BookmarksManagerForm(bookmarks, url => SubmitAddress(url), url =>
            {
                var resolved = AddressInputResolver.Resolve(url, searchSettings.EngineId);
                if (resolved.Kind != AddressInputKind.Rejected && resolved.Url is not null) NewTab(resolved.Url);
            });
        bookmarksWindow.Show(this);
        bookmarksWindow.BringToFront();
    }

    private void OpenHistory()
    {
        if (closing || IsDisposed) return;
        if (historyWindow is null || historyWindow.IsDisposed)
            historyWindow = new HistoryForm(sessionHistory, url => SubmitAddress(url), url =>
            {
                var resolved = AddressInputResolver.Resolve(url, searchSettings.EngineId);
                if (resolved.Kind != AddressInputKind.Rejected && resolved.Url is not null) NewTab(resolved.Url);
            });
        if (!historyWindow.Visible) historyWindow.Show(this);
        if (historyWindow.WindowState == FormWindowState.Minimized) historyWindow.WindowState = FormWindowState.Normal;
        historyWindow.BringToFront();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) =>
        (experimentalWebView ? HandleExperimentalShortcut(keyData) : HandleShortcut(keyData)) || base.ProcessCmdKey(ref msg, keyData);

    private bool HandleShortcut(Keys keys)
    {
        switch (keys)
        {
            case Keys.Control | Keys.D when bookmarks is not null: EditCurrentBookmark(); break;
            case Keys.Control | Keys.Shift | Keys.O when bookmarks is not null: OpenBookmarks(); break;
            case Keys.Control | Keys.H: OpenHistory(); break;
            case Keys.Control | Keys.L:
                address.Select(); address.SelectAll();
                ControlLHandledForTests?.Invoke(address.Focused);
                break;
            case Keys.Control | Keys.T: NewTab(BrowserPolicy.DiagnosticsUrl, focusAddressBar: true); break;
            case Keys.Control | Keys.W: CloseTab(); break;
            case Keys.F12: StandardWebViewCurrent?.ShowDevTools(); break;
            case Keys.F5: StandardWebViewCurrent?.Reload(); break;
            case Keys.Escape: StandardWebViewCurrent?.Stop(); break;
            case Keys.Alt | Keys.Left: StandardWebViewCurrent?.Back(); break;
            case Keys.Alt | Keys.Right: StandardWebViewCurrent?.Forward(); break;
            case Keys.Control | Keys.Tab:
                if (tabs.TabCount > 0) tabs.SelectedIndex = (tabs.SelectedIndex + 1) % tabs.TabCount;
                break;
            case Keys.Control | Keys.Shift | Keys.Tab:
                if (tabs.TabCount > 0) tabs.SelectedIndex = (tabs.SelectedIndex - 1 + tabs.TabCount) % tabs.TabCount;
                break;
            default: return false;
        }
        return true;
    }

    internal string AddressBarTextForTests => address.Text;
    internal bool IsAddressBarFocusedForTests => address.Focused || ActiveControl == address;
    internal bool TriggerShortcutForTests(Keys keys) => HandleShortcut(keys);
}
