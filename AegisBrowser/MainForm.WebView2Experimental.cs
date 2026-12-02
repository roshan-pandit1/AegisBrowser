using AegisBrowser.Core;
using System.Net;
using System.Globalization;

namespace AegisBrowser;

public sealed partial class MainForm
{
    // The experimental entry point owns only this isolated synthetic profile;
    // it never opens a normal profile or authorizes protected proxy browsing.
    private readonly bool experimentalWebView;
    private ProfileLease? experimentalLease;
    private WebView2ProfileReservation? experimentalReservation;
    private string? experimentalFolder;
    private SemaphoreSlim? experimentalCloseGate;
    private readonly WebView2Diagnostics experimentalJournal = new(1024);
    private long experimentalEmittedSequence;
    private bool experimentalCloseRequested;
    private readonly Dictionary<TabPage, WebView2QualificationHost> experimentalHosts = new();
    // Retain representatives for every control generation until the associated
    // browser-process exit has been observed. This does not prove quiescence.
    private readonly List<WebView2QualificationHost> experimentalLifetimeHosts = new();
    private const int MaxExperimentalLifetimeHosts = 256;
    private int experimentalHostId;
    private bool experimentalFullScreen;
    private FormWindowState experimentalPreviousWindowState;
    private FormBorderStyle experimentalPreviousBorderStyle;
    private Rectangle experimentalPreviousBounds;
    private ToolStripMenuItem? experimentalFullScreenItem;
    private ToolStripMenuItem? experimentalFindItem;
    private ToolStripMenuItem? experimentalZoomInItem;
    private ToolStripMenuItem? experimentalZoomOutItem;
    private ToolStripMenuItem? experimentalZoomResetItem;
    private TableLayoutPanel? experimentalFindBar;
    private TextBox? experimentalFindText;
    private IBrowserTab? experimentalFindOwner;
    private int? experimentalProxyUpstreamPort;
    private readonly int? experimentalInitialProxyPort;
    private readonly int? experimentalProxyDestinationPort;
    private readonly IPAddress experimentalProxyListenerAddress = IPAddress.Loopback;
    private readonly IPAddress experimentalProxyDestinationAddress = IPAddress.Loopback;
    private readonly int? experimentalAlternateProxyPort;
    private readonly Guid experimentalProfileId;
    private SyntheticProxySettings? experimentalProxySettings;
    private bool experimentalProxyRequired;
    private bool experimentalProxyManaged;
    private LoopbackProxyGateway? experimentalProxyGateway;
    private ExperimentalProxyHealthMonitor? experimentalHealthMonitor;
    private bool experimentalHealthBlocked;
    private string experimentalHealthStatus = "Not monitored";
    private ExperimentalProxyStateTracker? experimentalProxyState;
    private Guid experimentalProxyGeneration;
    private bool experimentalProxyTransition;
    private DevelopmentNetworkBoundary? experimentalNetworkBoundary;
    private Task? experimentalPendingBrowserExit;
    private WebView2QualificationHost[]? experimentalPendingExitHosts;

    internal MainForm(Guid syntheticProfile)
    {
        experimentalWebView = true;
        experimentalProfileId = syntheticProfile;
        experimentalNetworkBoundary = new DevelopmentNetworkBoundary(syntheticProfile);
        experimentalJournal = new WebView2Diagnostics(1024, syntheticProfile);
        // These fields belong to the existing CEF path. They are deliberately
        // not used to apply CEF's global privacy settings in this mode.
        privacy = new PrivacySession();
        historyTracker = new HistoryNavigationTracker(sessionHistory);
        bookmarkStar = new Button { Visible = false };
        Disposed += (_, _) => bookmarkStar.Dispose();
        cookiePolicy = default;
        webRtcPolicy = default;
        letterboxZoomQuery = _ => Task.FromException<double>(new NotSupportedException());
        experimentalCloseGate = new SemaphoreSlim(1, 1);
        var upstreamPortText = Environment.GetEnvironmentVariable("AEGIS_EXPERIMENTAL_PROXY_UPSTREAM_PORT");
        var destinationPortText = Environment.GetEnvironmentVariable("AEGIS_EXPERIMENTAL_PROXY_DESTINATION_PORT");
        experimentalProxyListenerAddress = ExperimentalProxyLoopbackOptions.Address(Environment.GetEnvironmentVariable("AEGIS_EXPERIMENTAL_PROXY_GATEWAY_IPV6"));
        experimentalProxyDestinationAddress = ExperimentalProxyLoopbackOptions.Address(Environment.GetEnvironmentVariable("AEGIS_EXPERIMENTAL_PROXY_DESTINATION_IPV6"));
        if (destinationPortText is not null)
        {
            if (!int.TryParse(destinationPortText, NumberStyles.None, CultureInfo.InvariantCulture, out var destinationPort) || destinationPort is < 1 or > 65535)
                throw new ArgumentException("The experimental destination port must be valid.");
            experimentalProxyDestinationPort = destinationPort;
        }
        experimentalProxyState = new ExperimentalProxyStateTracker(syntheticProfile);
        if (upstreamPortText is not null)
        {
            if (!int.TryParse(upstreamPortText, NumberStyles.None, CultureInfo.InvariantCulture, out var upstreamPort) || upstreamPort is < 1 or > 65535 ||
                experimentalProxyDestinationPort is not int destinationPort || upstreamPort == destinationPort)
                throw new ArgumentException("Both experimental loopback proxy fixture ports must be valid and distinct.");
            experimentalProxyUpstreamPort = upstreamPort;
            experimentalInitialProxyPort = upstreamPort;
            experimentalProxyRequired = true;
            var alternateText = Environment.GetEnvironmentVariable("AEGIS_EXPERIMENTAL_PROXY_ALTERNATE_UPSTREAM_PORT");
            if (alternateText is not null)
            {
                if (!int.TryParse(alternateText, NumberStyles.None, CultureInfo.InvariantCulture, out var alternate) || alternate is < 1 or > 65535 || alternate == destinationPort || alternate == upstreamPort)
                    throw new ArgumentException("The alternate experimental proxy port must be valid and distinct.");
                experimentalAlternateProxyPort = alternate;
            }
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var root = Path.Combine(local, "AegisBrowser-WebView2-Experimental");
        experimentalReservation = WebView2ProfileReservation.Acquire(root, syntheticProfile);
        experimentalFolder = experimentalReservation.Folder;
        experimentalLease = experimentalReservation.Lease;

        try
        {
            experimentalProxySettings = SyntheticProxySettings.Open(experimentalFolder, experimentalLease);
            if (experimentalProxySettings.Load()?.Settings.Protocol is { } savedProtocol && savedProtocol != ProxyProtocol.Direct)
            {
                if (experimentalProxyUpstreamPort is not null)
                    throw new InvalidOperationException("A saved synthetic proxy cannot be combined with legacy fixture upstream overrides.");
                experimentalProxyRequired = true;
            }
            Text = "Aegis Browser — Experimental WebView2 (synthetic pages only)";
            DesktopStyle.Apply(this);
            ClientSize = new(1150, 740);
            MinimumSize = new(570, 340);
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
                Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new(8, 4, 8, 4),
                WrapContents = false, AutoSize = true, BackColor = DesktopStyle.Header
            };
            var newTab = MakeButton("New tab", "New tab (Ctrl+T)", () => _ = NewExperimentalTabAsync());
            var closeTab = MakeButton("Close tab", "Close current tab (Ctrl+W)", () => _ = CloseExperimentalTabAsync());
            DesktopStyle.Button(newTab, primary: true);
            tabActions.Controls.AddRange([newTab, closeTab]);
            shell.Controls.Add(tabActions, 0, 0);

            var bar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 1, Margin = Padding.Empty,
                AutoSize = true, Padding = new(8, 4, 8, 4), BackColor = DesktopStyle.Surface
            };
            for (var i = 0; i < 4; i++) bar.ColumnStyles.Add(new(SizeType.AutoSize));
            bar.ColumnStyles.Add(new(SizeType.Percent, 100));
            bar.ColumnStyles.Add(new(SizeType.AutoSize));
            back = MakeButton("←", "Back (Alt+Left)", () => ExperimentalCurrent?.Back());
            forward = MakeButton("→", "Forward (Alt+Right)", () => ExperimentalCurrent?.Forward());
            reload = MakeButton("Reload", "Reload (F5)", () =>
            {
                var current = ExperimentalCurrent;
                if (current?.IsLoading == true) current.Stop(); else current?.Reload();
            });
            var home = MakeButton("Home", "Synthetic home page", () => NavigateExperimental(WebView2QualificationPolicy.First));
            bar.Controls.Add(back, 0, 0); bar.Controls.Add(forward, 1, 0);
            bar.Controls.Add(reload, 2, 0); bar.Controls.Add(home, 3, 0);
            address.Name = "BrowserAddress";
            address.AccessibleName = "Synthetic page address";
            address.PlaceholderText = "Enter an approved synthetic page address";
            address.Dock = DockStyle.None;
            address.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            address.Margin = new(8, 0, 8, 0);
            address.KeyDown += (_, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                NavigateExperimental(address.Text);
            };
            address.Leave += (_, _) => UpdateExperimentalNavigation();
            bar.Controls.Add(address, 4, 0);
            var menu = new ContextMenuStrip();
            var more = MakeButton("More ▾", "More browser actions", () => menu.Show(bar.GetControlFromPosition(5, 0)!, new Point(0, bar.GetControlFromPosition(5, 0)!.Height)));
            more.Name = "BrowserMore";
            more.ContextMenuStrip = menu;
            menu.Items.Add("Loopback HTTP test", null, (_, _) => ExperimentalHost?.NavigateLoopback(false));
            menu.Items.Add("Loopback HTTPS certificate test", null, (_, _) => ExperimentalHost?.NavigateLoopback(true));
            if (experimentalProxyDestinationPort is not null)
                menu.Items.Add("Experimental loopback proxy test", null, (_, _) => ExperimentalHost?.NavigateProxyFixture());
            if (experimentalAlternateProxyPort is not null)
                menu.Items.Add("Switch experimental loopback proxy", null, (_, _) => _ = SwitchExperimentalProxyAsync());
            menu.Items.Add("Loopback observations", null, (_, _) =>
                MessageBox.Show(this, ExperimentalHost?.LoopbackSummary ?? "No loopback observations.", "Synthetic loopback observations"));
            menu.Items.Add(new ToolStripSeparator());
            experimentalFullScreenItem = new ToolStripMenuItem("Enter full screen (F11)", null, (_, _) => ToggleExperimentalFullScreen())
            {
                Name = "ExperimentalFullScreen",
                AccessibleName = "Enter full screen (F11)"
            };
            menu.Items.Add(experimentalFullScreenItem);
            experimentalFindItem = new ToolStripMenuItem("Find in page (Ctrl+F)", null, (_, _) => OpenExperimentalFind())
            { Name = "ExperimentalFind", AccessibleName = "Find in page (Ctrl+F)" };
            experimentalZoomInItem = new ToolStripMenuItem("Zoom in (Ctrl++)", null, (_, _) => ChangeExperimentalZoom(1.1))
            { Name = "ExperimentalZoomIn", AccessibleName = "Zoom in" };
            experimentalZoomOutItem = new ToolStripMenuItem("Zoom out (Ctrl+-)", null, (_, _) => ChangeExperimentalZoom(1 / 1.1))
            { Name = "ExperimentalZoomOut", AccessibleName = "Zoom out" };
            experimentalZoomResetItem = new ToolStripMenuItem("Reset zoom (Ctrl+0)", null, (_, _) => ChangeExperimentalZoom(null))
            { Name = "ExperimentalZoomReset", AccessibleName = "Reset zoom" };
            menu.Items.AddRange([experimentalFindItem, experimentalZoomInItem, experimentalZoomOutItem, experimentalZoomResetItem]);
            menu.Opening += (_, _) => UpdateExperimentalCapabilities();
            menu.Items.Add("Privacy settings unavailable", null, null).Enabled = false;
            // Return from the menu command before opening the modal editor;
            // native automation providers must not be held inside Invoke.
            menu.Items.Add("Synthetic proxy settings", null, (_, _) =>
            {
                if (closing || IsDisposed || !IsHandleCreated) return;
                try { BeginInvoke((Action)OpenSyntheticProxySettings); }
                catch (InvalidOperationException) { }
            });
            menu.Items.Add("Downloads unavailable", null, null).Enabled = false;
            menu.Items.Add("Developer tools unavailable", null, null).Enabled = false;
            bar.Controls.Add(more, 5, 0);
            Disposed += (_, _) => menu.Dispose();
            shell.Controls.Add(bar, 0, 1);
            experimentalFindBar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, AutoSize = true,
                Visible = false, Padding = new(8, 4, 8, 4), BackColor = DesktopStyle.Surface
            };
            experimentalFindBar.ColumnStyles.Add(new(SizeType.AutoSize));
            experimentalFindBar.ColumnStyles.Add(new(SizeType.Percent, 100));
            for (var i = 0; i < 3; i++) experimentalFindBar.ColumnStyles.Add(new(SizeType.AutoSize));
            experimentalFindBar.Controls.Add(new Label { Text = "Find", AutoSize = true, Anchor = AnchorStyles.Left, AccessibleName = "Find in page" }, 0, 0);
            experimentalFindText = new TextBox { Name = "ExperimentalFindText", AccessibleName = "Find text", MaxLength = 256, Dock = DockStyle.Fill };
            experimentalFindText.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _ = StartExperimentalFindAsync(); }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; CloseExperimentalFind(); }
            };
            experimentalFindBar.Controls.Add(experimentalFindText, 1, 0);
            experimentalFindBar.Controls.Add(MakeButton("Previous", "Previous find result (Shift+F3)", () => MoveExperimentalFind(false)), 2, 0);
            experimentalFindBar.Controls.Add(MakeButton("Next", "Next find result (F3)", () => MoveExperimentalFind(true)), 3, 0);
            experimentalFindBar.Controls.Add(MakeButton("Close", "Close find in page", () => CloseExperimentalFind()), 4, 0);
            shell.Controls.Add(experimentalFindBar, 0, 2);
            var bottom = new StatusStrip();
            bottom.Items.Add(new ToolStripStatusLabel("Experimental WebView2 · synthetic profile"));
            // A separate native label exposes the changing status text to UI
            // Automation; the spring ToolStripStatusLabel was absent from the
            // observed accessibility tree in this experimental window.
            var statusLine = new Label { Dock = DockStyle.Bottom, Height = 28, AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft, Text = status.Text };
            status.TextChanged += (_, _) => { if (!statusLine.IsDisposed) statusLine.Text = status.Text; };
            Controls.Add(tabs); Controls.Add(shell); Controls.Add(bottom); Controls.Add(statusLine);
            tabs.SelectedIndexChanged += (_, _) =>
            {
                if (experimentalFindOwner is not null && experimentalFindOwner != ExperimentalCurrent) CloseExperimentalFind();
                UpdateExperimentalNavigation();
            };
            Shown += async (_, _) =>
            {
                if (experimentalProxyUpstreamPort is int upstream && experimentalProxyDestinationPort is int destination)
                {
                    experimentalProxyTransition = true;
                    await experimentalCloseGate!.WaitAsync();
                    LoopbackProxyGateway? candidate = null;
                    try
                    {
                        if (closing || closeComplete) return;
                        var draft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", upstream, false, null, "Local fixture", true);
                        experimentalProxyGeneration = experimentalProxyState!.Begin(draft, false).Generation;
                        candidate = LoopbackProxyGateway.Start(draft, [new IPEndPoint(experimentalProxyDestinationAddress, destination)], listenAddress: experimentalProxyListenerAddress);
                        var health = await ExperimentalProxyHealthProbe.CheckAsync(candidate,
                            new IPEndPoint(experimentalProxyDestinationAddress, destination), TimeSpan.FromSeconds(5), CancellationToken.None);
                        if (closing || health.Outcome != ExperimentalProxyProbeOutcome.ResponseObserved || health.HttpStatus is not (>= 200 and < 400))
                        {
                            experimentalProxyState.GatewayFailed(experimentalProxyGeneration, ExperimentalProxyReason.GatewayUnavailable);
                            status.Text = "Proxy fixture unavailable or no successful response observed; navigation remains blocked.";
                            return;
                        }
                        experimentalProxyGateway = candidate;
                        candidate = null;
                        experimentalProxyState.GatewayReady(experimentalProxyGeneration);
                        await InitializeExperimentalProxyBrowserAsync();
                    }
                    catch (Exception)
                    {
                        experimentalProxyState?.GatewayFailed(experimentalProxyGeneration, ExperimentalProxyReason.GatewayUnavailable);
                        experimentalProxyTransition = true;
                        await StopExperimentalHealthMonitorAsync();
                        if (experimentalProxyGateway is not null)
                        {
                            try { await experimentalProxyGateway.DisposeAsync(); experimentalProxyGateway = null; }
                            catch (Exception) { }
                        }
                        status.Text = "Experimental proxy gateway failed; navigation remains unavailable.";
                    }
                    finally
                    {
                        try { if (candidate is not null) await candidate.DisposeAsync(); }
                        catch (Exception)
                        {
                            experimentalProxyGateway = candidate;
                            experimentalProxyTransition = true;
                            status.Text = "Proxy gateway shutdown incomplete; navigation remains blocked.";
                        }
                        finally { experimentalCloseGate.Release(); }
                    }
                    return;
                }
                if (experimentalProxyRequired && experimentalProxyGateway is null)
                    status.Text = "Proxy configured; apply it to the approved loopback fixture before navigation.";
                else await NewExperimentalTabAsync();
            };
            FormClosing += OnExperimentalClosing;
            FormClosed += (_, _) =>
            {
                experimentalJournal.Add(WebView2Diagnostics.Event.FormClosed, ownerThreadId: Environment.CurrentManagedThreadId);
                EmitExperimentalEvents();
            };
            UpdateExperimentalNavigation();
        }
        catch
        {
            try { experimentalProxySettings?.Dispose(); }
            finally { experimentalReservation.Dispose(); experimentalReservation = null; experimentalLease = null; }
            throw;
        }
    }

    private IBrowserTab? ExperimentalCurrent => tabs.SelectedTab?.Tag as IBrowserTab;
    private WebView2QualificationHost? ExperimentalHost =>
        tabs.SelectedTab is { } page && experimentalHosts.TryGetValue(page, out var host) ? host : null;

    private void UpdateExperimentalNavigation()
    {
        if (IsDisposed || Disposing) return;
        var current = ExperimentalCurrent;
        // This observation cannot authorize a protected profile or establish
        // an OS kill switch; the current gateway shares this process.
        var boundary = experimentalNetworkBoundary?.Observe(experimentalProxyGeneration,
            experimentalProxyGateway?.IsRunning == true);
        // Asynchronous browser events must not replace a partially typed URL.
        if (!address.Focused) address.Text = current?.Address ?? "";
        back.Enabled = current?.CanGoBack == true;
        forward.Enabled = current?.CanGoForward == true;
        reload.Enabled = current is not null;
        reload.Text = current?.IsLoading == true ? "Stop" : "Reload";
        reload.AccessibleName = current?.IsLoading == true ? "Stop loading (Esc)" : "Reload (F5)";
        status.Text = (current?.Status ?? "No tab") +
            (experimentalFullScreen ? " · Full screen (F11 to exit)" : "") +
            (experimentalProxyRequired ? " · Fixture health: " + experimentalHealthStatus : "") +
            " · " + (boundary?.StatusText ?? "OS network enforcement unavailable") +
            " · Synthetic pages only; privacy and proxy enforcement are not qualified.";
    }

    private void UpdateExperimentalCapabilities()
    {
        var capabilities = ExperimentalCurrent?.Capabilities ?? BrowserTabCapabilities.None;
        var canFind = (capabilities & BrowserTabCapabilities.Find) != 0;
        var canZoom = (capabilities & BrowserTabCapabilities.Zoom) != 0;
        if (experimentalFindItem is not null) experimentalFindItem.Enabled = canFind;
        if (experimentalZoomInItem is not null) experimentalZoomInItem.Enabled = canZoom;
        if (experimentalZoomOutItem is not null) experimentalZoomOutItem.Enabled = canZoom;
        if (experimentalZoomResetItem is not null) experimentalZoomResetItem.Enabled = canZoom;
    }

    private void OpenExperimentalFind()
    {
        var current = ExperimentalCurrent;
        if (closing || current is null || (current.Capabilities & BrowserTabCapabilities.Find) == 0 ||
            experimentalFindBar is null || experimentalFindText is null)
        {
            status.Text = "Find in page is not available in this WebView2 runtime.";
            return;
        }
        if (experimentalFindOwner is not null && experimentalFindOwner != current) experimentalFindOwner.StopFind();
        experimentalFindOwner = current;
        experimentalFindBar.Visible = true;
        experimentalFindText.Select();
        experimentalFindText.SelectAll();
    }

    private async Task StartExperimentalFindAsync()
    {
        var owner = experimentalFindOwner;
        var text = experimentalFindText?.Text;
        if (owner is null || owner != ExperimentalCurrent || string.IsNullOrWhiteSpace(text))
        {
            status.Text = "Enter text to find on this page.";
            return;
        }
        try
        {
            var started = await owner.StartFindAsync(text);
            if (!IsDisposed && !Disposing && owner == ExperimentalCurrent)
                status.Text = started ? "Find started." : "Find could not be started.";
        }
        catch (Exception) { if (!IsDisposed && !Disposing) status.Text = "Find could not be started."; }
    }

    private void MoveExperimentalFind(bool forward)
    {
        var owner = experimentalFindOwner;
        if (owner is null || owner != ExperimentalCurrent || !(forward ? owner.FindNext() : owner.FindPrevious()))
            status.Text = "Start a find search before moving between results.";
    }

    private void CloseExperimentalFind()
    {
        var owner = experimentalFindOwner;
        experimentalFindOwner = null;
        if (experimentalFindBar is not null) experimentalFindBar.Visible = false;
        if (owner is not null) owner.StopFind();
    }

    private void ChangeExperimentalZoom(double? multiplier)
    {
        var current = ExperimentalCurrent;
        if (closing || current is null || (current.Capabilities & BrowserTabCapabilities.Zoom) == 0 || current.ZoomFactor is not double zoom)
        {
            status.Text = "Zoom is not available in this WebView2 runtime.";
            return;
        }
        var target = multiplier is double scale ? Math.Clamp(zoom * scale, 0.5, 3.0) : 1.0;
        status.Text = current.TrySetZoom(target) ? $"Zoom: {target:P0}" : "Zoom could not be changed.";
    }

    private void ToggleExperimentalFullScreen()
    {
        if (closing || closeComplete || IsDisposed || Disposing) return;
        if (!experimentalFullScreen)
        {
            var screenBounds = Screen.FromControl(this).Bounds;
            experimentalPreviousWindowState = WindowState;
            experimentalPreviousBorderStyle = FormBorderStyle;
            experimentalPreviousBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = screenBounds;
            experimentalFullScreen = true;
        }
        else
        {
            WindowState = FormWindowState.Normal;
            FormBorderStyle = experimentalPreviousBorderStyle;
            Bounds = experimentalPreviousBounds;
            WindowState = experimentalPreviousWindowState;
            experimentalFullScreen = false;
        }
        if (experimentalFullScreenItem is not null)
        {
            experimentalFullScreenItem.Text = experimentalFullScreen ? "Exit full screen (F11)" : "Enter full screen (F11)";
            experimentalFullScreenItem.AccessibleName = experimentalFullScreenItem.Text;
        }
        UpdateExperimentalNavigation();
    }

    private void NavigateExperimental(string text)
    {
        if (closing || experimentalProxyTransition || ExperimentalCurrent is not { } current) return;
        if (!current.TryNavigate(text.Trim()))
            status.Text = "Only the approved synthetic page addresses can be entered.";
    }

    private async Task<WebView2QualificationHost?> NewExperimentalTabAsync(bool duringTransition = false)
    {
        if (closing || closeComplete || (experimentalProxyTransition && !duringTransition) || experimentalFolder is null ||
            (experimentalProxyRequired && !(duringTransition
                ? experimentalProxyGateway?.IsRunning == true && experimentalProxyState?.Snapshot().HasObservedGateway == true && !experimentalHealthBlocked
                : ExperimentalProxyIsActive()))) return null;
        experimentalLifetimeHosts.RemoveAll(host => host.BrowserProcessExit.IsCompletedSuccessfully);
        if (experimentalLifetimeHosts.Count >= MaxExperimentalLifetimeHosts)
        { status.Text = "Browser process observations are at capacity; close the window before creating more tabs."; return null; }
        var page = new TabPage("Initializing");
        var gatewayEndpoint = experimentalProxyGateway?.Endpoint;
        var proxyArguments = gatewayEndpoint is not null
            ? $"--proxy-server={new UriBuilder(Uri.UriSchemeHttp, gatewayEndpoint.Address.ToString(), gatewayEndpoint.Port).Uri.GetLeftPart(UriPartial.Authority)} --proxy-bypass-list=<-loopback>" : null;
        var proxyTarget = experimentalProxyDestinationPort is int destination
            ? new UriBuilder(Uri.UriSchemeHttp, experimentalProxyDestinationAddress.ToString(), destination, "/").Uri.AbsoluteUri : null;
        var host = new WebView2QualificationHost(experimentalFolder, experimentalJournal, ++experimentalHostId, mainShell: true,
            proxyArguments, proxyTarget, () => !experimentalProxyTransition && (!experimentalProxyRequired || ExperimentalProxyIsActive()));
        host.AcceleratorRequested += HandleExperimentalAccelerator;
        var tab = new WebView2BrowserTab(host);
        page.Tag = tab;
        experimentalHosts.Add(page, host);
        experimentalLifetimeHosts.Add(host);
        tab.Changed += () =>
        {
            if (IsDisposed || Disposing || page.IsDisposed) return;
            void Refresh()
            {
                if (IsDisposed || Disposing || page.IsDisposed) return;
                var title = string.IsNullOrWhiteSpace(tab.Title) ? "New tab" : tab.Title;
                page.Text = title.Length > 28 ? title[..28] + "…" : title;
                page.ToolTipText = title;
                if (tabs.SelectedTab == page) UpdateExperimentalNavigation();
            }
            if (InvokeRequired) { try { BeginInvoke((Action)Refresh); } catch (InvalidOperationException) { } }
            else Refresh();
        };
        page.Controls.Add(tab.View);
        tabs.TabPages.Add(page);
        tabs.SelectedTab = page;
        try { await tab.InitializeAsync(); }
        catch (Exception) { if (!IsDisposed && !page.IsDisposed) status.Text = "WebView2 initialization failed."; }
        return host;
    }

    private async Task<bool> CloseExperimentalPageAsync(TabPage page)
    {
        if (page.Tag is not IBrowserTab tab) return false;
        if (!await tab.CloseAsync())
        {
            if (!IsDisposed) status.Text = tab.Status;
            return false;
        }
        experimentalHosts.Remove(page);
        tabs.TabPages.Remove(page);
        page.Dispose();
        return true;
    }

    private async Task CloseExperimentalTabAsync()
    {
        if (closing || closeComplete || experimentalProxyTransition || experimentalCloseGate is null) return;
        await experimentalCloseGate.WaitAsync();
        try
        {
            if (closing || tabs.SelectedTab is not { } page) return;
            if (await CloseExperimentalPageAsync(page) && !closing && tabs.TabCount == 0)
                await NewExperimentalTabAsync();
        }
        catch (Exception)
        {
            if (!IsDisposed) status.Text = "Tab shutdown incomplete; the synthetic profile remains open.";
        }
        finally { experimentalCloseGate.Release(); }
    }

    private async void OnExperimentalClosing(object? sender, FormClosingEventArgs e)
    {
        if (closeComplete) return;
        e.Cancel = true;
        experimentalJournal.Add(experimentalCloseRequested ? WebView2Diagnostics.Event.FormCloseRepeated : WebView2Diagnostics.Event.FormCloseRequested,
            ownerThreadId: Environment.CurrentManagedThreadId);
        experimentalCloseRequested = true;
        if (closing || experimentalCloseGate is null) return;
        closing = true;
        await experimentalCloseGate.WaitAsync();
        try
        {
            await StopExperimentalHealthMonitorAsync();
            CaptureExperimentalBrowserExits();
            foreach (var page in tabs.TabPages.Cast<TabPage>().ToArray())
                if (!await CloseExperimentalPageAsync(page)) { closing = false; EmitExperimentalEvents(); return; }
            if (!await AwaitExperimentalBrowserExitsAsync()) { closing = false; EmitExperimentalEvents(); return; }
            if (experimentalProxyGateway is not null)
            {
                var closingProxy = experimentalProxyState!.Disconnect();
                await experimentalProxyGateway.DisposeAsync();
                experimentalProxyGateway = null;
                experimentalProxyState.Disconnected(closingProxy.Generation);
            }
            experimentalProxySettings?.Dispose();
            experimentalProxySettings = null;
            experimentalReservation?.Dispose();
            experimentalReservation = null;
            experimentalLease = null;
            EmitExperimentalEvents();
            closeComplete = true;
            BeginInvoke((Action)Close);
        }
        catch (Exception)
        {
            closing = false;
            if (!IsDisposed) status.Text = "Shutdown incomplete; the synthetic profile remains open.";
            EmitExperimentalEvents();
        }
        finally { experimentalCloseGate.Release(); }
    }

    // The message-loop result is intent only. Actual process exit and native
    // subprocess lifetime require an independent observer.
    internal void RecordExperimentalMessageLoopReturned()
    {
        if (!experimentalWebView) return;
        experimentalJournal.Add(WebView2Diagnostics.Event.MessageLoopReturned, ownerThreadId: Environment.CurrentManagedThreadId);
        experimentalJournal.Add(WebView2Diagnostics.Event.ProcessExitIntent, Environment.ExitCode, ownerThreadId: Environment.CurrentManagedThreadId);
        EmitExperimentalEvents();
    }

    private void EmitExperimentalEvents()
    {
        try
        {
            foreach (var record in experimentalJournal.Snapshot())
            {
                if (record.Sequence <= experimentalEmittedSequence) continue;
                Console.WriteLine("QUALIFICATION_EVENT " + System.Text.Json.JsonSerializer.Serialize(record));
                experimentalEmittedSequence = record.Sequence;
            }
        }
        catch (Exception) { }
    }

    private bool ExperimentalProxyIsActive()
    {
        if (experimentalProxyTransition || experimentalHealthBlocked) return false;
        if (experimentalProxyGateway?.IsRunning == true)
            return experimentalProxyState?.Snapshot().HasObservedGateway == true;
        experimentalProxyState?.GatewayFailed(experimentalProxyGeneration, ExperimentalProxyReason.GatewayStopped);
        return false;
    }

    // A controlled-fixture failure blocks application navigation until an
    // explicit reconfiguration; later success cannot silently resume it.
    private void StartExperimentalHealthMonitor(LoopbackProxyGateway gateway, Guid generation)
    {
        if (experimentalHealthMonitor is not null || experimentalProxyDestinationPort is not int destination)
            throw new InvalidOperationException("Proxy monitoring is not ready for a new gateway.");
        experimentalHealthBlocked = false;
        experimentalHealthStatus = "Awaiting periodic check";
        experimentalHealthMonitor = ExperimentalProxyHealthMonitor.Start(gateway,
            new IPEndPoint(experimentalProxyDestinationAddress, destination), generation, observation =>
            {
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (IsDisposed || Disposing || closing || experimentalProxyTransition ||
                            observation.Generation != experimentalProxyGeneration ||
                            !ReferenceEquals(experimentalProxyGateway, gateway) || experimentalHealthMonitor is null) return;
                        if (observation.State != ExperimentalProxyHealthState.Reachable) experimentalHealthBlocked = true;
                        experimentalHealthStatus = observation.State switch
                        {
                            ExperimentalProxyHealthState.Reachable when experimentalHealthBlocked => "Fixture responding; navigation remains blocked until reapply",
                            ExperimentalProxyHealthState.Reachable => "Controlled fixture response observed",
                            ExperimentalProxyHealthState.Degraded => "Fixture check degraded; navigation blocked until reapply",
                            ExperimentalProxyHealthState.TimedOut => "Fixture check timed out; navigation blocked until reapply",
                            _ => "Fixture check unavailable; navigation blocked until reapply"
                        };
                        UpdateExperimentalNavigation();
                    }));
                }
                catch (InvalidOperationException) { }
            });
    }

    private async Task StopExperimentalHealthMonitorAsync()
    {
        var monitor = experimentalHealthMonitor;
        experimentalHealthMonitor = null;
        if (monitor is not null) await monitor.DisposeAsync();
        experimentalHealthStatus = "Not monitored";
    }

    // Keep application navigation blocked while the particular replacement
    // control initializes. A selected tab is not evidence that it is ready.
    private async Task<bool> InitializeExperimentalProxyBrowserAsync()
    {
        var host = await NewExperimentalTabAsync(duringTransition: true);
        if (closing || host?.IsReady != true || experimentalProxyGateway is null)
        {
            experimentalProxyTransition = true;
            experimentalProxyState?.GatewayFailed(experimentalProxyGeneration, ExperimentalProxyReason.GatewayUnavailable);
            await StopExperimentalHealthMonitorAsync();
            if (experimentalProxyGateway is not null)
            {
                await experimentalProxyGateway.DisposeAsync();
                experimentalProxyGateway = null;
            }
            status.Text = "WebView2 initialization incomplete; navigation remains blocked.";
            return false;
        }
        StartExperimentalHealthMonitor(experimentalProxyGateway, experimentalProxyGeneration);
        experimentalProxyTransition = false;
        host.Navigate(WebView2QualificationPolicy.First);
        return true;
    }

    private void CaptureExperimentalBrowserExits()
    {
        if (experimentalPendingBrowserExit is not null) return;
        experimentalPendingExitHosts = experimentalLifetimeHosts.ToArray();
        experimentalPendingBrowserExit = Task.WhenAll(experimentalPendingExitHosts.Select(host => host.BrowserProcessExit));
    }

    private async Task<bool> AwaitExperimentalBrowserExitsAsync()
    {
        if (experimentalPendingBrowserExit is not { } exits) return false;
        try { await exits.WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (TimeoutException)
        { status.Text = "Shutdown incomplete: browser process exit was not observed; the synthetic profile remains reserved."; return false; }
        experimentalPendingBrowserExit = null;
        experimentalPendingExitHosts = null;
        experimentalLifetimeHosts.RemoveAll(host => host.BrowserProcessExit.IsCompletedSuccessfully);
        return true;
    }

    private void OpenSyntheticProxySettings()
    {
        if (closing || closeComplete || experimentalProxySettings is null) return;
        try
        {
            using var editor = new SyntheticProxySettingsForm(experimentalProxySettings, experimentalProfileId.ToString("D"),
                TestSavedExperimentalProxyAsync, ApplySavedExperimentalProxyAsync,
                DisconnectManagedProxyAsync, PrepareProxySettingsChangeAsync);
            editor.ShowDialog(this);
        }
        catch (Exception) { status.Text = "Synthetic proxy settings are unavailable; no new route was selected."; }
    }

    private LoopbackProxyGateway StartSavedExperimentalGateway(ProxyConfiguration selected)
    {
        var settings = experimentalProxySettings ?? throw new IOException("Synthetic proxy settings are unavailable.");
        if (settings.Load() != selected) throw new IOException("The proxy configuration changed; reload it.");
        if (experimentalProxyDestinationPort is not int destination ||
            !IPAddress.TryParse(selected.Settings.Host, out var address) || !IPAddress.IsLoopback(address) ||
            selected.Settings.Port == destination)
            throw new NotSupportedException("Only a separately configured loopback fixture and literal loopback upstream are supported.");
        using var credentials = selected.Settings.AuthenticationRequired
            ? SyntheticProxyCredentialBinding.Create(settings, selected) : null;
        return LoopbackProxyGateway.StartBound(selected, [new IPEndPoint(experimentalProxyDestinationAddress, destination)], credentials, listenAddress: experimentalProxyListenerAddress);
    }

    private async Task<string> TestSavedExperimentalProxyAsync(ProxyConfiguration selected)
    {
        try
        {
            await using var candidate = StartSavedExperimentalGateway(selected);
            var result = await ExperimentalProxyHealthProbe.CheckAsync(candidate,
                new IPEndPoint(experimentalProxyDestinationAddress, experimentalProxyDestinationPort!.Value), TimeSpan.FromSeconds(5), CancellationToken.None);
            return result.Outcome == ExperimentalProxyProbeOutcome.ResponseObserved && result.HttpStatus is >= 200 and < 400
                ? "Controlled fixture response observed. Route and containment are not independently verified."
                : "Fixture response was unsuccessful or unavailable; no route was verified.";
        }
        catch (Exception) { return "Test unavailable: check the saved credentials, literal loopback upstream and approved fixture."; }
    }

    private async Task<bool> PrepareProxySettingsChangeAsync()
    {
        experimentalLifetimeHosts.RemoveAll(host => host.BrowserProcessExit.IsCompletedSuccessfully);
        if (experimentalProxyGateway is null && experimentalHosts.Count == 0 && experimentalLifetimeHosts.Count == 0 && experimentalPendingBrowserExit is null)
        {
            experimentalProxyRequired = true;
            experimentalProxyTransition = true;
            return true;
        }
        return await StopExperimentalRouteAsync();
    }

    private async Task<string> DisconnectManagedProxyAsync() => await StopExperimentalRouteAsync()
        ? "Disconnected. Navigation remains blocked; apply a proxy to resume."
        : "Disconnect incomplete. Navigation remains blocked; browser shutdown must complete.";

    // This gate prevents app-originated navigation before draining. Browser
    // process exit is an observation and does not establish native quiescence.
    private async Task<bool> StopExperimentalRouteAsync()
    {
        if (closing || closeComplete || experimentalCloseGate is null) return false;
        experimentalProxyRequired = true;
        experimentalProxyTransition = true;
        status.Text = "Proxy transition: blocking navigation.";
        await experimentalCloseGate.WaitAsync();
        try
        {
            await StopExperimentalHealthMonitorAsync();
            CaptureExperimentalBrowserExits();
            status.Text = "Proxy transition: draining tabs.";
            foreach (var page in tabs.TabPages.Cast<TabPage>().ToArray())
                if (!await CloseExperimentalPageAsync(page)) { status.Text = "Proxy transition blocked: tab shutdown incomplete."; return false; }
            if (!await AwaitExperimentalBrowserExitsAsync()) return false;
            if (experimentalProxyGateway is not null)
            {
                var disconnect = experimentalProxyState!.Disconnect();
                await experimentalProxyGateway.DisposeAsync();
                experimentalProxyGateway = null;
                experimentalProxyState.Disconnected(disconnect.Generation);
            }
            status.Text = "Proxy disconnected; navigation remains blocked.";
            return true;
        }
        catch (Exception) { status.Text = "Proxy shutdown incomplete; navigation remains blocked."; return false; }
        finally { experimentalCloseGate.Release(); }
    }

    private async Task<string> ApplySavedExperimentalProxyAsync(ProxyConfiguration selected)
    {
        if (!await StopExperimentalRouteAsync()) return "Proxy switch blocked: the previous browser or gateway has not stopped.";
        if (experimentalCloseGate is null) return "Proxy switch blocked: shutdown is in progress.";
        await experimentalCloseGate.WaitAsync();
        LoopbackProxyGateway? candidate = null;
        try
        {
            if (closing || closeComplete) return "Proxy switch blocked: shutdown is in progress.";
            status.Text = "Proxy transition: reconfiguring.";
            var generation = experimentalProxyState!.Begin(selected.Settings, !selected.Settings.AuthenticationRequired || selected.Settings.CredentialId is not null);
            experimentalProxyGeneration = generation.Generation;
            if (generation.State != ExperimentalProxyState.Connecting) return "Saved proxy is invalid or credentials are unavailable; navigation remains blocked.";
            candidate = StartSavedExperimentalGateway(selected);
            var health = await ExperimentalProxyHealthProbe.CheckAsync(candidate,
                new IPEndPoint(experimentalProxyDestinationAddress, experimentalProxyDestinationPort!.Value), TimeSpan.FromSeconds(5), CancellationToken.None);
            if (health.Outcome != ExperimentalProxyProbeOutcome.ResponseObserved || health.HttpStatus is not (>= 200 and < 400))
            {
                experimentalProxyState.GatewayFailed(experimentalProxyGeneration, ExperimentalProxyReason.GatewayUnavailable);
                return "Proxy unavailable or fixture response not observed; navigation remains blocked.";
            }
            // Reject a configuration changed during asynchronous health checking.
            if (experimentalProxySettings!.Load() != selected) throw new IOException("Configuration changed during transition.");
            experimentalProxyGateway = candidate; candidate = null;
            experimentalProxyUpstreamPort = selected.Settings.Port;
            experimentalProxyManaged = true;
            experimentalProxyState.GatewayReady(experimentalProxyGeneration);
            status.Text = "Proxy transition: reinitializing browser.";
            if (!await InitializeExperimentalProxyBrowserAsync())
                return "WebView2 initialization failed; navigation remains blocked.";
            return "Applied. Controlled fixture response observed; routing and containment are not independently verified.";
        }
        catch (Exception)
        {
            experimentalProxyState?.GatewayFailed(experimentalProxyGeneration, ExperimentalProxyReason.GatewayUnavailable);
            experimentalProxyTransition = true;
            await StopExperimentalHealthMonitorAsync();
            if (experimentalProxyGateway is not null)
            {
                try { await experimentalProxyGateway.DisposeAsync(); experimentalProxyGateway = null; }
                catch (Exception) { }
            }
            return "Proxy apply failed; navigation remains blocked and no direct route was selected.";
        }
        finally
        {
            try { if (candidate is not null) await candidate.DisposeAsync(); }
            finally { experimentalCloseGate.Release(); }
        }
    }

    // Development-only fixture switch. The old controls and browser process
    // must exit before a differently configured environment is created.
    private async Task SwitchExperimentalProxyAsync()
    {
        if (closing || closeComplete || experimentalProxyTransition || experimentalProxyManaged || experimentalCloseGate is null ||
            experimentalProxyGateway is null || experimentalProxyUpstreamPort is not int current ||
            experimentalAlternateProxyPort is not int alternate || experimentalProxyDestinationPort is not int destination)
            return;
        experimentalProxyTransition = true;
        status.Text = "Proxy switching: blocking navigation.";
        await experimentalCloseGate.WaitAsync();
        try
        {
            await StopExperimentalHealthMonitorAsync();
            status.Text = "Proxy switching: draining tabs.";
            CaptureExperimentalBrowserExits();
            foreach (var page in tabs.TabPages.Cast<TabPage>().ToArray())
                if (!await CloseExperimentalPageAsync(page)) { status.Text = "Proxy switch blocked: a tab did not close."; return; }
            if (!await AwaitExperimentalBrowserExitsAsync()) return;
            status.Text = "Proxy switching: reconfiguring.";
            var disconnect = experimentalProxyState!.Disconnect();
            await experimentalProxyGateway.DisposeAsync();
            experimentalProxyGateway = null;
            experimentalProxyState.Disconnected(disconnect.Generation);
            var next = current == alternate ? experimentalInitialProxyPort!.Value : alternate;
            var draft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", next, false, null, "Local fixture", true);
            experimentalProxyGeneration = experimentalProxyState.Begin(draft, false).Generation;
            experimentalProxyGateway = LoopbackProxyGateway.Start(draft, [new IPEndPoint(experimentalProxyDestinationAddress, destination)], listenAddress: experimentalProxyListenerAddress);
            var health = await ExperimentalProxyHealthProbe.CheckAsync(experimentalProxyGateway,
                new IPEndPoint(experimentalProxyDestinationAddress, destination), TimeSpan.FromSeconds(5), CancellationToken.None);
            if (health.Outcome != ExperimentalProxyProbeOutcome.ResponseObserved || health.HttpStatus is not (>= 200 and < 400))
            {
                experimentalProxyState.GatewayFailed(experimentalProxyGeneration, ExperimentalProxyReason.GatewayUnavailable);
                await experimentalProxyGateway.DisposeAsync();
                experimentalProxyGateway = null;
                status.Text = "Proxy switch blocked: replacement fixture is unavailable.";
                return;
            }
            experimentalProxyState.GatewayReady(experimentalProxyGeneration);
            experimentalProxyUpstreamPort = next;
            status.Text = "Proxy switching: reinitializing browser.";
            await InitializeExperimentalProxyBrowserAsync();
        }
        catch (Exception)
        {
            await StopExperimentalHealthMonitorAsync();
            experimentalProxyState?.GatewayFailed(experimentalProxyGeneration, ExperimentalProxyReason.GatewayUnavailable);
            status.Text = "Proxy switch blocked; no direct route was selected.";
        }
        finally { experimentalCloseGate.Release(); }
    }

    private bool HandleExperimentalShortcut(Keys keys)
    {
        switch (keys)
        {
            case Keys.Control | Keys.L: address.Select(); address.SelectAll(); break;
            case Keys.Control | Keys.T: _ = NewExperimentalTabAsync(); break;
            case Keys.Control | Keys.W: _ = CloseExperimentalTabAsync(); break;
            case Keys.Control | Keys.F: OpenExperimentalFind(); break;
            case Keys.F3: if (experimentalFindBar?.Visible == true) MoveExperimentalFind(true); else OpenExperimentalFind(); break;
            case Keys.Shift | Keys.F3: if (experimentalFindBar?.Visible == true) MoveExperimentalFind(false); else OpenExperimentalFind(); break;
            case Keys.Control | Keys.Oemplus:
            case Keys.Control | Keys.Shift | Keys.Oemplus:
            case Keys.Control | Keys.Add: ChangeExperimentalZoom(1.1); break;
            case Keys.Control | Keys.OemMinus:
            case Keys.Control | Keys.Subtract: ChangeExperimentalZoom(1 / 1.1); break;
            case Keys.Control | Keys.D0:
            case Keys.Control | Keys.NumPad0: ChangeExperimentalZoom(null); break;
            case Keys.F5: ExperimentalCurrent?.Reload(); break;
            case Keys.F11: ToggleExperimentalFullScreen(); break;
            case Keys.Escape: if (experimentalFindBar?.Visible == true) CloseExperimentalFind(); else ExperimentalCurrent?.Stop(); break;
            case Keys.Alt | Keys.Left: ExperimentalCurrent?.Back(); break;
            case Keys.Alt | Keys.Right: ExperimentalCurrent?.Forward(); break;
            case Keys.Control | Keys.Tab:
                if (tabs.TabCount > 0) tabs.SelectedIndex = (tabs.SelectedIndex + 1) % tabs.TabCount;
                break;
            default: return false;
        }
        return true;
    }

    // WebView2 accelerator callbacks must not synchronously re-enter the
    // browser process. Handle only the same explicit browser commands and post
    // them to the owning WinForms queue.
    internal bool HandleExperimentalAccelerator(Keys keys)
    {
        if (!experimentalWebView || closing || closeComplete || IsDisposed || Disposing || !IsHandleCreated)
            return false;
        if (keys is not (Keys.Control | Keys.L) and not (Keys.Control | Keys.T) and not (Keys.Control | Keys.W)
            and not (Keys.Control | Keys.Tab) and not (Keys.Control | Keys.F) and not Keys.F3 and not (Keys.Shift | Keys.F3)
            and not (Keys.Control | Keys.Oemplus) and not (Keys.Control | Keys.Shift | Keys.Oemplus) and not (Keys.Control | Keys.Add)
            and not (Keys.Control | Keys.OemMinus) and not (Keys.Control | Keys.Subtract)
            and not (Keys.Control | Keys.D0) and not (Keys.Control | Keys.NumPad0)
            and not Keys.F5 and not Keys.F11 and not Keys.Escape
            and not (Keys.Alt | Keys.Left) and not (Keys.Alt | Keys.Right)) return false;
        try
        {
            BeginInvoke((Action)(() =>
            {
                if (!closing && !closeComplete && !IsDisposed && !Disposing)
                    HandleExperimentalShortcut(keys);
            }));
            return true;
        }
        catch (InvalidOperationException) { return false; }
    }
}
