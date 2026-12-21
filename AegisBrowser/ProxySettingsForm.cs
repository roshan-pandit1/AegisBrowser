using System.Drawing;
using System.Windows.Forms;
using AegisBrowser.Core;

namespace AegisBrowser;

/// <summary>Edits per-profile Standard application proxy settings with quick-paste parsing, live transport testing, and real-time updates.</summary>
internal sealed class ProxySettingsForm : Form
{
    private readonly IProxyConfigurationEditor editor;
    private readonly ProfileDefinition profile;
    private ProxyConfiguration? currentSaved;
    private readonly Func<string, bool> confirm;
    private readonly IProxySavedDiagnostics? diagnostics;
    private readonly IProxyConfigurationTransfer? transfer;
    private readonly IProxyTransportTester? transportTester;
    private readonly IProxyGeoResolver? geoResolver;
    private readonly IProxyCredentialVault? credentialVault;
    private readonly bool isLiveProfile;
    private readonly bool hasCliProxyOverride;
    private ProfileProxyStatus? activeStatus;
    private readonly string? lastUpstreamError;
    private readonly Func<ProxyConfiguration, Task<ProfileProxyStatus>>? onSavedLiveAsync;
    private readonly Action<QaRegionalSettings>? onRegionalSettingsSynced;
    private readonly Func<string?> chooseExportPath, chooseImportPath;

    private sealed class TopAlignedScrollPanel : Panel
    {
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool SuppressAutoScrollOnFocus { get; set; }

        protected override Point ScrollToControl(Control activeControl) =>
            SuppressAutoScrollOnFocus ? DisplayRectangle.Location : base.ScrollToControl(activeControl);
    }

    private readonly TopAlignedScrollPanel bodyScrollPanel = new()
    {
        Name = "ProxyBodyScroll",
        Dock = DockStyle.Fill,
        AutoScroll = true,
        AutoScrollMargin = Size.Empty,
        AutoScrollMinSize = Size.Empty,
        Padding = new Padding(16, 10, 16, 4),
        TabIndex = 0
    };
    private readonly TableLayoutPanel bodyLayout = new()
    {
        Name = "ProxyMainLayout",
        Dock = DockStyle.Top,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        ColumnCount = 2,
        RowCount = 13,
        Margin = Padding.Empty,
        TabIndex = 0
    };
    private readonly Panel footerPanel = new()
    {
        Name = "ProxyFooterPanel",
        Dock = DockStyle.Bottom,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Padding = new Padding(16, 10, 16, 12),
        TabIndex = 1
    };

    private readonly Label availabilityBanner = new()
    {
        Name = "ProxyAvailability",
        AccessibleName = "Proxy networking availability",
        Dock = DockStyle.Fill,
        AutoSize = true,
        BackColor = SystemColors.ControlLight,
        Padding = new Padding(10, 6, 10, 6),
        Margin = new Padding(0, 0, 0, 8)
    };
    private readonly Label defaultProfileHint = new()
    {
        Name = "DefaultProfileProxyHint",
        AccessibleName = "Default profile cookie isolation recommendation",
        Dock = DockStyle.Fill,
        AutoSize = true,
        BackColor = Color.FromArgb(244, 248, 254),
        ForeColor = Color.FromArgb(38, 72, 115),
        Padding = new Padding(10, 5, 10, 5),
        Margin = new Padding(0, 0, 0, 6),
        Visible = false
    };
    private readonly TextBox quickPaste = new()
    {
        Name = "ProxyQuickPaste",
        AccessibleName = "Quick paste proxy",
        Dock = DockStyle.Fill,
        MaxLength = 4608,
        PlaceholderText = "host:port, host:port:user:pass, user:pass@host:port, or socks5h://..."
    };
    private readonly Label quickPasteHint = new()
    {
        Name = "ProxyQuickPasteHint",
        AccessibleName = "Quick paste status",
        Dock = DockStyle.Fill,
        AutoSize = true,
        Visible = false,
        Margin = new Padding(0, 0, 0, 4)
    };
    private readonly ComboBox protocol = new()
    {
        Name = "ProxyProtocol",
        AccessibleName = "Saved proxy mode",
        DropDownStyle = ComboBoxStyle.DropDownList,
        Dock = DockStyle.Fill
    };
    private readonly TextBox host = new()
    {
        Name = "ProxyHost",
        AccessibleName = "Proxy hostname or IP address",
        Dock = DockStyle.Fill,
        MaxLength = 253,
        PlaceholderText = "proxy.example.com or 192.0.2.10"
    };
    private readonly NumericUpDown port = new()
    {
        Name = "ProxyPort",
        AccessibleName = "Proxy port",
        Minimum = 1,
        Maximum = 65535,
        Value = 8080,
        Dock = DockStyle.Fill,
        MinimumSize = new Size(105, 0)
    };
    private readonly TextBox username = new()
    {
        Name = "ProxyUsername",
        AccessibleName = "New proxy username",
        Dock = DockStyle.Fill,
        MaxLength = 512,
        PlaceholderText = "Optional"
    };
    private readonly TextBox password = new()
    {
        Name = "ProxyPassword",
        AccessibleName = "New proxy password",
        Dock = DockStyle.Fill,
        MaxLength = 4096,
        UseSystemPasswordChar = true,
        PlaceholderText = "Optional"
    };
    private readonly Button togglePassword = new()
    {
        Name = "ToggleProxyPassword",
        Text = "Show",
        AccessibleName = "Show proxy password",
        AutoSize = true,
        Margin = new Padding(6, 0, 0, 0)
    };
    private readonly Button clearCredentials = new()
    {
        Name = "ClearProxyCredentials",
        Text = "Clear saved credentials",
        AccessibleName = "Clear saved proxy credentials",
        AutoSize = true,
        Visible = false,
        Margin = new Padding(6, 0, 0, 0)
    };
    private readonly Label credentialHint = new()
    {
        Name = "ProxyCredentialHint",
        AccessibleName = "Credential status",
        AutoSize = true,
        Dock = DockStyle.Fill,
        ForeColor = SystemColors.GrayText,
        Visible = false,
        Margin = new Padding(0, 0, 0, 4)
    };

    private readonly Button test = new()
    {
        Name = "TestSavedProxy",
        Text = "Test connection",
        AccessibleName = "Test proxy connection",
        AutoSize = true,
        Margin = new Padding(0, 0, 8, 0)
    };
    private readonly Button syncRegion = new()
    {
        Name = "SyncRegionFromProxy",
        Text = "Sync Region from Proxy",
        AccessibleName = "Sync Regional QA settings from proxy IP",
        AutoSize = true,
        Margin = new Padding(0, 0, 8, 0)
    };
    private readonly Button cancelTest = new()
    {
        Name = "CancelProxyTest",
        Text = "Cancel test",
        AccessibleName = "Cancel proxy transport test",
        AutoSize = true,
        Enabled = false,
        Visible = false,
        Margin = new Padding(0, 0, 8, 0)
    };
    private readonly Label testResult = new()
    {
        Name = "ProxyTestResult",
        AccessibleName = "Proxy transport test result",
        AutoSize = true,
        Dock = DockStyle.Fill,
        Anchor = AnchorStyles.Left,
        Margin = new Padding(0, 5, 0, 5)
    };

    private readonly Button advancedToggle = new()
    {
        Name = "ToggleProxyAdvanced",
        Text = "Advanced \u25b8",
        AccessibleName = "Toggle advanced proxy options",
        FlatStyle = FlatStyle.Flat,
        AutoSize = true,
        Anchor = AnchorStyles.Left,
        Margin = new Padding(0, 4, 0, 2),
        Padding = new Padding(2, 2, 6, 2)
    };
    private readonly TableLayoutPanel advancedPanel = new()
    {
        Name = "ProxyAdvancedPanel",
        AccessibleName = "Advanced proxy options",
        Dock = DockStyle.Fill,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        ColumnCount = 2,
        RowCount = 4,
        Visible = false,
        BackColor = SystemColors.ControlLight,
        Padding = new Padding(10, 8, 10, 8),
        Margin = new Padding(0, 2, 0, 4)
    };
    private readonly TextBox label = new()
    {
        Name = "ProxyLabel",
        AccessibleName = "Proxy label",
        Dock = DockStyle.Fill,
        MaxLength = 120,
        PlaceholderText = "Optional note (e.g. US-East residential)"
    };
    private readonly TextBox diagnosticEndpoint = new()
    {
        Name = "ProxyDiagnosticEndpoint",
        AccessibleName = "Trusted diagnostic endpoint URL",
        Dock = DockStyle.Fill,
        MaxLength = 2048,
        PlaceholderText = "https://api.ipify.org"
    };
    private readonly Button import = new()
    {
        Name = "ImportProxyConfiguration",
        Text = "Import proxy",
        AccessibleName = "Preview and load proxy configuration",
        AutoSize = true,
        Margin = new Padding(0, 0, 6, 0)
    };
    private readonly Button export = new()
    {
        Name = "ExportSavedProxy",
        Text = "Export saved proxy",
        AccessibleName = "Export saved proxy configuration",
        AutoSize = true,
        Margin = new Padding(0, 0, 8, 0)
    };
    private readonly Label diagnosticWarning = new()
    {
        Name = "ProxyTestWarning",
        AccessibleName = "Proxy test limitations",
        Dock = DockStyle.Fill,
        AutoSize = true,
        ForeColor = SystemColors.ControlDarkDark,
        Margin = new Padding(0, 4, 0, 0),
        Text = "Traffic routes via this profile's local LoopbackProxyGateway; OS-level WFP kill-switch containment is disabled. " +
               "The connection test probes the proxy directly with .NET sockets (optional HTTPS Diagnostic URL) and does not test Chromium."
    };

    private readonly Label feedback = new()
    {
        Name = "ProxyFeedback",
        AccessibleName = "Proxy settings messages",
        AutoSize = true,
        Dock = DockStyle.Fill,
        Visible = false,
        Margin = new Padding(0, 4, 0, 2)
    };
    private readonly Button save = new()
    {
        Name = "SaveProxyDraft",
        Text = "Save",
        AccessibleName = "Save proxy settings",
        AutoSize = true,
        Padding = new Padding(10, 2, 10, 2),
        Margin = new Padding(0, 0, 8, 0)
    };
    private readonly Button cancel = new()
    {
        Name = "CancelProxyDraft",
        Text = "Cancel",
        AccessibleName = "Cancel proxy editing",
        AutoSize = true,
        DialogResult = DialogResult.Cancel,
        Padding = new Padding(8, 2, 8, 2),
        Margin = Padding.Empty
    };

    private CancellationTokenSource? testCancellation;
    private bool isInitializing = true;
    private bool saving, testing, transferring;
    private bool importedConfiguration, importedRequiresAuthentication;
    private bool pendingClearSavedCredentials;
    private bool applyingQuickPaste;
    private bool advancedExpanded;
    private Label? quickPasteRowLabel;

    public string? SavedMessage { get; private set; }
    public QaRegionalSettings? SyncedRegionalSettings { get; private set; }

    public ProxySettingsForm(
        IProxyConfigurationEditor editor,
        ProfileDefinition profile,
        ProxyConfiguration? original,
        Func<string, bool>? confirm = null,
        IProxySavedDiagnostics? diagnostics = null,
        IProxyConfigurationTransfer? transfer = null,
        Func<string?>? chooseExportPath = null,
        Func<string?>? chooseImportPath = null,
        IProxyTransportTester? transportTester = null,
        IProxyCredentialVault? credentialVault = null,
        bool isLiveProfile = false,
        bool hasCliProxyOverride = false,
        ProfileProxyStatus? activeStatus = null,
        Func<ProxyConfiguration, Task<ProfileProxyStatus>>? onSavedLiveAsync = null,
        IProxyGeoResolver? geoResolver = null,
        Action<QaRegionalSettings>? onRegionalSettingsSynced = null,
        string? lastUpstreamError = null)
    {
        this.editor = editor;
        this.profile = profile;
        currentSaved = original;
        this.diagnostics = diagnostics;
        this.transfer = transfer;
        this.transportTester = transportTester ?? (diagnostics is null ? new ProxyTransportTester() : null);
        this.geoResolver = geoResolver ?? (this.transportTester as IProxyGeoResolver) ?? (diagnostics is null ? new ProxyTransportTester() : null);
        this.credentialVault = credentialVault;
        this.isLiveProfile = isLiveProfile;
        this.hasCliProxyOverride = hasCliProxyOverride;
        this.activeStatus = activeStatus;
        this.lastUpstreamError = lastUpstreamError;
        this.onSavedLiveAsync = onSavedLiveAsync;
        this.onRegionalSettingsSynced = onRegionalSettingsSynced;
        this.chooseExportPath = chooseExportPath ?? ChooseExportPath;
        this.chooseImportPath = chooseImportPath ?? ChooseImportPath;
        this.confirm = confirm ?? (message => MessageBox.Show(this, message, "Proxy settings", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes);

        Text = "Proxy settings \u2014 Standard application proxy";
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(750, 400);
        MinimumSize = new Size(650, 250);

        bodyScrollPanel.SuppressAutoScrollOnFocus = true;
        SuspendLayout();
        bodyScrollPanel.SuspendLayout();
        bodyLayout.SuspendLayout();
        advancedPanel.SuspendLayout();
        footerPanel.SuspendLayout();

        // AutoSize column 0 guarantees labels never wrap mid-word at any Windows DPI scale.
        bodyLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bodyLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        for (var i = 0; i < 13; i++)
            bodyLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        static Label FieldLabel(string text, string? name = null) => new()
        {
            Name = name ?? "",
            Text = text,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 7, 14, 5)
        };

        void AddFieldRow(Label rowLabel, Control fieldControl, int row)
        {
            bodyLayout.Controls.Add(rowLabel, 0, row);
            fieldControl.Margin = new Padding(0, 3, 0, 3);
            bodyLayout.Controls.Add(fieldControl, 1, row);
        }

        // Row 0: Compact 1-line status banner.
        UpdateAvailabilityBanner();
        bodyLayout.Controls.Add(availabilityBanner, 0, 0);
        bodyLayout.SetColumnSpan(availabilityBanner, 2);

        // Row 1: Subtle non-blocking recommendation when configuring a proxy on the shared 'default' profile.
        bodyLayout.Controls.Add(defaultProfileHint, 0, 1);
        bodyLayout.SetColumnSpan(defaultProfileHint, 2);

        // Row 2 & 3: Quick paste input + inline confirmation/validation hint.
        quickPasteRowLabel = FieldLabel("Quick paste", "ProxyQuickPasteLabel");
        quickPaste.TabIndex = 0;
        AddFieldRow(quickPasteRowLabel, quickPaste, 2);
        bodyLayout.Controls.Add(quickPasteHint, 1, 3);

        // Row 4: Simple Mode selector.
        protocol.Items.AddRange([
            "No proxy (direct)",
            "HTTP",
            "HTTPS",
            "SOCKS5h"
        ]);
        protocol.TabIndex = 1;
        AddFieldRow(FieldLabel("Mode", "ProxyModeLabel"), protocol, 4);

        // Row 5: Host (75%) + Port (25%) on a single row.
        var hostPortRow = new TableLayoutPanel
        {
            Name = "ProxyHostPortRow",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            RowCount = 1,
            Margin = Padding.Empty
        };
        hostPortRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 72F));
        hostPortRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        hostPortRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28F));
        hostPortRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        host.Margin = Padding.Empty;
        port.Margin = Padding.Empty;
        var portLabel = new Label
        {
            Name = "ProxyPortLabel",
            Text = "Port",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(12, 6, 8, 4)
        };
        hostPortRow.TabIndex = 2;
        host.TabIndex = 0;
        port.TabIndex = 1;
        hostPortRow.Controls.Add(host, 0, 0);
        hostPortRow.Controls.Add(portLabel, 1, 0);
        hostPortRow.Controls.Add(port, 2, 0);
        AddFieldRow(FieldLabel("Host", "ProxyHostLabel"), hostPortRow, 5);

        // Row 6: Optional Username directly usable when a proxy mode is selected.
        username.TabIndex = 3;
        AddFieldRow(FieldLabel("Username", "ProxyUsernameLabel"), username, 6);

        // Row 7 & 8: Optional Password + Show/Hide toggle + conditional Clear saved credentials.
        var passwordRow = new TableLayoutPanel
        {
            Name = "ProxyPasswordRow",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            RowCount = 1,
            Margin = Padding.Empty
        };
        passwordRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        passwordRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        passwordRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        passwordRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        passwordRow.TabIndex = 4;
        password.TabIndex = 0;
        togglePassword.TabIndex = 1;
        clearCredentials.TabIndex = 2;
        password.Margin = Padding.Empty;
        passwordRow.Controls.Add(password, 0, 0);
        passwordRow.Controls.Add(togglePassword, 1, 0);
        passwordRow.Controls.Add(clearCredentials, 2, 0);
        AddFieldRow(FieldLabel("Password", "ProxyPasswordLabel"), passwordRow, 7);
        bodyLayout.Controls.Add(credentialHint, 1, 8);

        // Row 9: Prominent Test connection + Sync Region from Proxy + Cancel test (while running) + inline plain-language result.
        var testRow = new TableLayoutPanel
        {
            Name = "ProxyTestRow",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 4,
            RowCount = 1,
            Margin = new Padding(0, 6, 0, 2),
            TabIndex = 5
        };
        testRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        testRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        testRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        testRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        testRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        test.TabIndex = 0;
        syncRegion.TabIndex = 1;
        cancelTest.TabIndex = 2;
        testRow.Controls.Add(test, 0, 0);
        testRow.Controls.Add(syncRegion, 1, 0);
        testRow.Controls.Add(cancelTest, 2, 0);
        testRow.Controls.Add(testResult, 3, 0);
        bodyLayout.Controls.Add(testRow, 1, 9);

        // Row 10 & 11: Collapsible "Advanced ▸" section (collapsed by default).
        advancedToggle.TabIndex = 6;
        advancedPanel.TabIndex = 7;
        advancedToggle.FlatAppearance.BorderSize = 0;
        bodyLayout.Controls.Add(advancedToggle, 0, 10);
        bodyLayout.SetColumnSpan(advancedToggle, 2);

        advancedPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        advancedPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        for (var i = 0; i < 4; i++)
            advancedPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        label.Margin = new Padding(0, 3, 0, 3);
        advancedPanel.Controls.Add(FieldLabel("Label", "ProxyLabelCaption"), 0, 0);
        advancedPanel.Controls.Add(label, 1, 0);

        diagnosticEndpoint.Margin = new Padding(0, 3, 0, 3);
        advancedPanel.Controls.Add(FieldLabel("Diagnostic URL", "ProxyDiagnosticEndpointLabel"), 0, 1);
        advancedPanel.Controls.Add(diagnosticEndpoint, 1, 1);

        var transferButtons = new FlowLayoutPanel
        {
            Name = "ProxyTransferPanel",
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Visible = transfer is not null,
            Margin = new Padding(0, 4, 0, 2)
        };
        var transferNote = new Label
        {
            AutoSize = true,
            ForeColor = SystemColors.ControlDarkDark,
            Margin = new Padding(0, 6, 0, 4),
            Text = "JSON files are unencrypted and exclude credentials."
        };
        transferButtons.Controls.AddRange([import, export, transferNote]);
        advancedPanel.Controls.Add(transferButtons, 0, 2);
        advancedPanel.SetColumnSpan(transferButtons, 2);

        advancedPanel.Controls.Add(diagnosticWarning, 0, 3);
        advancedPanel.SetColumnSpan(diagnosticWarning, 2);

        bodyLayout.Controls.Add(advancedPanel, 0, 11);
        bodyLayout.SetColumnSpan(advancedPanel, 2);

        // Row 12: Validation / save / transfer feedback banner.
        bodyLayout.Controls.Add(feedback, 0, 12);
        bodyLayout.SetColumnSpan(feedback, 2);

        bodyScrollPanel.Controls.Add(bodyLayout);

        // Pinned bottom footer with right-aligned Save and Cancel buttons.
        var footerButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = Padding.Empty
        };
        footerButtons.Controls.AddRange([cancel, save]);
        footerPanel.Controls.Add(footerButtons);
        footerPanel.Paint += (_, e) =>
        {
            using var pen = new Pen(SystemColors.ControlLight);
            e.Graphics.DrawLine(pen, 0, 0, footerPanel.Width, 0);
        };

        // Add Fill panel before Bottom panel so DockStyle.Bottom reserves space first without overlapping content.
        Controls.Add(bodyScrollPanel);
        Controls.Add(footerPanel);

        // Auto-toggle visibility of dynamic hint labels whenever their text changes.
        defaultProfileHint.TextChanged += (_, _) => SetDynamicLabelVisibility(defaultProfileHint);
        quickPasteHint.TextChanged += (_, _) => SetDynamicLabelVisibility(quickPasteHint);
        credentialHint.TextChanged += (_, _) => SetDynamicLabelVisibility(credentialHint);
        feedback.TextChanged += (_, _) => SetDynamicLabelVisibility(feedback);

        // Populate initial saved settings.
        var settings = currentSaved?.Settings;
        protocol.SelectedIndex = settings is null ? 0 : (int)settings.Protocol;
        if (settings is not null && settings.Protocol != ProxyProtocol.Direct)
        {
            host.Text = settings.Host;
            port.Value = settings.Port;
            label.Text = settings.Label;
        }
        UpdateCredentialHint();
        UpdateControls();

        AcceptButton = save;
        CancelButton = cancel;

        quickPaste.TextChanged += (_, _) => ApplyQuickPasteFromInput();
        quickPaste.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                ApplyQuickPasteFromInput();
            }
        };
        protocol.SelectedIndexChanged += (_, _) =>
        {
            if (!applyingQuickPaste && protocol.SelectedIndex == 0 && quickPaste.Text.Length > 0)
                ClearQuickPasteSilently();
            UpdateControls();
            UpdateCredentialHint();
        };
        username.TextChanged += (_, _) =>
        {
            if (username.Text.Length > 0)
                pendingClearSavedCredentials = false;
            UpdateCredentialHint();
        };
        password.TextChanged += (_, _) =>
        {
            if (password.Text.Length > 0)
                pendingClearSavedCredentials = false;
            UpdateCredentialHint();
        };
        togglePassword.Click += (_, _) =>
        {
            var masked = !password.UseSystemPasswordChar;
            password.UseSystemPasswordChar = masked;
            togglePassword.Text = masked ? "Show" : "Hide";
            togglePassword.AccessibleName = masked ? "Show proxy password" : "Hide proxy password";
        };
        clearCredentials.Click += (_, _) =>
        {
            pendingClearSavedCredentials = true;
            username.Clear();
            password.Clear();
            ClearQuickPasteSilently();
            UpdateCredentialHint();
            UpdateControls();
        };
        advancedToggle.Click += (_, _) => SetAdvancedExpanded(!advancedExpanded);

        save.Click += async (_, _) => await SaveSettingsAsync();
        export.Click += async (_, _) => await ExportSaved();
        import.Click += async (_, _) => await ImportConfiguration();
        test.Click += async (_, _) => await TestEnteredProxyAsync();
        syncRegion.Click += async (_, _) => await SyncRegionFromEnteredProxyAsync();
        cancelTest.Click += (_, _) => testCancellation?.Cancel();
        FormClosing += (_, e) =>
        {
            if (saving || testing || transferring)
            {
                e.Cancel = true;
                testCancellation?.Cancel();
            }
        };

        ActiveControl = quickPaste;
        advancedPanel.ResumeLayout(false);
        bodyLayout.ResumeLayout(false);
        bodyScrollPanel.ResumeLayout(false);
        footerPanel.ResumeLayout(false);
        ResumeLayout(false);

        isInitializing = false;
        FitDialogToContent(resetScrollToTop: true);
        bodyScrollPanel.SuppressAutoScrollOnFocus = false;
    }

    protected override void OnLoad(EventArgs e)
    {
        bodyScrollPanel.SuppressAutoScrollOnFocus = true;
        try
        {
            base.OnLoad(e);
            FitDialogToContent(resetScrollToTop: true);
            FocusFirstPrimaryControlWithoutScrolling();
        }
        finally
        {
            bodyScrollPanel.SuppressAutoScrollOnFocus = false;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        bodyScrollPanel.SuppressAutoScrollOnFocus = true;
        try
        {
            base.OnShown(e);
            FitDialogToContent(resetScrollToTop: true);
            FocusFirstPrimaryControlWithoutScrolling();
        }
        finally
        {
            bodyScrollPanel.SuppressAutoScrollOnFocus = false;
        }
    }

    private void FocusFirstPrimaryControlWithoutScrolling()
    {
        var primaryTarget = quickPaste.Enabled ? (Control)quickPaste : protocol;
        if (ActiveControl != primaryTarget)
            ActiveControl = primaryTarget;
        if (primaryTarget.CanFocus && !primaryTarget.Focused)
            primaryTarget.Select();
        ResetScrollToTop();
    }

    private void ResetScrollToTop()
    {
        bodyScrollPanel.AutoScrollMargin = Size.Empty;
        bodyScrollPanel.AutoScrollMinSize = Size.Empty;
        if (bodyScrollPanel.VerticalScroll.Value != 0)
            bodyScrollPanel.VerticalScroll.Value = 0;
        if (bodyScrollPanel.HorizontalScroll.Value != 0)
            bodyScrollPanel.HorizontalScroll.Value = 0;
        bodyScrollPanel.AutoScrollPosition = Point.Empty;
    }

    private void UpdateWrappingLabelConstraints(int contentWidth)
    {
        var fullSpanWidth = Math.Max(320, contentWidth);
        availabilityBanner.MaximumSize = new Size(fullSpanWidth, 0);
        defaultProfileHint.MaximumSize = new Size(fullSpanWidth, 0);
        feedback.MaximumSize = new Size(fullSpanWidth, 0);
        diagnosticWarning.MaximumSize = new Size(Math.Max(260, fullSpanWidth - advancedPanel.Padding.Horizontal), 0);

        var col0Width = quickPasteRowLabel is not null
            ? quickPasteRowLabel.PreferredWidth + quickPasteRowLabel.Margin.Horizontal
            : 100;
        var col1Width = Math.Max(220, fullSpanWidth - col0Width);
        quickPasteHint.MaximumSize = new Size(col1Width, 0);
        credentialHint.MaximumSize = new Size(col1Width, 0);

        var actionButtonsWidth =
            test.PreferredSize.Width + test.Margin.Horizontal +
            syncRegion.PreferredSize.Width + syncRegion.Margin.Horizontal +
            (cancelTest.Visible ? cancelTest.PreferredSize.Width + cancelTest.Margin.Horizontal : 0);
        testResult.MaximumSize = new Size(Math.Max(140, col1Width - actionButtonsWidth - 4), 0);
    }

    private void SetDynamicLabelVisibility(Label target)
    {
        var shouldShow = target.Text.Length > 0;
        target.Visible = shouldShow;
        if (!isInitializing)
            FitDialogToContent();
    }

    private void SetAdvancedExpanded(bool expanded)
    {
        advancedExpanded = expanded;
        advancedPanel.Visible = expanded;
        advancedToggle.Text = expanded ? "Advanced \u25be" : "Advanced \u25b8";
        FitDialogToContent(resetScrollToTop: !expanded);
    }

    private void FitDialogToContent(bool resetScrollToTop = false)
    {
        if (isInitializing || IsDisposed || WindowState != FormWindowState.Normal) return;

        var previousSuppress = bodyScrollPanel.SuppressAutoScrollOnFocus;
        bodyScrollPanel.SuppressAutoScrollOnFocus = true;
        try
        {
            if (resetScrollToTop)
                ResetScrollToTop();

            var contentWidth = Math.Max(360, ClientSize.Width - bodyScrollPanel.Padding.Horizontal);
            UpdateWrappingLabelConstraints(contentWidth);

            if (advancedExpanded)
                advancedPanel.PerformLayout();
            bodyLayout.PerformLayout();
            footerPanel.PerformLayout();
            bodyScrollPanel.PerformLayout();
            PerformLayout();

            var preferredBody = bodyLayout.GetPreferredSize(new Size(contentWidth, 0));
            var neededWithoutScrollbar = preferredBody.Height + bodyScrollPanel.Padding.Vertical + footerPanel.Height + 2;

            var screenHeight = (IsHandleCreated ? Screen.FromControl(this) : Screen.PrimaryScreen)?.WorkingArea.Height ?? 900;
            var frameHeight = Math.Max(0, Height - ClientSize.Height);
            var dpiScale = DeviceDpi > 0 ? DeviceDpi / 96.0 : 1.0;
            var minClientHeight = Math.Max((int)Math.Round(210 * dpiScale), MinimumSize.Height - frameHeight);
            var maxClientHeight = Math.Max(minClientHeight, screenHeight - 48 - frameHeight);

            var targetHeight = Math.Clamp(neededWithoutScrollbar, minClientHeight, maxClientHeight);
            if (ClientSize.Height != targetHeight)
                ClientSize = new Size(ClientSize.Width, targetHeight);

            var settledInnerWidth = Math.Max(360, bodyScrollPanel.ClientSize.Width - bodyScrollPanel.Padding.Horizontal);
            if (settledInnerWidth != contentWidth)
                UpdateWrappingLabelConstraints(settledInnerWidth);

            if (advancedExpanded)
                advancedPanel.PerformLayout();
            bodyLayout.PerformLayout();
            footerPanel.PerformLayout();
            bodyScrollPanel.PerformLayout();
            PerformLayout();

            var settledNeeded = bodyLayout.Height + bodyScrollPanel.Padding.Vertical + footerPanel.Height + 2;
            var settledTarget = Math.Clamp(settledNeeded, minClientHeight, maxClientHeight);
            if (ClientSize.Height != settledTarget)
            {
                ClientSize = new Size(ClientSize.Width, settledTarget);
                bodyLayout.PerformLayout();
                bodyScrollPanel.PerformLayout();
                PerformLayout();
            }

            if (resetScrollToTop || !bodyScrollPanel.VerticalScroll.Visible)
                ResetScrollToTop();
        }
        finally
        {
            bodyScrollPanel.SuppressAutoScrollOnFocus = previousSuppress;
        }
    }

    private void ClearQuickPasteSilently()
    {
        applyingQuickPaste = true;
        try
        {
            quickPaste.Clear();
            quickPasteHint.Text = "";
        }
        finally
        {
            applyingQuickPaste = false;
        }
    }

    private void ApplyQuickPasteFromInput()
    {
        if (applyingQuickPaste) return;
        var raw = quickPaste.Text;
        if (string.IsNullOrWhiteSpace(raw))
        {
            quickPasteHint.Text = "";
            return;
        }

        if (!ProxyQuickPaste.TryParse(raw, out var parsed, out var error) || parsed is null)
        {
            quickPasteHint.ForeColor = Color.FromArgb(164, 38, 44);
            quickPasteHint.Text = error;
            return;
        }

        applyingQuickPaste = true;
        try
        {
            protocol.SelectedIndex = (int)parsed.Protocol;
            host.Text = parsed.Host;
            port.Value = parsed.Port;
            if (parsed.Credentials is { } creds)
            {
                pendingClearSavedCredentials = false;
                username.Text = creds.Username;
                password.Text = creds.Password;
            }
            else
            {
                username.Clear();
                password.Clear();
                importedRequiresAuthentication = false;
                if (currentSaved?.Settings.CredentialId is not null)
                    pendingClearSavedCredentials = true;
            }
        }
        finally
        {
            applyingQuickPaste = false;
        }

        UpdateCredentialHint();
        UpdateControls();
        quickPasteHint.ForeColor = Color.FromArgb(24, 106, 59);
        var authSummary = parsed.Credentials is not null ? "credentials filled" : "no credentials";
        quickPasteHint.Text = $"Filled {ProtocolDisplayName(parsed.Protocol)} \u2022 {FormatEndpoint(parsed.Host, parsed.Port)} ({authSummary}).";
    }

    private void UpdateAvailabilityBanner()
    {
        if (isLiveProfile && hasCliProxyOverride)
        {
            availabilityBanner.Text =
                "Standard application proxy \u2014 no OS kill switch (CLI --dev-proxy-url active) \u2022 Saved changes require restarting without --dev-proxy-url.";
            return;
        }
        if (isLiveProfile)
        {
            availabilityBanner.Text = activeStatus switch
            {
                { IsFailClosed: true, ErrorMessage: { } err } =>
                    $"Standard application proxy \u2014 fail-closed (blocked: {err}) \u2022 Changes apply immediately in real time.",
                { IsActiveProxy: true } when !string.IsNullOrWhiteSpace(lastUpstreamError) =>
                    $"{activeStatus.ProxyModeText} \u2022 Upstream error: {lastUpstreamError} \u2022 Changes apply immediately.",
                { IsActiveProxy: true } =>
                    $"{activeStatus.ProxyModeText} \u2022 Changes apply immediately in real time.",
                _ =>
                    "Direct (no proxy) \u2022 Standard application proxy \u2014 no OS kill switch (changes apply immediately in real time)."
            };
            return;
        }

        if (currentSaved is not null && currentSaved.Settings.Protocol != ProxyProtocol.Direct)
        {
            availabilityBanner.Text =
                $"Standard application proxy \u2014 no OS kill switch ({ProtocolDisplayName(currentSaved.Settings.Protocol)} {FormatEndpoint(currentSaved.Settings.Host, currentSaved.Settings.Port)}) \u2022 Applies on next launch.";
        }
        else
        {
            availabilityBanner.Text =
                "Direct (no proxy) \u2022 Proxy modes use Standard application proxy \u2014 no OS kill switch (applies on next launch).";
        }
    }

    private bool HasActiveSavedCredential =>
        !importedConfiguration &&
        !pendingClearSavedCredentials &&
        currentSaved?.Settings.AuthenticationRequired == true &&
        currentSaved.Settings.CredentialId is not null;

    private void UpdateCredentialHint()
    {
        var proxied = protocol.SelectedIndex > 0;
        if (!proxied)
        {
            credentialHint.Text = "";
        }
        else if (importedConfiguration && importedRequiresAuthentication && (username.Text.Length == 0 || password.Text.Length == 0))
        {
            credentialHint.Text = "Imported files exclude credentials \u2014 enter username and password before saving.";
        }
        else if (pendingClearSavedCredentials && username.Text.Length == 0 && password.Text.Length == 0)
        {
            credentialHint.Text = "Saved credentials will be removed when you save.";
        }
        else if (HasActiveSavedCredential && username.Text.Length == 0 && password.Text.Length == 0)
        {
            credentialHint.Text = "Saved DPAPI credentials active \u2014 leave blank to keep, or enter new ones to replace.";
        }
        else
        {
            credentialHint.Text = "";
        }
        clearCredentials.Visible = proxied && HasActiveSavedCredential;
    }

    private void UpdateControls()
    {
        var busy = saving || testing || transferring;
        var proxied = protocol.SelectedIndex > 0;

        quickPaste.Enabled = !busy;
        protocol.Enabled = !busy;
        host.Enabled = port.Enabled = label.Enabled = proxied && !busy;
        username.Enabled = password.Enabled = togglePassword.Enabled = proxied && !busy;
        var canClearSaved = proxied && HasActiveSavedCredential;
        clearCredentials.Visible = canClearSaved;
        clearCredentials.Enabled = !busy && canClearSaved;

        test.Enabled = proxied && !busy &&
            (transportTester is not null || (diagnostics is not null && currentSaved is not null && currentSaved.Settings.Protocol != ProxyProtocol.Direct));
        syncRegion.Enabled = proxied && !busy && geoResolver is not null;
        cancelTest.Visible = testing;
        cancelTest.Enabled = testing;

        export.Enabled = transfer is not null && currentSaved is not null && currentSaved.Settings.Protocol != ProxyProtocol.Direct && !busy;
        import.Enabled = transfer is not null && !busy;
        diagnosticEndpoint.Enabled = !busy;
        save.Enabled = cancel.Enabled = !busy;
        UpdateDefaultProfileHint();
    }

    private bool IsDefaultProfile => string.Equals(profile.Slug, "default", StringComparison.OrdinalIgnoreCase);

    private void UpdateDefaultProfileHint()
    {
        var hasProxyConfiguredOrSelected = protocol.SelectedIndex > 0 ||
            (currentSaved is not null && currentSaved.Settings.Protocol != ProxyProtocol.Direct);
        defaultProfileHint.Text = IsDefaultProfile && hasProxyConfiguredOrSelected
            ? "Tip: Using a proxy on 'default' shares existing cookies and storage \u2014 use a dedicated or cloned fresh profile for clean cookie isolation."
            : "";
    }

    private (ProxyDraft Draft, ProxyCredentials? Replacement) BuildDraftFromEditor()
    {
        var selected = (ProxyProtocol)protocol.SelectedIndex;
        if (selected == ProxyProtocol.Direct)
            return (new ProxyDraft(ProxyProtocol.Direct, "", 0, false, null, "", false), null);

        var enteredUser = username.Text;
        var enteredPass = password.Text;
        var hasEnteredAnyAuth = enteredUser.Length > 0 || enteredPass.Length > 0;

        ProxyCredentials? replacement = null;
        Guid? credential = null;
        bool authRequired;

        if (hasEnteredAnyAuth)
        {
            if (enteredUser.Length == 0 || enteredPass.Length == 0)
                throw new ArgumentException("Enter both username and password for proxy authentication.");
            replacement = new ProxyCredentials(enteredUser, enteredPass);
            ProxyValidation.ValidateCredentialsForProtocol(selected, replacement);
            authRequired = true;
        }
        else if (importedConfiguration)
        {
            if (importedRequiresAuthentication)
                throw new ArgumentException("Enter new credentials for the imported proxy configuration.");
            authRequired = false;
        }
        else if (HasActiveSavedCredential && currentSaved?.Settings.CredentialId is Guid savedCredentialId)
        {
            authRequired = true;
            credential = savedCredentialId;
        }
        else
        {
            authRequired = false;
        }

        var draft = new ProxyDraft(
            selected,
            host.Text.Trim(),
            decimal.ToInt32(port.Value),
            authRequired,
            credential,
            label.Text.Trim(),
            true);
        ProxyValidation.Validate(replacement is null ? draft : draft with { CredentialId = Guid.NewGuid() });
        return (draft, replacement);
    }

    private async Task SaveSettingsAsync()
    {
        if (saving || testing || transferring) return;
        try
        {
            var (draft, replacement) = BuildDraftFromEditor();
            var selected = draft.Protocol;
            string prompt;
            if (selected == ProxyProtocol.Direct)
            {
                prompt = isLiveProfile && !hasCliProxyOverride
                    ? "Switch this profile to direct browser-default networking immediately for all new connections? Any saved proxy credential for this profile will be removed. Continue?"
                    : "Remove the saved proxy and use direct browser-default networking? Any saved proxy credential for this profile will be removed. Continue?";
            }
            else if (isLiveProfile && hasCliProxyOverride)
            {
                prompt = "Save this proxy configuration for future launches? The active --dev-proxy-url CLI override remains in effect until this profile is restarted without --dev-proxy-url. Continue?";
            }
            else if (isLiveProfile)
            {
                prompt = $"Apply {ProtocolDisplayName(selected)} proxy {FormatEndpoint(draft.Host, draft.Port)} immediately in Standard application proxy \u2014 no OS kill switch mode? New connections will route through this proxy without OS-level containment. Continue?";
            }
            else
            {
                prompt = $"Save {ProtocolDisplayName(selected)} proxy {FormatEndpoint(draft.Host, draft.Port)} in Standard application proxy \u2014 no OS kill switch mode? When launched, this profile will route browser traffic through this proxy without OS-level containment. Continue?";
            }
            if (importedConfiguration && currentSaved?.Settings.CredentialId is not null)
                prompt += " Saving imported settings may replace or remove the current protected credential.";
            if ((selected != ProxyProtocol.Direct || (currentSaved is not null && currentSaved.Settings.Protocol != ProxyProtocol.Direct)) && !confirm(prompt))
                return;

            saving = true;
            SetBusy(true);
            feedback.Text = "Saving proxy settings\u2026";
            var expectedRevision = currentSaved?.Revision ?? 0;
            var result = await Task.Run(() => editor.Save(profile, draft, expectedRevision, replacement));
            if (IsDisposed) return;

            currentSaved = result.Configuration;
            importedConfiguration = false;
            importedRequiresAuthentication = false;
            pendingClearSavedCredentials = false;
            password.Clear();
            username.Clear();
            ClearQuickPasteSilently();
            UpdateCredentialHint();

            if (onSavedLiveAsync is not null)
            {
                var liveResult = await onSavedLiveAsync(result.Configuration);
                if (IsDisposed) return;
                activeStatus = liveResult;
                UpdateAvailabilityBanner();
                if (liveResult.IsFailClosed)
                {
                    feedback.Text = "Saved proxy settings, but real-time activation failed (fail-closed \u2014 traffic blocked): " +
                        (liveResult.ErrorMessage ?? "Proxy unavailable.") + " Check the host, port, or credentials and save again.";
                    return;
                }
            }

            UpdateAvailabilityBanner();
            SavedMessage = result.CleanupWarning ?? (selected == ProxyProtocol.Direct
                ? (isLiveProfile && !hasCliProxyOverride
                    ? "Switched to browser-default networking immediately."
                    : "Saved browser-default networking.")
                : (isLiveProfile && hasCliProxyOverride
                    ? "Saved proxy settings for future launches (CLI --dev-proxy-url override remains active for this session)."
                    : isLiveProfile
                        ? $"Applied {activeStatus?.ProxyModeText ?? "Standard application proxy \u2014 no OS kill switch"} immediately."
                        : $"Saved Standard application proxy \u2014 no OS kill switch ({ProtocolDisplayName(selected)} {FormatEndpoint(draft.Host, draft.Port)})."));
            DialogResult = DialogResult.OK;
            saving = false;
            Close();
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!IsDisposed) feedback.Text = "Could not save proxy settings: " + ex.Message;
        }
        finally
        {
            saving = false;
            if (!IsDisposed) SetBusy(false);
        }
    }

    private (ProxyDraft Draft, ProxyCredentials? Credentials) BuildEnteredProbeDraftAndCredentials(ProxyProtocol selected)
    {
        var enteredHost = host.Text.Trim();
        var enteredPort = decimal.ToInt32(port.Value);
        var enteredLabel = label.Text.Trim();
        var hasEnteredAnyAuth = username.Text.Length > 0 || password.Text.Length > 0;
        ProxyCredentials? probeCredentials = null;
        ProxyDraft probeDraft;

        if (hasEnteredAnyAuth)
        {
            if (username.Text.Length == 0 || password.Text.Length == 0)
                throw new ArgumentException("Enter both username and password to test proxy authentication.");
            probeCredentials = new ProxyCredentials(username.Text, password.Text);
            ProxyValidation.ValidateCredentialsForProtocol(selected, probeCredentials);
            probeDraft = new ProxyDraft(selected, enteredHost, enteredPort, true, Guid.NewGuid(), enteredLabel, true);
        }
        else if (importedConfiguration && importedRequiresAuthentication)
        {
            throw new ArgumentException("Enter new credentials for the imported proxy configuration before testing.");
        }
        else if (HasActiveSavedCredential && currentSaved?.Settings.CredentialId is Guid savedId)
        {
            if (currentSaved.Settings.Protocol != selected || currentSaved.Settings.Port != enteredPort ||
                !string.Equals(currentSaved.Settings.Host, enteredHost, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Enter credentials for the changed proxy endpoint, or click Clear saved credentials.");
            }
            if (credentialVault is null)
                throw new IOException("Saved proxy credentials cannot be loaded in this context; enter username and password to test.");
            probeCredentials = credentialVault.Read(profile.Id, savedId);
            ProxyValidation.ValidateCredentialsForProtocol(selected, probeCredentials);
            probeDraft = currentSaved.Settings;
        }
        else
        {
            probeDraft = new ProxyDraft(selected, enteredHost, enteredPort, false, null, enteredLabel, true);
        }

        ProxyValidation.Validate(probeDraft);
        return (probeDraft, probeCredentials);
    }

    private async Task SyncRegionFromEnteredProxyAsync()
    {
        if (testing || saving || transferring || geoResolver is null) return;
        try
        {
            var selected = (ProxyProtocol)protocol.SelectedIndex;
            if (selected == ProxyProtocol.Direct)
            {
                testResult.Text = "Select HTTP, HTTPS, or SOCKS5h to sync region from a proxy.";
                return;
            }

            var (probeDraft, probeCredentials) = BuildEnteredProbeDraftAndCredentials(selected);
            var endpointText = diagnosticEndpoint.Text;
            var customGeoEndpoint = string.IsNullOrWhiteSpace(endpointText) ? null : endpointText;
            if (customGeoEndpoint is not null)
                _ = ProxyTransportTester.ValidateEndpoint(customGeoEndpoint);

            using var cancellation = new CancellationTokenSource();
            testCancellation = cancellation;
            testing = true;
            SetBusy(true);
            testResult.Text = $"Syncing region via {ProtocolDisplayName(selected)} {FormatEndpoint(probeDraft.Host, probeDraft.Port)}\u2026";

            var geoResult = await Task.Run(() => geoResolver.ResolveGeoAsync(probeDraft, probeCredentials, customGeoEndpoint, cancellation.Token));
            if (IsDisposed) return;

            if (geoResult.Outcome == ProxyTransportOutcome.Connected && geoResult.RegionalSettings is { } synced)
            {
                onRegionalSettingsSynced?.Invoke(synced);
                SyncedRegionalSettings = synced;
                var coordsNote = synced.QaLatitude is double lat && synced.QaLongitude is double lon
                    ? string.Create(
                        System.Globalization.CultureInfo.InvariantCulture,
                        $" \u2022 {lat:0.####}, {lon:0.####} (\u00b1{synced.QaAccuracyMeters ?? QaRegionalSettings.DefaultSyncedAccuracyMeters:0}m)")
                    : "";
                var ipNote = geoResult.ReportedIp is { Length: > 0 } ip ? $" (IP {ip})" : "";
                testResult.Text = $"Synced region: {synced.QaTimezoneId} \u2022 {synced.QaLocale} \u2022 {synced.QaAcceptLanguage}{coordsNote}{ipNote}";
            }
            else
            {
                testResult.Text = FormatFriendlyTestResult(new ProxyTransportResult(
                    geoResult.Protocol,
                    geoResult.Outcome,
                    geoResult.TestedUtc,
                    geoResult.Elapsed,
                    geoResult.ReportedIp,
                    geoResult.Detail));
            }
        }
        catch (OperationCanceledException) { if (!IsDisposed) testResult.Text = "Region sync canceled."; }
        catch (ArgumentException ex) { if (!IsDisposed) testResult.Text = ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!IsDisposed) testResult.Text = "Region sync failed (" + ex.Message.TrimEnd('.') + ")";
        }
        finally
        {
            testing = false;
            testCancellation = null;
            if (!IsDisposed) SetBusy(false);
        }
    }

    private async Task TestEnteredProxyAsync()
    {
        if (testing || saving || transferring) return;
        try
        {
            var selected = (ProxyProtocol)protocol.SelectedIndex;
            if (selected == ProxyProtocol.Direct)
            {
                testResult.Text = "Select HTTP, HTTPS, or SOCKS5h to test a proxy endpoint.";
                return;
            }

            var endpointText = diagnosticEndpoint.Text;
            if (transportTester is null)
            {
                if (diagnostics is null || currentSaved is null) return;
                _ = ProxyTransportTester.ValidateEndpoint(endpointText);
                using var legacyCts = new CancellationTokenSource();
                testCancellation = legacyCts;
                testing = true;
                SetBusy(true);
                testResult.Text = "Testing connection\u2026";
                var legacyResult = await Task.Run(() => diagnostics.TestAsync(profile, currentSaved, endpointText, legacyCts.Token));
                if (IsDisposed) return;
                testResult.Text = FormatFriendlyTestResult(legacyResult);
                return;
            }

            var (testDraft, testCredentials) = BuildEnteredProbeDraftAndCredentials(selected);
            var enteredHost = testDraft.Host;
            var enteredPort = testDraft.Port;
            var hasDiagnosticUrl = !string.IsNullOrWhiteSpace(endpointText);
            if (hasDiagnosticUrl)
                _ = ProxyTransportTester.ValidateEndpoint(endpointText);

            using var cancellation = new CancellationTokenSource();
            testCancellation = cancellation;
            testing = true;
            SetBusy(true);
            testResult.Text = $"Testing {ProtocolDisplayName(selected)} {FormatEndpoint(enteredHost, enteredPort)}\u2026";

            ProxyTransportResult result;
            if (hasDiagnosticUrl)
            {
                result = await Task.Run(() => transportTester.TestAsync(testDraft, testCredentials, endpointText, cancellation.Token));
            }
            else if (transportTester is ProxyTransportTester directTester)
            {
                result = await Task.Run(() => directTester.TestProxyHandshakeAsync(testDraft, testCredentials, cancellation.Token));
            }
            else
            {
                throw new ArgumentException("Enter an HTTPS diagnostic URL (or loopback HTTP URL) to run this transport test.");
            }

            if (IsDisposed) return;
            testResult.Text = FormatFriendlyTestResult(result);
        }
        catch (OperationCanceledException) { if (!IsDisposed) testResult.Text = "Test canceled."; }
        catch (ArgumentException ex) { if (!IsDisposed) testResult.Text = ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!IsDisposed) testResult.Text = "Connection failed (" + ex.Message.TrimEnd('.') + ")";
        }
        finally
        {
            testing = false;
            testCancellation = null;
            if (!IsDisposed) SetBusy(false);
        }
    }

    private static string FormatFriendlyTestResult(ProxyTransportResult result)
    {
        var proto = ProtocolDisplayName(result.Protocol);
        var detail = result.Detail.Trim().TrimEnd('.');
        var elapsed = $"{result.Elapsed.TotalMilliseconds:0} ms";

        return result.Outcome switch
        {
            ProxyTransportOutcome.Connected =>
                result.ReportedIp is { Length: > 0 } ip
                    ? $"Connected ({SummarizeConnectedDetail(proto, detail)} \u2022 IP {ip}, {elapsed})"
                    : $"Connected ({SummarizeConnectedDetail(proto, detail)}, {elapsed})",
            ProxyTransportOutcome.AuthenticationFailed =>
                $"Rejected by proxy ({detail})",
            ProxyTransportOutcome.NameResolutionFailed =>
                $"Could not resolve proxy host ({detail})",
            ProxyTransportOutcome.TimedOut =>
                $"Timed out ({proto}, {elapsed})",
            ProxyTransportOutcome.TlsFailed =>
                $"TLS error ({detail})",
            _ =>
                $"Connection failed ({detail})"
        };
    }

    private static string SummarizeConnectedDetail(string proto, string detail)
    {
        if (detail.Contains("200 OK", StringComparison.Ordinal) || detail.Contains("0x00", StringComparison.Ordinal))
            return detail;
        return proto;
    }

    private static string ProtocolDisplayName(ProxyProtocol value) => value switch
    {
        ProxyProtocol.Http => "HTTP",
        ProxyProtocol.Https => "HTTPS",
        ProxyProtocol.Socks5 => "SOCKS5h",
        _ => "Direct"
    };

    private static string FormatEndpoint(string endpointHost, int endpointPort) =>
        endpointHost.Contains(':') ? $"[{endpointHost}]:{endpointPort}" : $"{endpointHost}:{endpointPort}";

    private string? ChooseExportPath()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Export saved proxy to a new file",
            Filter = "Aegis proxy configuration (*.json)|*.json",
            FileName = "aegis-proxy.json",
            OverwritePrompt = false
        };
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
    }

    private string? ChooseImportPath()
    {
        using var dialog = new OpenFileDialog { Title = "Preview proxy configuration", Filter = "Aegis proxy configuration (*.json)|*.json" };
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
    }

    private async Task ExportSaved()
    {
        if (saving || testing || transferring || transfer is null || currentSaved is null) return;
        var path = chooseExportPath(); if (path is null) return;
        try
        {
            transferring = true; SetBusy(true); feedback.Text = "Exporting saved proxy\u2026";
            await Task.Run(() => transfer.Export(path, profile, currentSaved));
            if (!IsDisposed) feedback.Text = "Saved proxy exported without credentials. Existing files were not replaced.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { if (!IsDisposed) feedback.Text = "Could not export saved proxy: " + ex.Message; }
        finally { transferring = false; if (!IsDisposed) SetBusy(false); }
    }

    private async Task ImportConfiguration()
    {
        if (saving || testing || transferring || transfer is null) return;
        var path = chooseImportPath(); if (path is null) return;
        try
        {
            transferring = true; SetBusy(true); feedback.Text = "Validating proxy configuration\u2026";
            var preview = await Task.Run(() => transfer.Preview(path));
            if (IsDisposed) return;
            var auth = preview.AuthenticationRequired ? "Authentication is required; enter new credentials before saving." : "No credentials are included.";
            var endpoint = FormatEndpoint(preview.Host, preview.Port);
            if (!confirm($"Load {ProtocolDisplayName(preview.Protocol)} proxy {endpoint} into this editor? {auth} " +
                "Nothing is saved yet. The checksum does not prove who created the file."))
            { feedback.Text = "Proxy import canceled; no settings changed."; return; }

            applyingQuickPaste = true;
            try
            {
                quickPaste.Clear();
                quickPasteHint.Text = "";
                protocol.SelectedIndex = (int)preview.Protocol;
                host.Text = preview.Host;
                port.Value = preview.Port;
                label.Text = preview.Label;
                username.Clear();
                password.Clear();
            }
            finally
            {
                applyingQuickPaste = false;
            }

            importedConfiguration = true;
            importedRequiresAuthentication = preview.AuthenticationRequired;
            pendingClearSavedCredentials = false;
            UpdateCredentialHint();
            feedback.Text = "Imported values loaded for review. Save to apply them; no profile settings changed yet.";
            UpdateControls();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { if (!IsDisposed) feedback.Text = "Could not import proxy: " + ex.Message; }
        finally { transferring = false; if (!IsDisposed) SetBusy(false); }
    }

    private void SetBusy(bool busy) => UpdateControls();
}
