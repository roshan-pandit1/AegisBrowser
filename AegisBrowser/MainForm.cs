using AegisBrowser.Core;

namespace AegisBrowser;

public sealed partial class MainForm : Form
{
    private readonly ChromeTabStripControl chromeTabs = new() { Dock = DockStyle.Fill, ShowToolTips = false, AccessibleName = "Browser tabs" };
    private TabControl tabs => chromeTabs;
    private readonly TextBox address = new() { Dock = DockStyle.Fill, AccessibleName = "Address" };
    private readonly Button zoomBadge = new()
    {
        Name = "ZoomBadge",
        AccessibleName = "Reset zoom to 100%",
        AutoSize = true,
        Visible = false,
        FlatStyle = FlatStyle.Flat,
        TabStop = false,
        Margin = new Padding(2, 0, 2, 0),
        Padding = new Padding(4, 0, 4, 0)
    };
    private readonly FlowLayoutPanel bookmarksBar = new()
    {
        Name = "BookmarksBar",
        AccessibleName = "Bookmarks bar",
        Dock = DockStyle.Fill,
        AutoSize = true,
        WrapContents = true,
        Visible = false,
        Margin = Padding.Empty,
        Padding = new Padding(8, 2, 8, 3)
    };
    private readonly ToolStripStatusLabel proxyStatusLabel = new() { Name = "StandardProxyStatus", AccessibleName = "Proxy mode status" };
    private readonly ToolStripStatusLabel preflightStatusBadge = new()
    {
        Name = "PreflightLeakStatusBadge",
        AccessibleName = "Pre-flight leak check status",
        Visible = false
    };
    private readonly ToolStripStatusLabel status = new() { Text = "Ready", Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button back = null!;
    private readonly Button forward = null!;
    private readonly Button reload = null!;
    private readonly Button bookmarkStar;
    private readonly BookmarkStore? bookmarks;
    private BookmarksManagerForm? bookmarksWindow;
    private readonly DownloadHistoryStore? downloadHistory;
    private DownloadsForm? downloadsWindow;
    private readonly ProfileSessionTabStore? sessionTabStore;
    private BrowserUiSessionState uiSessionState = new();
    private readonly string? standardProfileDirectory;
    private readonly ProfileDiagnosticsLogger diagnosticsLogger = new(null);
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
    private readonly ContextMenuStrip tabContextMenu = new() { Name = "TabHeaderContextMenu" };
    private TabPage? contextTargetPage;
    internal string SearchEngineId => searchSettings.EngineId;

    public MainForm(string profile, string profilePath, string webView2UserDataFolder, ProfileLease lease, string webView2RuntimeVersion,
        bool compatibilityPreset = false, LoopbackProxyGateway? developerGateway = null, QaRegionalSettings? qaSettings = null,
        string? profilesRoot = null, bool developerCliOverride = false, ProfileProxyStatus? initialProxyStatus = null,
        DeviceFingerprintProfile? deviceFingerprint = null, IProxyGeoResolver? startupGeoResolver = null, string? startupGeoEndpoint = null)
        : this(profile, profilePath, privacyLoadWarning: null, bookmarkLease: lease,
               webView2UserDataFolder: webView2UserDataFolder, webView2RuntimeVersion: webView2RuntimeVersion,
               compatibilityPreset: compatibilityPreset, developerGateway: developerGateway, qaSettings: qaSettings,
               profilesRoot: profilesRoot, developerCliOverride: developerCliOverride, initialProxyStatus: initialProxyStatus,
               deviceFingerprint: deviceFingerprint, startupGeoResolver: startupGeoResolver, startupGeoEndpoint: startupGeoEndpoint)
    {
    }

    internal MainForm(string profile, string? profilePath, Action<string>? privacyLoadWarning = null,
        ProfileLease? bookmarkLease = null, string? webView2UserDataFolder = null, string? webView2RuntimeVersion = null,
        bool compatibilityPreset = false, LoopbackProxyGateway? developerGateway = null, QaRegionalSettings? qaSettings = null,
        string? profilesRoot = null, bool developerCliOverride = false, ProfileProxyStatus? initialProxyStatus = null,
        DeviceFingerprintProfile? deviceFingerprint = null, IProxyGeoResolver? startupGeoResolver = null, string? startupGeoEndpoint = null)
    {
        standardProfileDirectory = profilePath;
        diagnosticsLogger = new ProfileDiagnosticsLogger(profilePath);
        if (profilePath is not null && bookmarkLease is not null)
        {
            try { bookmarks = new BookmarkStore(profilePath, bookmarkLease); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Shown += (_, _) => MessageBox.Show(this, ex.Message, "Bookmarks unavailable"); }

            try { downloadHistory = new DownloadHistoryStore(profilePath, bookmarkLease); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Shown += (_, _) => status.Text = ex.Message; }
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
            sessionTabStore = new ProfileSessionTabStore(profilePath);
            uiSessionState = sessionTabStore.Load();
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
        standardStartupGeoResolver = startupGeoResolver;
        standardStartupGeoEndpoint = startupGeoEndpoint;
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

        ConfigureTabStripAndContextMenu();

        var shell = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, RowCount = 3, Margin = Padding.Empty
        };
        shell.RowStyles.Add(new(SizeType.AutoSize));
        shell.RowStyles.Add(new(SizeType.AutoSize));
        shell.RowStyles.Add(new(SizeType.AutoSize));

        var tabActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new(8, 2, 8, 2),
            WrapContents = false, AutoSize = true, BackColor = DesktopStyle.Header
        };
        var newTab = MakeButton("New tab", "New tab (Ctrl+T)", () => NewTab(BrowserPolicy.DiagnosticsUrl, focusAddressBar: true));
        var closeTab = MakeButton("Close tab", "Close current tab (Ctrl+W)", CloseTab);
        DesktopStyle.Button(newTab, primary: true);
        newTab.MinimumSize = new Size(0, 28);
        closeTab.MinimumSize = new Size(0, 28);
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
        reload = MakeButton("Reload", "Reload (Ctrl+R / F5)", () =>
        {
            if (StandardWebViewCurrent?.IsLoading == true) StandardWebViewCurrent.Stop();
            else StandardWebViewCurrent?.Reload();
        });
        bar.Controls.Add(back, 0, 0);
        bar.Controls.Add(forward, 1, 0);
        bar.Controls.Add(reload, 2, 0);

        // Chrome-style unified Omnibox container: [Address TextBox | Zoom % Badge | Bookmark Star]
        var omniboxBox = new TableLayoutPanel
        {
            Name = "OmniboxContainer",
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            AutoSize = true,
            Margin = new Padding(8, 2, 8, 2),
            Padding = new Padding(8, 3, 4, 3),
            BackColor = SystemColors.Window,
            BorderStyle = BorderStyle.FixedSingle
        };
        omniboxBox.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        omniboxBox.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        omniboxBox.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        address.BorderStyle = BorderStyle.None;
        address.BackColor = SystemColors.Window;
        address.ForeColor = SystemColors.WindowText;
        address.Dock = DockStyle.Fill;
        address.Margin = new Padding(0, 3, 4, 2);

        zoomBadge.FlatAppearance.BorderSize = 1;
        zoomBadge.FlatAppearance.BorderColor = Color.FromArgb(190, 202, 218);
        zoomBadge.BackColor = Color.FromArgb(235, 241, 250);
        zoomBadge.ForeColor = Color.FromArgb(25, 85, 178);
        zoomBadge.MinimumSize = new Size(0, 24);
        zoomBadge.Click += (_, _) => ResetStandardZoom();

        bookmarkStar = new Button
        {
            Name = "BookmarkStar",
            Text = "\u2606",
            AccessibleName = "Bookmark this page",
            AccessibleDescription = "Toggle bookmark for the current page (Ctrl+D).",
            AutoSize = true,
            Visible = bookmarks is not null,
            FlatStyle = FlatStyle.Flat,
            TabStop = false,
            MinimumSize = new Size(28, 24),
            Margin = new Padding(2, 0, 0, 0),
            Padding = new Padding(2, 0, 2, 0),
            BackColor = SystemColors.Window
        };
        bookmarkStar.FlatAppearance.BorderSize = 0;
        bookmarkStar.FlatAppearance.MouseOverBackColor = Color.FromArgb(236, 242, 250);
        bookmarkStar.Click += (_, _) => ToggleCurrentBookmark();

        var barTips = new ToolTip();
        barTips.SetToolTip(bookmarkStar, "Bookmark this tab (Ctrl+D)");
        barTips.SetToolTip(zoomBadge, "Current zoom — click to reset to 100% (Ctrl+0)");
        Disposed += (_, _) => barTips.Dispose();

        omniboxBox.Controls.Add(address, 0, 0);
        omniboxBox.Controls.Add(zoomBadge, 1, 0);
        omniboxBox.Controls.Add(bookmarkStar, 2, 0);
        bar.Controls.Add(omniboxBox, 3, 0);

        var downloadsBtn = MakeButton("Downloads", "Downloads (Ctrl+J)", OpenDownloads);
        downloadsBtn.Name = "DownloadsButton";
        bar.Controls.Add(downloadsBtn, 4, 0);

        bar.Controls.Add(MakeButton("Privacy", "Privacy settings", () =>
        {
            var activeAddress = StandardWebViewCurrent?.Address;
            if (privacyWindow is null || privacyWindow.IsDisposed)
                privacyWindow = new PrivacyForm(privacy, activeAddress, config =>
                {
                    privacy.Apply(config, privacyStore is null ? null : privacyStore.Save);
                    RefreshStandardWebView2Privacy();
                    SaveUiSessionState();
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
        var verifyProxyMenu = new ToolStripMenuItem("Verify Proxy / IP", null, async (_, _) => await VerifyActiveProxyAndDetectDriftAsync(isUserInitiated: true))
        {
            Name = "VerifyProxyIp",
            AccessibleName = "Verify Proxy / IP"
        };
        menu.Items.Add(verifyProxyMenu);
        var leakCheckMenu = new ToolStripMenuItem("Run Leak & Latency Check", null, async (_, _) => await RunPreflightLeakAndLatencyCheckAsync(showDialog: true))
        {
            Name = "RunLeakLatencyCheck",
            AccessibleName = "Run Leak & Latency Check"
        };
        menu.Items.Add(leakCheckMenu);
        var clearSessionMenu = new ToolStripMenuItem("Clear session data (Ctrl+Shift+Delete)", null, async (_, _) => await ClearStandardSessionDataAsync())
        {
            Name = "ClearSessionData",
            AccessibleName = "Clear session data"
        };
        menu.Items.Add(clearSessionMenu);
        var bookmarkMenu = menu.Items.Add("Bookmarks (Ctrl+Shift+O)", null, (_, _) => OpenBookmarks());
        bookmarkMenu.Name = "OpenBookmarks";
        bookmarkMenu.Visible = bookmarks is not null;
        var showBookmarksBarMenu = new ToolStripMenuItem("Show bookmarks bar (Ctrl+Shift+B)", null, (_, _) => ToggleBookmarksBar())
        {
            Name = "ToggleBookmarksBarMenu",
            Visible = bookmarks is not null
        };
        menu.Items.Add(showBookmarksBarMenu);
        menu.Items.Add("Downloads (Ctrl+J)", null, (_, _) => OpenDownloads()).Name = "OpenDownloads";
        menu.Items.Add("History (Ctrl+H)", null, (_, _) => OpenHistory()).Name = "OpenHistory";
        var pauseHistory = menu.Items.Add("Pause history recording", null, (_, _) =>
        {
            sessionHistory.SetPaused(!sessionHistory.IsPaused);
            SaveUiSessionState();
        });
        pauseHistory.Name = "PauseHistory";
        var restoreTabsMenu = new ToolStripMenuItem("Restore previous tabs on startup", null, (_, _) => ToggleRestorePreviousTabs())
        {
            Name = "ToggleRestoreTabsMenu",
            Visible = sessionTabStore is not null
        };
        menu.Items.Add(restoreTabsMenu);
        menu.Opening += (_, _) =>
        {
            pauseHistory.Text = sessionHistory.IsPaused ? "Resume history recording (paused)" : "Pause history recording (active)";
            showBookmarksBarMenu.Checked = bookmarksBar.Visible;
            restoreTabsMenu.Checked = uiSessionState.RestorePreviousTabs;
            verifyProxyMenu.Enabled = !experimentalWebView;
            leakCheckMenu.Enabled = !experimentalWebView;
            clearSessionMenu.Enabled = !experimentalWebView;
        };
        more.Name = "BrowserMore";
        more.ContextMenuStrip = menu;
        bar.Controls.Add(more, 7, 0);
        Disposed += (_, _) =>
        {
            menu.Dispose();
            tabContextMenu.Dispose();
        };
        shell.Controls.Add(bar, 0, 1);

        bookmarksBar.BackColor = DesktopStyle.Surface;
        bookmarksBar.Visible = bookmarks is not null && uiSessionState.ShowBookmarksBar;
        shell.Controls.Add(bookmarksBar, 0, 2);

        tabs.Margin = Padding.Empty;
        address.Name = "BrowserAddress";
        address.AccessibleName = "Search or enter address";
        address.PlaceholderText = "Search " + SearchEngines.Get(searchSettings.EngineId).Name + " or enter address";
        var selectAllOnFirstMouseUp = false;
        address.Enter += (_, _) =>
        {
            address.SelectAll();
            selectAllOnFirstMouseUp = MouseButtons == MouseButtons.Left;
        };
        address.MouseUp += (_, _) =>
        {
            if (!selectAllOnFirstMouseUp) return;
            selectAllOnFirstMouseUp = false;
            if (address.SelectionLength == 0)
                address.SelectAll();
        };
        address.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                address.Text = StandardWebViewCurrent?.Address ?? "";
                StandardWebViewCurrent?.FocusView();
                return;
            }
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            SubmitAddress(address.Text);
        };
        address.Leave += (_, _) =>
        {
            selectAllOnFirstMouseUp = false;
            UpdateNavigation();
        };

        var bottom = new StatusStrip();
        bottom.Items.Add(new ToolStripStatusLabel(PreviewStatus.Label)
        {
            Name = "DevelopmentPreviewStatus", AccessibleName = "Release status",
            ToolTipText = PreviewStatus.Details
        });
        bottom.Items.Add(new ToolStripStatusLabel($"Profile: {profile} | WebView2 ({standardWebViewVersion}) · Sandboxed | Permissions: ask by origin |"));
        bottom.Items.Add(proxyStatusLabel);
        bottom.Items.Add(preflightStatusBadge);
        bottom.Items.Add(status);
        UpdateStandardProxyStatusBar();
        if (standardDeveloperGateway is not null)
        {
            void OnGatewayUpstreamErrorChanged() => Post(HandleGatewayUpstreamErrorTransition);
            standardDeveloperGateway.UpstreamErrorStateChanged += OnGatewayUpstreamErrorChanged;
            Disposed += (_, _) => standardDeveloperGateway.UpstreamErrorStateChanged -= OnGatewayUpstreamErrorChanged;
        }
        Controls.Add(tabs);
        Controls.Add(shell);
        Controls.Add(bottom);
        WebView2WindowGeometry.ApplyScreenClamping(this, standardDeviceFingerprint);

        UpdateNavigation();
        UpdateBookmarkStar();
        RefreshBookmarksBar();
        if (bookmarks is not null) bookmarks.Changed += (_, _) =>
        {
            if (IsDisposed || closing || !IsHandleCreated) return;
            void RefreshAllBookmarksUi()
            {
                UpdateBookmarkStar();
                RefreshBookmarksBar();
            }
            if (InvokeRequired) Post(RefreshAllBookmarksUi); else RefreshAllBookmarksUi();
        };
        sessionHistory.Changed += (_, _) =>
        {
            if (IsDisposed || closing) return;
            if (!sessionHistory.IsPaused && sessionHistory.Snapshot().Count == 0)
                ClearSavedAndClosedTabHistory();
        };
        tabs.SelectedIndexChanged += (_, _) =>
        {
            StandardWebViewCurrent?.EnsureViewBoundsAndVisibility();
            address.Text = StandardWebViewCurrent?.Address ?? "";
            UpdateNavigation();
            UpdateBookmarkStar();
            SaveUiSessionState();
        };
        Shown += (_, _) =>
        {
            WebView2WindowGeometry.ApplyScreenClamping(this, standardDeviceFingerprint);
            StartStartupProxyPreflightIfNeeded();
            OpenInitialStandardTabsOnStartup();
        };
        FormClosing += (_, e) => OnStandardWebView2Closing(e);
    }

    private void ConfigureTabStripAndContextMenu()
    {
        chromeTabs.NewTabRequested += () => NewTab(BrowserPolicy.DiagnosticsUrl, focusAddressBar: true);
        chromeTabs.CloseTabRequested += page => CloseStandardWebView2Tab(page);
        chromeTabs.ResolveTabTooltip = page =>
        {
            var title = pageTitles.TryGetValue(page, out var t) && !string.IsNullOrWhiteSpace(t) ? t : page.Text;
            var url = committedUrls.TryGetValue(page, out var u) && !string.IsNullOrWhiteSpace(u)
                ? u
                : (standardWebViewTabs.TryGetValue(page, out var tab) ? tab.Address : "");
            return (title, url);
        };

        var newItem = new ToolStripMenuItem("New tab (Ctrl+T)", null, (_, _) => NewTab(BrowserPolicy.DiagnosticsUrl, focusAddressBar: true))
        {
            Name = "TabMenuNewTab"
        };
        var reloadItem = new ToolStripMenuItem("Reload (Ctrl+R)", null, (_, _) =>
        {
            if (contextTargetPage is { IsDisposed: false } p && standardWebViewTabs.TryGetValue(p, out var tab))
                tab.Reload();
        })
        {
            Name = "TabMenuReload"
        };
        var duplicateItem = new ToolStripMenuItem("Duplicate tab", null, (_, _) =>
        {
            if (contextTargetPage is { IsDisposed: false } p)
                DuplicateStandardTab(p);
        })
        {
            Name = "TabMenuDuplicate"
        };
        var closeItem = new ToolStripMenuItem("Close tab (Ctrl+W)", null, (_, _) =>
        {
            if (contextTargetPage is { IsDisposed: false } p)
                CloseStandardWebView2Tab(p);
        })
        {
            Name = "TabMenuClose"
        };
        var closeOthersItem = new ToolStripMenuItem("Close other tabs", null, (_, _) =>
        {
            if (contextTargetPage is { IsDisposed: false } p)
                CloseOtherStandardTabs(p);
        })
        {
            Name = "TabMenuCloseOthers"
        };
        var reopenItem = new ToolStripMenuItem("Reopen closed tab (Ctrl+Shift+T)", null, (_, _) => ReopenClosedStandardTab())
        {
            Name = "TabMenuReopenClosed"
        };

        tabContextMenu.Items.AddRange([
            newItem,
            reloadItem,
            duplicateItem,
            new ToolStripSeparator(),
            closeItem,
            closeOthersItem,
            reopenItem
        ]);
        tabContextMenu.Opening += (_, _) =>
        {
            closeOthersItem.Enabled = tabs.TabCount > 1;
            reopenItem.Enabled = CanReopenClosedStandardTab;
        };

        chromeTabs.TabContextMenuRequested += (page, location) =>
        {
            contextTargetPage = page;
            tabContextMenu.Show(chromeTabs, location);
        };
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

    private void FocusAndSelectAddressBar()
    {
        address.Select();
        address.SelectAll();
        ControlLHandledForTests?.Invoke(address.Focused || ActiveControl == address);
    }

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
        var rawTag = tabs.SelectedTab?.Tag as string ?? "Ready";
        var syncedSummary = Volatile.Read(ref lastSyncedRegionStatusNote);
        if (currentProxy.IsFailClosed && currentProxy.ErrorMessage is { } proxyError)
        {
            status.Text = "Proxy error (fail-closed — traffic blocked): " + proxyError;
        }
        else if (!string.IsNullOrWhiteSpace(syncedSummary) && (rawTag == "Ready" || rawTag == "Loading…"))
        {
            status.Text = $"{rawTag} — {syncedSummary}";
        }
        else
        {
            status.Text = rawTag;
        }
        back.Enabled = webViewTab?.CanGoBack == true;
        forward.Enabled = webViewTab?.CanGoForward == true;
        reload.Text = webViewTab?.IsLoading == true ? "Stop" : "Reload";
        reload.AccessibleName = webViewTab?.IsLoading == true ? "Stop loading (Esc)" : "Reload (Ctrl+R / F5)";
        reload.Enabled = webViewTab is not null;
        UpdateZoomBadge(webViewTab);
    }

    private void UpdateZoomBadge(WebView2StandardTab? webViewTab)
    {
        var zoom = webViewTab?.ZoomFactor ?? 1.0;
        var pct = (int)Math.Round(zoom * 100.0);
        if (pct == 100 || webViewTab is null)
        {
            zoomBadge.Visible = false;
            zoomBadge.Text = "100%";
        }
        else
        {
            zoomBadge.Text = $"{pct}%";
            zoomBadge.Visible = true;
        }
    }

    private void CloseTab() => CloseStandardWebView2Tab();

    private string? CurrentBookmarkUrl()
    {
        if (bookmarks is null || tabs.SelectedTab is not { } page) return null;
        var rawUrl = committedUrls.TryGetValue(page, out var committed) && !string.IsNullOrWhiteSpace(committed)
            ? committed
            : (standardWebViewTabs.TryGetValue(page, out var tab) ? tab.Address : null);
        if (string.IsNullOrWhiteSpace(rawUrl)) return null;
        try { return BookmarkStore.NormalizeUrl(rawUrl); }
        catch (ArgumentException) { return null; }
    }

    private void UpdateBookmarkStar()
    {
        var url = CurrentBookmarkUrl();
        var saved = url is not null && bookmarks!.Snapshot().Items.Any(item => item.Url == url);
        bookmarkStar.Enabled = url is not null;
        bookmarkStar.Text = saved ? "\u2605" : "\u2606";
        bookmarkStar.ForeColor = saved && !SystemInformation.HighContrast
            ? Color.FromArgb(25, 85, 178)
            : SystemColors.WindowText;
        bookmarkStar.AccessibleName = saved ? "Remove bookmark, bookmarked" : "Bookmark this page, not bookmarked";
    }

    internal bool ToggleCurrentBookmark()
    {
        var url = CurrentBookmarkUrl();
        if (url is null || bookmarks is null) return false;
        try
        {
            var doc = bookmarks.Snapshot();
            var existing = doc.Items.Where(item => item.Url == url).ToList();
            if (existing.Count > 0)
            {
                doc.Items.RemoveAll(item => item.Url == url);
                bookmarks.Save(doc);
                status.Text = "Bookmark removed.";
            }
            else
            {
                var rawTitle = tabs.SelectedTab is { } page &&
                               pageTitles.TryGetValue(page, out var t) &&
                               !string.IsNullOrWhiteSpace(t) &&
                               !string.Equals(t, "New tab", StringComparison.OrdinalIgnoreCase)
                    ? t
                    : new Uri(url).Host;
                var cleanTitle = BookmarkStore.CleanText(rawTitle);
                if (cleanTitle.Length == 0)
                    cleanTitle = new Uri(url).Host;
                var now = DateTimeOffset.UtcNow;
                doc.Items.Add(new BookmarkEntry(Guid.NewGuid(), cleanTitle, url, FolderId: null, now, now, doc.Items.Count));
                bookmarks.Save(doc);
                status.Text = $"Bookmarked: {cleanTitle}";
            }
            UpdateBookmarkStar();
            RefreshBookmarksBar();
            return true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            status.Text = "Bookmark could not be updated: " + ex.Message;
            return false;
        }
    }

    private void EditBookmarkEntry(BookmarkEntry entry)
    {
        if (bookmarks is null) return;
        using var editor = new BookmarkEditorForm(bookmarks, entry, entry.Url, entry.Title);
        editor.ShowDialog(this);
        UpdateBookmarkStar();
        RefreshBookmarksBar();
    }

    internal void ToggleBookmarksBar()
    {
        if (bookmarks is null) return;
        bookmarksBar.Visible = !bookmarksBar.Visible;
        uiSessionState = uiSessionState with { ShowBookmarksBar = bookmarksBar.Visible };
        if (bookmarksBar.Visible)
            RefreshBookmarksBar();
        SaveUiSessionState();
    }

    private void RefreshBookmarksBar()
    {
        if (bookmarks is null || bookmarksBar.IsDisposed) return;
        bookmarksBar.SuspendLayout();
        try
        {
            foreach (Control old in bookmarksBar.Controls.Cast<Control>().ToArray())
            {
                bookmarksBar.Controls.Remove(old);
                old.Dispose();
            }

            var snapshot = bookmarks.Snapshot();
            if (snapshot.Items.Count == 0 && snapshot.Folders.Count == 0)
            {
                bookmarksBar.Controls.Add(new Label
                {
                    Name = "BookmarksBarEmptyHint",
                    Text = "Bookmarks you save (Ctrl+D) appear here",
                    AutoSize = true,
                    ForeColor = SystemColors.ControlDarkDark,
                    Margin = new Padding(2, 4, 4, 4)
                });
                return;
            }

            foreach (var folder in snapshot.Folders.OrderBy(f => f.Order))
            {
                var folderItems = snapshot.Items.Where(i => i.FolderId == folder.Id).OrderBy(i => i.Order).ToArray();
                var folderBtn = new Button
                {
                    Text = "\ud83d\udcc1 " + (folder.Name.Length > 20 ? folder.Name[..20] + "…" : folder.Name) + " \u25be",
                    AccessibleName = "Bookmark folder " + folder.Name,
                    AutoSize = true,
                    FlatStyle = FlatStyle.Flat,
                    MinimumSize = new Size(0, 24),
                    Margin = new Padding(0, 1, 4, 1),
                    Padding = new Padding(4, 0, 4, 0),
                    BackColor = DesktopStyle.Surface
                };
                folderBtn.FlatAppearance.BorderSize = 1;
                folderBtn.FlatAppearance.BorderColor = Color.FromArgb(204, 214, 228);
                var drop = new ContextMenuStrip();
                if (folderItems.Length == 0)
                {
                    drop.Items.Add("(Empty)").Enabled = false;
                }
                else
                {
                    foreach (var entry in folderItems)
                    {
                        var captured = entry;
                        drop.Items.Add(captured.Title, null, (_, _) => SubmitAddress(captured.Url));
                    }
                }
                folderBtn.Click += (_, _) => drop.Show(folderBtn, new Point(0, folderBtn.Height));
                folderBtn.Disposed += (_, _) => drop.Dispose();
                bookmarksBar.Controls.Add(folderBtn);
            }

            foreach (var entry in snapshot.Items.Where(i => i.FolderId is null).OrderBy(i => i.Order))
            {
                var captured = entry;
                var label = captured.Title.Length > 24 ? captured.Title[..24] + "…" : captured.Title;
                var btn = new Button
                {
                    Text = label,
                    Tag = captured.Url,
                    AccessibleName = "Bookmark " + captured.Title,
                    AutoSize = true,
                    FlatStyle = FlatStyle.Flat,
                    MinimumSize = new Size(0, 24),
                    Margin = new Padding(0, 1, 4, 1),
                    Padding = new Padding(6, 0, 6, 0),
                    BackColor = Color.White
                };
                btn.FlatAppearance.BorderSize = 1;
                btn.FlatAppearance.BorderColor = Color.FromArgb(204, 214, 228);
                btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(232, 240, 252);
                btn.Click += (_, _) => SubmitAddress(captured.Url);
                btn.MouseUp += (_, me) =>
                {
                    if (me.Button == MouseButtons.Middle)
                        NewTab(captured.Url);
                };

                var itemMenu = new ContextMenuStrip();
                itemMenu.Items.Add("Open", null, (_, _) => SubmitAddress(captured.Url));
                itemMenu.Items.Add("Open in new tab", null, (_, _) => NewTab(captured.Url));
                itemMenu.Items.Add("Edit…", null, (_, _) => EditBookmarkEntry(captured));
                itemMenu.Items.Add("Remove", null, (_, _) =>
                {
                    try
                    {
                        var doc = bookmarks.Snapshot();
                        doc.Items.RemoveAll(x => x.Id == captured.Id);
                        bookmarks.Save(doc);
                    }
                    catch (IOException ex)
                    {
                        status.Text = ex.Message;
                    }
                });
                btn.ContextMenuStrip = itemMenu;
                var tip = new ToolTip();
                tip.SetToolTip(btn, $"{captured.Title}\n{captured.Url}");
                btn.Disposed += (_, _) =>
                {
                    itemMenu.Dispose();
                    tip.Dispose();
                };
                bookmarksBar.Controls.Add(btn);
            }
        }
        finally
        {
            bookmarksBar.ResumeLayout(true);
        }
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

    internal void OpenDownloads()
    {
        if (closing || IsDisposed) return;
        if (downloadsWindow is null || downloadsWindow.IsDisposed)
            downloadsWindow = new DownloadsForm(downloadHistory, standardProfileDirectory, standardProfileName ?? "default");
        else
            downloadsWindow.RefreshEntries();

        if (!downloadsWindow.Visible) downloadsWindow.Show(this);
        if (downloadsWindow.WindowState == FormWindowState.Minimized) downloadsWindow.WindowState = FormWindowState.Normal;
        downloadsWindow.BringToFront();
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
            case Keys.Control | Keys.D when bookmarks is not null:
                ToggleCurrentBookmark();
                break;
            case Keys.Control | Keys.Shift | Keys.B when bookmarks is not null:
                ToggleBookmarksBar();
                break;
            case Keys.Control | Keys.Shift | Keys.O when bookmarks is not null:
                OpenBookmarks();
                break;
            case Keys.Control | Keys.H:
                OpenHistory();
                break;
            case Keys.Control | Keys.J:
                OpenDownloads();
                break;
            case Keys.Control | Keys.Shift | Keys.Delete:
                _ = ClearStandardSessionDataAsync();
                break;
            case Keys.Control | Keys.L:
            case Keys.Alt | Keys.D:
                FocusAndSelectAddressBar();
                break;
            case Keys.Control | Keys.T:
                NewTab(BrowserPolicy.DiagnosticsUrl, focusAddressBar: true);
                break;
            case Keys.Control | Keys.Shift | Keys.T:
                ReopenClosedStandardTab();
                break;
            case Keys.Control | Keys.W:
                CloseTab();
                break;
            case Keys.F12:
                StandardWebViewCurrent?.ShowDevTools();
                break;
            case Keys.F5:
            case Keys.Control | Keys.R:
                StandardWebViewCurrent?.Reload();
                break;
            case Keys.Control | Keys.Shift | Keys.R:
            case Keys.Control | Keys.F5:
                StandardWebViewCurrent?.HardReload();
                break;
            case Keys.Escape:
                StandardWebViewCurrent?.Stop();
                break;
            case Keys.Alt | Keys.Left:
                StandardWebViewCurrent?.Back();
                break;
            case Keys.Alt | Keys.Right:
                StandardWebViewCurrent?.Forward();
                break;
            case Keys.Control | Keys.Tab:
                if (tabs.TabCount > 0) tabs.SelectedIndex = (tabs.SelectedIndex + 1) % tabs.TabCount;
                break;
            case Keys.Control | Keys.Shift | Keys.Tab:
                if (tabs.TabCount > 0) tabs.SelectedIndex = (tabs.SelectedIndex - 1 + tabs.TabCount) % tabs.TabCount;
                break;
            case Keys.Control | Keys.D1:
            case Keys.Control | Keys.NumPad1:
                SelectStandardTabNumber(1);
                break;
            case Keys.Control | Keys.D2:
            case Keys.Control | Keys.NumPad2:
                SelectStandardTabNumber(2);
                break;
            case Keys.Control | Keys.D3:
            case Keys.Control | Keys.NumPad3:
                SelectStandardTabNumber(3);
                break;
            case Keys.Control | Keys.D4:
            case Keys.Control | Keys.NumPad4:
                SelectStandardTabNumber(4);
                break;
            case Keys.Control | Keys.D5:
            case Keys.Control | Keys.NumPad5:
                SelectStandardTabNumber(5);
                break;
            case Keys.Control | Keys.D6:
            case Keys.Control | Keys.NumPad6:
                SelectStandardTabNumber(6);
                break;
            case Keys.Control | Keys.D7:
            case Keys.Control | Keys.NumPad7:
                SelectStandardTabNumber(7);
                break;
            case Keys.Control | Keys.D8:
            case Keys.Control | Keys.NumPad8:
                SelectStandardTabNumber(8);
                break;
            case Keys.Control | Keys.D9:
            case Keys.Control | Keys.NumPad9:
                if (tabs.TabCount > 0) tabs.SelectedIndex = tabs.TabCount - 1;
                break;
            case Keys.Control | Keys.Oemplus:
            case Keys.Control | Keys.Shift | Keys.Oemplus:
            case Keys.Control | Keys.Add:
                StepStandardZoom(zoomIn: true);
                break;
            case Keys.Control | Keys.OemMinus:
            case Keys.Control | Keys.Shift | Keys.OemMinus:
            case Keys.Control | Keys.Subtract:
                StepStandardZoom(zoomIn: false);
                break;
            case Keys.Control | Keys.D0:
            case Keys.Control | Keys.NumPad0:
                ResetStandardZoom();
                break;
            default:
                return false;
        }
        return true;
    }

    private void SelectStandardTabNumber(int oneBasedNumber)
    {
        var idx = oneBasedNumber - 1;
        if (idx >= 0 && idx < tabs.TabCount)
            tabs.SelectedIndex = idx;
    }

    internal ChromeTabStripControl TabStripForTests => chromeTabs;
    internal ContextMenuStrip TabContextMenuForTests => tabContextMenu;
    internal ContextMenuStrip? MoreMenuForTests => Controls.Find("BrowserMore", true).OfType<Button>().FirstOrDefault()?.ContextMenuStrip;
    internal FlowLayoutPanel BookmarksBarForTests => bookmarksBar;
    internal Button ZoomBadgeForTests => zoomBadge;
    internal DownloadsForm? DownloadsWindowForTests => downloadsWindow is { IsDisposed: false } ? downloadsWindow : null;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool RestorePreviousTabsEnabledForTests
    {
        get => uiSessionState.RestorePreviousTabs;
        set
        {
            uiSessionState = uiSessionState with { RestorePreviousTabs = value };
            SaveUiSessionState();
        }
    }
    internal string AddressBarTextForTests => address.Text;
    internal int AddressBarSelectionLengthForTests => address.SelectionLength;
    internal bool IsAddressBarFocusedForTests => address.Focused || ActiveControl == address;
    internal bool TriggerShortcutForTests(Keys keys) => HandleShortcut(keys);
}
