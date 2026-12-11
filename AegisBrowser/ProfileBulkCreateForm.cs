using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using AegisBrowser.Core;

namespace AegisBrowser;

/// <summary>Creates a numbered batch of profiles with live collision preview, shared Web compatibility / Regional QA defaults, and optional 1-to-1 DPAPI proxies.</summary>
internal sealed class ProfileBulkCreateForm : Form
{
    private readonly ProfileBulkCreateService service;
    private readonly Func<string, bool> confirm;

    private readonly Panel bodyPanel = new()
    {
        Name = "BulkCreateBodyPanel",
        Dock = DockStyle.Fill,
        Padding = new Padding(16, 12, 16, 6)
    };
    private readonly Panel footerPanel = new()
    {
        Name = "BulkCreateFooterPanel",
        Dock = DockStyle.Bottom,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Padding = new Padding(16, 10, 16, 12)
    };

    private readonly Label summaryBanner = new()
    {
        Name = "BulkCreateSummaryBanner",
        AccessibleName = "Bulk create preview summary",
        Dock = DockStyle.Fill,
        AutoSize = true,
        BackColor = SystemColors.ControlLight,
        Padding = new Padding(10, 6, 10, 6),
        Margin = new Padding(0, 0, 0, 8)
    };

    private readonly TextBox slugPrefix = new()
    {
        Name = "BulkSlugPrefix",
        AccessibleName = "Slug prefix",
        Text = "rs-",
        MaxLength = 39,
        Dock = DockStyle.Fill,
        PlaceholderText = "e.g. rs-"
    };
    private readonly NumericUpDown startNumber = new()
    {
        Name = "BulkStartNumber",
        AccessibleName = "Start number",
        Minimum = 0,
        Maximum = ProfileBulkCreateService.MaxStartNumber,
        Value = 1,
        Dock = DockStyle.Fill,
        MinimumSize = new Size(105, 0)
    };
    private readonly NumericUpDown profileCount = new()
    {
        Name = "BulkProfileCount",
        AccessibleName = "Profile count",
        Minimum = ProfileBulkCreateService.MinCount,
        Maximum = ProfileBulkCreateService.MaxCount,
        Value = 10,
        Dock = DockStyle.Fill,
        MinimumSize = new Size(105, 0)
    };
    private readonly TextBox displayNamePrefix = new()
    {
        Name = "BulkDisplayNamePrefix",
        AccessibleName = "Display name prefix",
        MaxLength = 110,
        Dock = DockStyle.Fill,
        PlaceholderText = "Optional (e.g. RS  -> RS 1, RS 2; blank uses slug)"
    };
    private readonly CheckBox webCompatibility = new()
    {
        Name = "BulkWebCompatibility",
        Text = "Web compatibility",
        AccessibleName = "Enable Web compatibility preset for created profiles",
        AutoSize = true,
        Anchor = AnchorStyles.Left,
        Margin = new Padding(14, 6, 0, 4)
    };
    private readonly CheckBox uniqueDeviceProfiles = new()
    {
        Name = "BulkUniqueDeviceProfiles",
        Text = "Generate unique device profiles",
        AccessibleName = "Generate unique device profiles",
        Checked = true,
        AutoSize = true,
        Anchor = AnchorStyles.Left,
        Margin = new Padding(14, 6, 0, 4)
    };

    // Collapsible Regional QA defaults section (collapsed by default).
    private readonly Button qaToggle = new()
    {
        Name = "ToggleBulkRegionalQa",
        Text = "Regional QA defaults \u25b8",
        AccessibleName = "Toggle Regional QA defaults",
        FlatStyle = FlatStyle.Flat,
        AutoSize = true,
        Anchor = AnchorStyles.Left,
        Margin = new Padding(0, 2, 0, 2),
        Padding = new Padding(2, 2, 6, 2)
    };
    private readonly TableLayoutPanel qaPanel = new()
    {
        Name = "BulkRegionalQaPanel",
        AccessibleName = "Regional QA defaults",
        Dock = DockStyle.Fill,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        ColumnCount = 4,
        RowCount = 3,
        Visible = false,
        BackColor = SystemColors.ControlLight,
        Padding = new Padding(10, 8, 10, 8),
        Margin = new Padding(0, 2, 0, 6)
    };
    private readonly TextBox qaTimezone = new()
    {
        Name = "BulkQaTimezoneId",
        AccessibleName = "QA time zone",
        Dock = DockStyle.Fill,
        MaxLength = 128,
        PlaceholderText = "e.g. America/New_York"
    };
    private readonly TextBox qaLocale = new()
    {
        Name = "BulkQaLocale",
        AccessibleName = "QA locale",
        Dock = DockStyle.Fill,
        MaxLength = 85,
        PlaceholderText = "e.g. en-US"
    };
    private readonly TextBox qaAcceptLanguage = new()
    {
        Name = "BulkQaAcceptLanguage",
        AccessibleName = "QA Accept-Language",
        Dock = DockStyle.Fill,
        MaxLength = 512,
        PlaceholderText = "e.g. en-US,en;q=0.9"
    };
    private readonly TextBox qaLatitude = new()
    {
        Name = "BulkQaLatitude",
        AccessibleName = "QA latitude",
        Dock = DockStyle.Fill,
        MaxLength = 32,
        PlaceholderText = "e.g. 40.7128"
    };
    private readonly TextBox qaLongitude = new()
    {
        Name = "BulkQaLongitude",
        AccessibleName = "QA longitude",
        Dock = DockStyle.Fill,
        MaxLength = 32,
        PlaceholderText = "e.g. -74.0060"
    };

    // Optional 1-to-1 proxy paste.
    private readonly TextBox proxyList = new()
    {
        Name = "BulkCreateProxyList",
        AccessibleName = "Optional 1-to-1 proxy list",
        Dock = DockStyle.Fill,
        Multiline = true,
        AcceptsReturn = true,
        ScrollBars = ScrollBars.Vertical,
        MinimumSize = new Size(0, 74),
        PlaceholderText = "Optional \u2014 one proxy per new profile: host:port, host:port:user:pass, user:pass@host:port, or socks5h://..."
    };
    private readonly Label proxyStatus = new()
    {
        Name = "BulkCreateProxyStatus",
        AccessibleName = "Optional 1-to-1 proxy status",
        Dock = DockStyle.Fill,
        AutoSize = true,
        ForeColor = SystemColors.ControlDarkDark,
        Margin = new Padding(0, 2, 0, 6)
    };

    // Live generated profiles preview table.
    private readonly DataGridView previewGrid = new()
    {
        Name = "BulkCreatePreviewGrid",
        AccessibleName = "Generated profiles preview",
        Dock = DockStyle.Fill,
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        RowHeadersVisible = false,
        MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        BackgroundColor = SystemColors.Window,
        BorderStyle = BorderStyle.FixedSingle,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        MinimumSize = new Size(0, 140)
    };

    private readonly ProgressBar progress = new()
    {
        Name = "BulkCreateProgress",
        AccessibleName = "Bulk create progress",
        Dock = DockStyle.Fill,
        Height = 14,
        Visible = false,
        Margin = new Padding(0, 4, 0, 2)
    };
    private readonly Label feedback = new()
    {
        Name = "BulkCreateFeedback",
        AccessibleName = "Bulk create messages",
        Dock = DockStyle.Fill,
        AutoSize = true,
        Visible = false,
        Margin = new Padding(0, 4, 0, 2)
    };

    private readonly Button createButton = new()
    {
        Name = "StartBulkCreate",
        Text = "Create profiles",
        AccessibleName = "Create bulk profiles",
        AutoSize = true,
        Padding = new Padding(10, 2, 10, 2),
        Margin = new Padding(0, 0, 8, 0)
    };
    private readonly Button cancelOperationButton = new()
    {
        Name = "CancelBulkCreateOperation",
        Text = "Stop remaining",
        AccessibleName = "Stop remaining profile creations",
        AutoSize = true,
        Visible = false,
        Enabled = false,
        Margin = new Padding(0, 0, 8, 0)
    };
    private readonly Button closeButton = new()
    {
        Name = "CancelBulkCreate",
        Text = "Cancel",
        AccessibleName = "Close bulk create dialog",
        AutoSize = true,
        DialogResult = DialogResult.Cancel,
        Padding = new Padding(8, 2, 8, 2),
        Margin = Padding.Empty
    };

    private CancellationTokenSource? operation;
    private bool qaExpanded;

    public ProfileBulkCreateSummary? ResultSummary { get; private set; }
    public IReadOnlyList<ProfileDefinition> CreatedProfiles => ResultSummary?.CreatedProfiles ?? [];

    public ProfileBulkCreateForm(
        ProfileBulkCreateService service,
        Func<string, bool>? confirm = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        this.service = service;
        this.confirm = confirm ?? (message => MessageBox.Show(this, message, "Bulk create profiles", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes);

        Text = "Bulk create profiles";
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(860, 620);
        MinimumSize = new Size(730, 520);

        SuspendLayout();

        static Label FieldLabel(string text, string name, Padding? margin = null) => new()
        {
            Name = name,
            Text = text,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = margin ?? new Padding(0, 7, 12, 5)
        };

        // Top fields grid (Slug prefix / Start / Count + Display name prefix / Web compatibility).
        var namingTable = new TableLayoutPanel
        {
            Name = "BulkCreateNamingTable",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, 4)
        };
        namingTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        namingTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        namingTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        namingTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var slugCountRow = new TableLayoutPanel
        {
            Name = "BulkCreateSlugCountRow",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 5,
            RowCount = 1,
            Margin = new Padding(0, 2, 0, 3)
        };
        slugCountRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        slugCountRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        slugCountRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        slugCountRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        slugCountRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        slugCountRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        slugPrefix.Margin = Padding.Empty;
        startNumber.Margin = Padding.Empty;
        profileCount.Margin = Padding.Empty;
        slugCountRow.Controls.Add(slugPrefix, 0, 0);
        slugCountRow.Controls.Add(FieldLabel("Start number", "BulkStartNumberLabel", new Padding(14, 6, 8, 4)), 1, 0);
        slugCountRow.Controls.Add(startNumber, 2, 0);
        slugCountRow.Controls.Add(FieldLabel("Count", "BulkProfileCountLabel", new Padding(14, 6, 8, 4)), 3, 0);
        slugCountRow.Controls.Add(profileCount, 4, 0);

        namingTable.Controls.Add(FieldLabel("Slug prefix", "BulkSlugPrefixLabel"), 0, 0);
        namingTable.Controls.Add(slugCountRow, 1, 0);

        var displayCompatRow = new TableLayoutPanel
        {
            Name = "BulkCreateDisplayCompatRow",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0, 3, 0, 2)
        };
        displayCompatRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        displayCompatRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        displayCompatRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        displayCompatRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        displayNamePrefix.Margin = Padding.Empty;
        displayCompatRow.Controls.Add(displayNamePrefix, 0, 0);
        displayCompatRow.Controls.Add(webCompatibility, 1, 0);
        displayCompatRow.Controls.Add(uniqueDeviceProfiles, 2, 0);

        namingTable.Controls.Add(FieldLabel("Display name prefix", "BulkDisplayNamePrefixLabel"), 0, 1);
        namingTable.Controls.Add(displayCompatRow, 1, 1);

        // Collapsible Regional QA defaults panel.
        qaToggle.FlatAppearance.BorderSize = 0;
        BuildRegionalQaPanel();

        // Optional 1-to-1 proxy header + input.
        var proxyHeader = new Label
        {
            Name = "BulkCreateProxyCaption",
            Text = "Optional 1-to-1 proxies (Line 1 \u2192 1st new profile, DPAPI-encrypted per profile):",
            AutoSize = true,
            Margin = new Padding(0, 4, 0, 3)
        };

        // Preview grid columns.
        previewGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "RowIndex", HeaderText = "#", FillWeight = 7 });
        previewGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Slug", HeaderText = "Slug", FillWeight = 20 });
        previewGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "DisplayName", HeaderText = "Display name", FillWeight = 22 });
        previewGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "Profile status", FillWeight = 23 });
        previewGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Proxy", HeaderText = "1-to-1 Proxy", FillWeight = 28 });

        var rootLayout = new TableLayoutPanel
        {
            Name = "BulkCreateRootLayout",
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 10
        };
        rootLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 0: summary banner
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 1: naming table
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 2: Regional QA toggle
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 3: Regional QA collapsible panel
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 4: proxy caption
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 80F));// 5: multiline proxy input
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 6: proxy count/validation status
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));// 7: live preview DataGridView
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 8: progress bar
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 9: feedback label

        rootLayout.Controls.Add(summaryBanner, 0, 0);
        rootLayout.Controls.Add(namingTable, 0, 1);
        rootLayout.Controls.Add(qaToggle, 0, 2);
        rootLayout.Controls.Add(qaPanel, 0, 3);
        rootLayout.Controls.Add(proxyHeader, 0, 4);
        rootLayout.Controls.Add(proxyList, 0, 5);
        rootLayout.Controls.Add(proxyStatus, 0, 6);
        rootLayout.Controls.Add(previewGrid, 0, 7);
        rootLayout.Controls.Add(progress, 0, 8);
        rootLayout.Controls.Add(feedback, 0, 9);
        bodyPanel.Controls.Add(rootLayout);

        // Pinned footer with Stop remaining on left and Create profiles / Cancel on right.
        var footerLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty
        };
        footerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        footerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footerLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var leftActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            Margin = Padding.Empty
        };
        leftActions.Controls.Add(cancelOperationButton);

        var rightActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = Padding.Empty
        };
        rightActions.Controls.AddRange([closeButton, createButton]);

        footerLayout.Controls.Add(leftActions, 0, 0);
        footerLayout.Controls.Add(rightActions, 1, 0);
        footerPanel.Controls.Add(footerLayout);
        footerPanel.Paint += (_, e) =>
        {
            using var pen = new Pen(SystemColors.ControlLight);
            e.Graphics.DrawLine(pen, 0, 0, footerPanel.Width, 0);
        };

        // Add Fill body before Bottom footer so DockStyle.Bottom reserves space first without overlapping content.
        Controls.Add(bodyPanel);
        Controls.Add(footerPanel);

        CancelButton = closeButton;

        feedback.TextChanged += (_, _) => feedback.Visible = feedback.Text.Length > 0;

        slugPrefix.TextChanged += (_, _) => RefreshLivePreview();
        startNumber.ValueChanged += (_, _) => RefreshLivePreview();
        profileCount.ValueChanged += (_, _) => RefreshLivePreview();
        displayNamePrefix.TextChanged += (_, _) => RefreshLivePreview();
        webCompatibility.CheckedChanged += (_, _) => RefreshLivePreview();
        uniqueDeviceProfiles.CheckedChanged += (_, _) => RefreshLivePreview();
        qaTimezone.TextChanged += (_, _) => RefreshLivePreview();
        qaLocale.TextChanged += (_, _) => RefreshLivePreview();
        qaAcceptLanguage.TextChanged += (_, _) => RefreshLivePreview();
        qaLatitude.TextChanged += (_, _) => RefreshLivePreview();
        qaLongitude.TextChanged += (_, _) => RefreshLivePreview();
        proxyList.TextChanged += (_, _) => RefreshLivePreview();

        qaToggle.Click += (_, _) =>
        {
            qaExpanded = !qaExpanded;
            qaPanel.Visible = qaExpanded;
            qaToggle.Text = qaExpanded ? "Regional QA defaults \u25be" : "Regional QA defaults \u25b8";
        };

        createButton.Click += async (_, _) => await CreateProfilesAsync();
        cancelOperationButton.Click += (_, _) => { operation?.Cancel(); cancelOperationButton.Enabled = false; };
        closeButton.Click += (_, _) => Close();
        FormClosing += (_, e) =>
        {
            if (operation is not null)
            {
                operation.Cancel();
                e.Cancel = true;
            }
        };

        RefreshLivePreview();
        ResumeLayout(true);
    }

    private void BuildRegionalQaPanel()
    {
        qaPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        qaPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
        qaPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        qaPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
        for (var i = 0; i < 3; i++)
            qaPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        static Label QaLabel(string text, string name, bool secondColumn = false) => new()
        {
            Name = name,
            Text = text,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = secondColumn ? new Padding(14, 6, 10, 4) : new Padding(0, 6, 10, 4)
        };

        qaTimezone.Margin = new Padding(0, 2, 0, 2);
        qaLocale.Margin = new Padding(0, 2, 0, 2);
        qaAcceptLanguage.Margin = new Padding(0, 2, 0, 2);
        qaLatitude.Margin = new Padding(0, 2, 0, 2);
        qaLongitude.Margin = new Padding(0, 2, 0, 2);

        qaPanel.Controls.Add(QaLabel("QA time zone", "BulkQaTimezoneLabel"), 0, 0);
        qaPanel.Controls.Add(qaTimezone, 1, 0);
        qaPanel.Controls.Add(QaLabel("QA locale", "BulkQaLocaleLabel", secondColumn: true), 2, 0);
        qaPanel.Controls.Add(qaLocale, 3, 0);

        qaPanel.Controls.Add(QaLabel("QA Accept-Language", "BulkQaAcceptLanguageLabel"), 0, 1);
        qaPanel.Controls.Add(qaAcceptLanguage, 1, 1);
        qaPanel.SetColumnSpan(qaAcceptLanguage, 3);

        qaPanel.Controls.Add(QaLabel("QA latitude", "BulkQaLatitudeLabel"), 0, 2);
        qaPanel.Controls.Add(qaLatitude, 1, 2);
        qaPanel.Controls.Add(QaLabel("QA longitude", "BulkQaLongitudeLabel", secondColumn: true), 2, 2);
        qaPanel.Controls.Add(qaLongitude, 3, 2);
    }

    private (ProfileBulkCreateRequest Request, string? CoordinateParseError) BuildRequestFromInputs()
    {
        static string? Optional(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        string? coordError = null;
        double? ParseCoord(string value, string fieldName)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            if (!double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            {
                coordError ??= $"Enter {fieldName} as a decimal number (e.g. 40.7128).";
                return null;
            }
            return parsed;
        }

        var lat = ParseCoord(qaLatitude.Text, "QA latitude");
        var lon = ParseCoord(qaLongitude.Text, "QA longitude");
        var regional = new QaRegionalSettings
        {
            QaTimezoneId = Optional(qaTimezone.Text),
            QaLocale = Optional(qaLocale.Text),
            QaAcceptLanguage = Optional(qaAcceptLanguage.Text),
            QaLatitude = lat,
            QaLongitude = lon
        };

        var request = new ProfileBulkCreateRequest(
            slugPrefix: slugPrefix.Text,
            startNumber: decimal.ToInt32(startNumber.Value),
            count: decimal.ToInt32(profileCount.Value),
            displayNamePrefix: displayNamePrefix.Text,
            webCompatibility: webCompatibility.Checked,
            regionalQa: regional,
            rawProxyList: proxyList.Text,
            generateUniqueDeviceProfiles: uniqueDeviceProfiles.Checked);

        return (request, coordError);
    }

    private void RefreshLivePreview()
    {
        if (operation is not null) return;

        var (request, coordError) = BuildRequestFromInputs();
        var plan = service.BuildPlan(request);
        var effectiveError = coordError ?? plan.ValidationError;

        summaryBanner.ForeColor = effectiveError is not null
            ? Color.FromArgb(164, 38, 44)
            : SystemColors.WindowText;
        summaryBanner.Text = effectiveError is not null
            ? $"Validation issue: {effectiveError}"
            : plan.SummaryMessage;

        proxyStatus.ForeColor = plan.InvalidProxyLineCount > 0
            ? Color.FromArgb(164, 38, 44)
            : !plan.HasProxyInput
                ? SystemColors.ControlDarkDark
                : plan.HasProxyCountMismatch
                    ? Color.FromArgb(154, 91, 0)
                    : Color.FromArgb(24, 106, 59);
        proxyStatus.Text = plan.ProxySummaryMessage;

        previewGrid.SuspendLayout();
        try
        {
            previewGrid.Rows.Clear();
            foreach (var row in plan.Rows)
            {
                var idx = previewGrid.Rows.Add(
                    row.Index.ToString(CultureInfo.InvariantCulture),
                    row.Slug,
                    row.DisplayName,
                    row.StatusDisplay,
                    row.ProxyDisplay);
                previewGrid.Rows[idx].Tag = row;
                if (row.AlreadyExists && !SystemInformation.HighContrast)
                    previewGrid.Rows[idx].DefaultCellStyle.ForeColor = SystemColors.GrayText;
            }
        }
        finally
        {
            previewGrid.ResumeLayout();
        }

        createButton.Enabled = effectiveError is null && plan.InvalidProxyLineCount == 0 && plan.Rows.Count > 0;
    }

    private void SetBusy(bool busy)
    {
        slugPrefix.Enabled = startNumber.Enabled = profileCount.Enabled = !busy;
        displayNamePrefix.Enabled = webCompatibility.Enabled = uniqueDeviceProfiles.Enabled = qaToggle.Enabled = !busy;
        qaTimezone.Enabled = qaLocale.Enabled = qaAcceptLanguage.Enabled = qaLatitude.Enabled = qaLongitude.Enabled = !busy;
        proxyList.Enabled = !busy;
        closeButton.Enabled = !busy;
        createButton.Enabled = !busy;
        cancelOperationButton.Visible = busy;
        cancelOperationButton.Enabled = busy;
        progress.Visible = busy;
    }

    private async Task CreateProfilesAsync()
    {
        if (operation is not null) return;

        var (request, coordError) = BuildRequestFromInputs();
        if (coordError is not null)
        {
            feedback.ForeColor = Color.FromArgb(164, 38, 44);
            feedback.Text = coordError;
            return;
        }

        var plan = service.BuildPlan(request);
        if (plan.ValidationError is { } validationErr)
        {
            feedback.ForeColor = Color.FromArgb(164, 38, 44);
            feedback.Text = validationErr;
            return;
        }

        if (plan.InvalidProxyLineCount > 0)
        {
            var bad = plan.ProxyLines.First(l => !l.IsValid);
            feedback.ForeColor = Color.FromArgb(164, 38, 44);
            feedback.Text = $"Proxy line {bad.LineNumber} is invalid: {bad.Error}";
            return;
        }

        if (plan.WillCreateCount == 0)
        {
            feedback.ForeColor = Color.FromArgb(154, 91, 0);
            feedback.Text = $"All {plan.ExistingSkipCount} generated slug(s) already exist \u2014 nothing new to create.";
            return;
        }

        if (plan.HasProxyCountMismatch)
        {
            string mismatchPrompt = plan.ProxyLineCount < plan.WillCreateCount
                ? $"Proxy count mismatch: {plan.ProxyLineCount} proxy line(s) pasted for {plan.WillCreateCount} new profile(s) being created. " +
                  $"Assign proxies to the first {plan.ProxyLineCount} new profile(s) and create the remaining {plan.WillCreateCount - plan.ProxyLineCount} without a proxy? Continue?"
                : $"Proxy count mismatch: {plan.ProxyLineCount} proxy lines pasted for {plan.WillCreateCount} new profile(s) being created. " +
                  $"Assign the first {plan.WillCreateCount} proxy line(s) 1-to-1 and ignore {plan.ProxyLineCount - plan.WillCreateCount} extra line(s)? Continue?";
            if (!confirm(mismatchPrompt))
                return;
        }
        else if (plan.HasProxyInput)
        {
            var proxyConfirm =
                $"Create {plan.WillCreateCount} new profile(s) and assign {plan.ProxyLineCount} proxy line(s) 1-to-1 in Standard application proxy \u2014 no OS kill switch mode? " +
                "Credentials are saved individually per profile via Windows DPAPI. Continue?";
            if (!confirm(proxyConfirm))
                return;
        }

        operation = new CancellationTokenSource();
        var token = operation.Token;
        SetBusy(true);
        feedback.Text = "";
        progress.Maximum = plan.Rows.Count;
        progress.Value = 0;
        var reporter = new Progress<ProfileOperationProgress>(value =>
        {
            if (!IsDisposed) progress.Value = Math.Min(progress.Maximum, value.Completed);
        });

        try
        {
            var summary = await Task.Run(() => service.Execute(request, allowProxyCountMismatch: true, token, reporter));
            if (IsDisposed) return;

            ResultSummary = summary;
            if (summary.FailedCount == 0)
            {
                proxyList.Clear();
                DialogResult = DialogResult.OK;
                operation.Dispose();
                operation = null;
                Close();
                return;
            }

            var bySlug = summary.Results.ToDictionary(r => r.Slug, StringComparer.OrdinalIgnoreCase);
            foreach (DataGridViewRow row in previewGrid.Rows)
            {
                if (row.Tag is ProfileBulkCreatePreviewRow previewRow && bySlug.TryGetValue(previewRow.Slug, out var res))
                    row.Cells["Status"].Value = $"{res.Outcome}: {res.Message}";
            }

            feedback.ForeColor = Color.FromArgb(164, 38, 44);
            feedback.Text = summary.SummaryText;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            if (!IsDisposed)
            {
                feedback.ForeColor = Color.FromArgb(164, 38, 44);
                feedback.Text = "Could not create profiles: " + ex.Message;
            }
        }
        finally
        {
            operation?.Dispose();
            operation = null;
            if (!IsDisposed)
            {
                SetBusy(false);
                RefreshLivePreview();
            }
        }
    }
}
