using System.Drawing;
using System.Windows.Forms;
using AegisBrowser.Core;

namespace AegisBrowser;

/// <summary>Bulk proxy editor supporting both shared proxy assignment and 1-to-1 multi-line assignment with live preview.</summary>
internal sealed class ProxyBulkDraftForm : Form
{
    private readonly ProxyBulkDrafts service;
    private readonly IReadOnlyList<ProfileDefinition> targets;
    private readonly Func<string, bool> confirm;
    private readonly IProxyPresetRepository? presets;

    private readonly Panel bodyPanel = new()
    {
        Name = "BulkProxyBodyPanel",
        Dock = DockStyle.Fill,
        Padding = new Padding(16, 12, 16, 6)
    };
    private readonly Panel footerPanel = new()
    {
        Name = "BulkProxyFooterPanel",
        Dock = DockStyle.Bottom,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Padding = new Padding(16, 10, 16, 12)
    };

    private readonly Label explanation = new()
    {
        Name = "BulkProxyWarning",
        AccessibleName = "Bulk proxy limitations",
        Dock = DockStyle.Fill,
        AutoSize = true,
        BackColor = SystemColors.ControlLight,
        Padding = new Padding(10, 6, 10, 6),
        Margin = new Padding(0, 0, 0, 8)
    };
    private readonly RadioButton assignSingleRadio = new()
    {
        Name = "BulkAssignSingleMode",
        Text = "Assign one proxy to all selected profiles",
        AccessibleName = "Assign one proxy to all selected profiles",
        AutoSize = true,
        Checked = true,
        Margin = new Padding(0, 0, 18, 0)
    };
    private readonly RadioButton assignListRadio = new()
    {
        Name = "BulkAssignListMode",
        Text = "Assign list 1-to-1 (one line per selected profile)",
        AccessibleName = "Assign list 1-to-1, one line per selected profile",
        AutoSize = true,
        Margin = Padding.Empty
    };

    // Single-proxy mode controls.
    private readonly TableLayoutPanel singlePanel = new()
    {
        Name = "BulkSingleModePanel",
        Dock = DockStyle.Fill,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        ColumnCount = 2,
        RowCount = 8,
        Margin = new Padding(0, 4, 0, 6)
    };
    private readonly TextBox quickPaste = new()
    {
        Name = "BulkProxyQuickPaste",
        AccessibleName = "Bulk quick paste proxy",
        Dock = DockStyle.Fill,
        MaxLength = 4608,
        PlaceholderText = "host:port, host:port:user:pass, user:pass@host:port, or socks5h://..."
    };
    private readonly Label quickPasteHint = new()
    {
        Name = "BulkProxyQuickPasteHint",
        AccessibleName = "Bulk quick paste status",
        Dock = DockStyle.Fill,
        AutoSize = true,
        Visible = false,
        Margin = new Padding(0, 0, 0, 4)
    };
    private readonly ComboBox mode = new()
    {
        Name = "BulkProxyMode",
        AccessibleName = "Bulk saved proxy mode",
        DropDownStyle = ComboBoxStyle.DropDownList,
        Dock = DockStyle.Fill
    };
    private readonly TextBox host = new()
    {
        Name = "BulkProxyHost",
        AccessibleName = "Bulk proxy hostname or IP address",
        Dock = DockStyle.Fill,
        MaxLength = 253,
        PlaceholderText = "proxy.example.com or 192.0.2.10"
    };
    private readonly NumericUpDown port = new()
    {
        Name = "BulkProxyPort",
        AccessibleName = "Bulk proxy port",
        Minimum = 1,
        Maximum = 65535,
        Value = 8080,
        Dock = DockStyle.Fill,
        MinimumSize = new Size(105, 0)
    };
    private readonly TextBox username = new()
    {
        Name = "BulkProxyUsername",
        AccessibleName = "Bulk proxy username",
        Dock = DockStyle.Fill,
        MaxLength = 512,
        PlaceholderText = "Optional (saved individually per profile via DPAPI)"
    };
    private readonly TextBox password = new()
    {
        Name = "BulkProxyPassword",
        AccessibleName = "Bulk proxy password",
        Dock = DockStyle.Fill,
        MaxLength = 4096,
        UseSystemPasswordChar = true,
        PlaceholderText = "Optional"
    };
    private readonly Button togglePassword = new()
    {
        Name = "ToggleBulkProxyPassword",
        Text = "Show",
        AccessibleName = "Show bulk proxy password",
        AutoSize = true,
        Margin = new Padding(6, 0, 0, 0)
    };
    private readonly TextBox label = new()
    {
        Name = "BulkProxyLabel",
        AccessibleName = "Bulk proxy label",
        Dock = DockStyle.Fill,
        MaxLength = 120,
        PlaceholderText = "Optional note"
    };
    private readonly Button choosePreset = new()
    {
        Name = "ChooseProxyPreset",
        Text = "Choose preset",
        AccessibleName = "Choose a proxy preset for bulk drafts",
        AutoSize = true,
        Margin = new Padding(6, 0, 0, 0)
    };
    private readonly Label presetStatus = new()
    {
        Name = "BulkProxyPresetStatus",
        AccessibleName = "Proxy preset selection status",
        Dock = DockStyle.Fill,
        AutoSize = true,
        ForeColor = SystemColors.ControlDarkDark,
        Visible = false,
        Margin = new Padding(0, 2, 0, 2)
    };

    // 1-to-1 multi-line list mode controls.
    private readonly TableLayoutPanel listPanel = new()
    {
        Name = "BulkListModePanel",
        Dock = DockStyle.Fill,
        Visible = false,
        ColumnCount = 1,
        RowCount = 3,
        Margin = new Padding(0, 4, 0, 6)
    };
    private readonly TextBox listInput = new()
    {
        Name = "BulkProxyListInput",
        AccessibleName = "1-to-1 proxy lines (one line per selected profile)",
        Dock = DockStyle.Fill,
        Multiline = true,
        AcceptsReturn = true,
        ScrollBars = ScrollBars.Vertical,
        MinimumSize = new Size(0, 96),
        PlaceholderText = "One proxy per line: host:port, host:port:user:pass, user:pass@host:port, or socks5h://..."
    };
    private readonly Label listCountStatus = new()
    {
        Name = "BulkListCountStatus",
        AccessibleName = "1-to-1 line count and validation status",
        Dock = DockStyle.Fill,
        AutoSize = true,
        Margin = new Padding(0, 4, 0, 4)
    };
    private readonly DataGridView previewGrid = new()
    {
        Name = "BulkProxyPreviewGrid",
        AccessibleName = "1-to-1 bulk proxy preview table",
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
        MinimumSize = new Size(0, 120)
    };

    // Shared progress + per-profile execution log + footer actions.
    private readonly ProgressBar progress = new()
    {
        Name = "BulkProxyProgress",
        AccessibleName = "Bulk proxy progress",
        Dock = DockStyle.Fill,
        Height = 14,
        Margin = new Padding(0, 4, 0, 4)
    };
    private readonly TextBox results = new()
    {
        Name = "BulkProxyResults",
        AccessibleName = "Per-profile proxy results",
        Dock = DockStyle.Fill,
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        MinimumSize = new Size(0, 74)
    };
    private readonly Button previewButton = new()
    {
        Name = "PreviewBulkProxy",
        Text = "Refresh preview",
        AccessibleName = "Refresh bulk proxy preview",
        AutoSize = true,
        Margin = new Padding(0, 0, 8, 0)
    };
    private readonly Button applyButton = new()
    {
        Name = "ApplyBulkProxy",
        Text = "Apply",
        AccessibleName = "Apply bulk proxy drafts",
        AutoSize = true,
        Enabled = false,
        Padding = new Padding(10, 2, 10, 2),
        Margin = new Padding(0, 0, 8, 0)
    };
    private readonly Button cancelButton = new()
    {
        Name = "CancelBulkProxy",
        Text = "Cancel remaining",
        AccessibleName = "Cancel remaining bulk proxy changes",
        AutoSize = true,
        Enabled = false,
        Visible = false,
        Margin = new Padding(0, 0, 8, 0)
    };
    private readonly Button closeButton = new()
    {
        Name = "CloseBulkProxy",
        Text = "Cancel",
        AccessibleName = "Close bulk proxy drafts",
        AutoSize = true,
        DialogResult = DialogResult.Cancel,
        Padding = new Padding(8, 2, 8, 2),
        Margin = Padding.Empty
    };

    private IReadOnlyList<ProxyBulkPreview>? previews;
    private CancellationTokenSource? operation;
    private bool applyingQuickPaste;

    public ProxyBulkDraftForm(
        ProxyBulkDrafts service,
        IReadOnlyList<ProfileDefinition> targets,
        Func<string, bool>? confirm = null,
        IProxyPresetRepository? presets = null)
    {
        this.service = service;
        this.targets = targets;
        this.presets = presets;
        this.confirm = confirm ?? (message => MessageBox.Show(this, message, "Bulk proxy settings", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes);

        Text = "Bulk proxy settings \u2014 Standard application proxy";
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(780, 560);
        MinimumSize = new Size(660, 480);

        SuspendLayout();

        explanation.Text =
            $"{targets.Count} profile(s) selected \u2022 Standard application proxy \u2014 no OS kill switch (WFP containment disabled). " +
            "Credentials are encrypted individually per profile via DPAPI; profiles open in other windows are skipped.";

        var modeRadios = new FlowLayoutPanel
        {
            Name = "BulkAssignmentModeSelector",
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 4)
        };
        modeRadios.Controls.AddRange([assignSingleRadio, assignListRadio]);

        BuildSingleModePanel();
        BuildListModePanel();

        var rootTable = new TableLayoutPanel
        {
            Name = "BulkProxyRootLayout",
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6
        };
        rootTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        rootTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 0: banner
        rootTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 1: radio selector
        rootTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 2: single mode panel
        rootTable.RowStyles.Add(new RowStyle(SizeType.Percent, 62F)); // 3: 1-to-1 list panel (expands when visible)
        rootTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 4: progress bar
        rootTable.RowStyles.Add(new RowStyle(SizeType.Percent, 38F)); // 5: results log

        rootTable.Controls.Add(explanation, 0, 0);
        rootTable.Controls.Add(modeRadios, 0, 1);
        rootTable.Controls.Add(singlePanel, 0, 2);
        rootTable.Controls.Add(listPanel, 0, 3);
        rootTable.Controls.Add(progress, 0, 4);
        rootTable.Controls.Add(results, 0, 5);
        bodyPanel.Controls.Add(rootTable);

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
        leftActions.Controls.AddRange([previewButton, cancelButton]);

        var rightActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = Padding.Empty
        };
        rightActions.Controls.AddRange([closeButton, applyButton]);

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

        quickPasteHint.TextChanged += (_, _) => quickPasteHint.Visible = quickPasteHint.Text.Length > 0;
        presetStatus.TextChanged += (_, _) => presetStatus.Visible = presetStatus.Text.Length > 0;

        assignSingleRadio.CheckedChanged += (_, _) => UpdateAssignmentModeVisibility(rootTable);
        assignListRadio.CheckedChanged += (_, _) => UpdateAssignmentModeVisibility(rootTable);
        quickPaste.TextChanged += (_, _) => ApplySingleQuickPaste();
        quickPaste.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                ApplySingleQuickPaste();
            }
        };
        mode.SelectedIndexChanged += (_, _) =>
        {
            if (!applyingQuickPaste && mode.SelectedIndex == 3 && quickPaste.Text.Length > 0)
                ClearSingleQuickPasteSilently();
            UpdateInputs();
        };
        togglePassword.Click += (_, _) =>
        {
            var masked = !password.UseSystemPasswordChar;
            password.UseSystemPasswordChar = masked;
            togglePassword.Text = masked ? "Show" : "Hide";
            togglePassword.AccessibleName = masked ? "Show bulk proxy password" : "Hide bulk proxy password";
        };
        listInput.TextChanged += (_, _) => RefreshListPreviewGrid();
        previewButton.Click += async (_, _) => await Preview();
        choosePreset.Visible = presets is not null;
        choosePreset.Click += (_, _) => ChoosePreset();
        applyButton.Click += async (_, _) => await Apply();
        cancelButton.Click += (_, _) => { operation?.Cancel(); cancelButton.Enabled = false; };
        closeButton.Click += (_, _) => Close();
        FormClosing += (_, e) => { if (operation is not null) { operation.Cancel(); e.Cancel = true; } };
        Shown += async (_, _) => await Preview();

        UpdateAssignmentModeVisibility(rootTable);
        RefreshListPreviewGrid();
        UpdateInputs();
        ResumeLayout(true);
    }

    private void BuildSingleModePanel()
    {
        singlePanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        singlePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        for (var i = 0; i < 8; i++)
            singlePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        static Label FieldLabel(string text, string name) => new()
        {
            Name = name,
            Text = text,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 7, 14, 5)
        };

        void AddRow(Label lbl, Control ctrl, int row)
        {
            singlePanel.Controls.Add(lbl, 0, row);
            ctrl.Margin = new Padding(0, 3, 0, 3);
            singlePanel.Controls.Add(ctrl, 1, row);
        }

        AddRow(FieldLabel("Quick paste", "BulkQuickPasteLabel"), quickPaste, 0);
        singlePanel.Controls.Add(quickPasteHint, 1, 1);

        mode.Items.AddRange([
            "HTTP",
            "HTTPS",
            "SOCKS5h",
            "No proxy (direct)"
        ]);
        mode.SelectedIndex = 0;
        AddRow(FieldLabel("Mode", "BulkModeLabel"), mode, 2);

        var hostPortRow = new TableLayoutPanel
        {
            Name = "BulkHostPortRow",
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
            Name = "BulkPortLabel",
            Text = "Port",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(12, 6, 8, 4)
        };
        hostPortRow.Controls.Add(host, 0, 0);
        hostPortRow.Controls.Add(portLabel, 1, 0);
        hostPortRow.Controls.Add(port, 2, 0);
        AddRow(FieldLabel("Host", "BulkHostLabel"), hostPortRow, 3);

        AddRow(FieldLabel("Username", "BulkUsernameLabel"), username, 4);

        var passwordRow = new TableLayoutPanel
        {
            Name = "BulkPasswordRow",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty
        };
        passwordRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        passwordRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        passwordRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        password.Margin = Padding.Empty;
        passwordRow.Controls.Add(password, 0, 0);
        passwordRow.Controls.Add(togglePassword, 1, 0);
        AddRow(FieldLabel("Password", "BulkPasswordLabel"), passwordRow, 5);

        var labelPresetRow = new TableLayoutPanel
        {
            Name = "BulkLabelPresetRow",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty
        };
        labelPresetRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        labelPresetRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        labelPresetRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        label.Margin = Padding.Empty;
        labelPresetRow.Controls.Add(label, 0, 0);
        labelPresetRow.Controls.Add(choosePreset, 1, 0);
        AddRow(FieldLabel("Label", "BulkLabelCaption"), labelPresetRow, 6);

        singlePanel.Controls.Add(presetStatus, 1, 7);
    }

    private void BuildListModePanel()
    {
        listPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        listPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 42F)); // 0: multiline input
        listPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));     // 1: count/mismatch status
        listPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 58F)); // 2: preview DataGridView

        previewGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Profile", HeaderText = "Profile", FillWeight = 22 });
        previewGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Mode", HeaderText = "Mode", FillWeight = 12 });
        previewGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Endpoint", HeaderText = "Host:Port", FillWeight = 26 });
        previewGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Auth", HeaderText = "Auth", FillWeight = 12 });
        previewGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "Parse / Status", FillWeight = 28 });

        listPanel.Controls.Add(listInput, 0, 0);
        listPanel.Controls.Add(listCountStatus, 0, 1);
        listPanel.Controls.Add(previewGrid, 0, 2);
    }

    private void UpdateAssignmentModeVisibility(TableLayoutPanel rootTable)
    {
        var single = assignSingleRadio.Checked;
        singlePanel.Visible = single;
        listPanel.Visible = !single;
        rootTable.RowStyles[3] = single
            ? new RowStyle(SizeType.Absolute, 0F)
            : new RowStyle(SizeType.Percent, 68F);
        rootTable.RowStyles[5] = single
            ? new RowStyle(SizeType.Percent, 100F)
            : new RowStyle(SizeType.Percent, 32F);
        if (!single)
            RefreshListPreviewGrid();
        UpdateInputs();
    }

    private void ClearSingleQuickPasteSilently()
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

    private void ApplySingleQuickPaste()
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
            mode.SelectedIndex = (int)parsed.Protocol - 1;
            host.Text = parsed.Host;
            port.Value = parsed.Port;
            if (parsed.Credentials is { } creds)
            {
                username.Text = creds.Username;
                password.Text = creds.Password;
            }
            else
            {
                username.Clear();
                password.Clear();
            }
        }
        finally
        {
            applyingQuickPaste = false;
        }

        UpdateInputs();
        quickPasteHint.ForeColor = Color.FromArgb(24, 106, 59);
        var authSummary = parsed.Credentials is not null ? "credentials filled" : "no credentials";
        quickPasteHint.Text = $"Filled {ProtocolDisplayName(parsed.Protocol)} \u2022 {ProxyBulkLineEntry.FormatHostPort(parsed.Host, parsed.Port)} ({authSummary}).";
    }

    private void RefreshListPreviewGrid()
    {
        var plan = ProxyBulkDrafts.BuildOneToOnePlan(targets, listInput.Text, previews);
        listCountStatus.ForeColor = plan.InvalidLineCount > 0
            ? Color.FromArgb(164, 38, 44)
            : plan.Lines.Count == 0
                ? SystemColors.ControlDarkDark
                : plan.HasCountMismatch
                    ? Color.FromArgb(154, 91, 0)
                    : Color.FromArgb(24, 106, 59);
        listCountStatus.Text = plan.SummaryMessage;

        previewGrid.SuspendLayout();
        try
        {
            previewGrid.Rows.Clear();
            foreach (var row in plan.Mappings)
            {
                var idx = previewGrid.Rows.Add(
                    row.Profile.Slug,
                    row.ModeDisplay,
                    row.EndpointDisplay,
                    row.AuthDisplay,
                    row.StatusDisplay);
                previewGrid.Rows[idx].Tag = row;
            }
        }
        finally
        {
            previewGrid.ResumeLayout();
        }
    }

    private void UpdateInputs()
    {
        var busy = operation is not null;
        assignSingleRadio.Enabled = assignListRadio.Enabled = !busy;
        quickPaste.Enabled = mode.Enabled = !busy;
        var editableSingle = !busy && mode.SelectedIndex != 3;
        host.Enabled = port.Enabled = label.Enabled = editableSingle;
        username.Enabled = password.Enabled = togglePassword.Enabled = editableSingle;
        listInput.Enabled = !busy;
    }

    private void SetBusy(bool busy)
    {
        previewButton.Enabled = closeButton.Enabled = !busy;
        choosePreset.Enabled = !busy && presets is not null;
        cancelButton.Visible = busy;
        cancelButton.Enabled = busy;
        applyButton.Enabled = !busy && previews is not null;
        UpdateInputs();
    }

    private void ChoosePreset()
    {
        if (operation is not null || presets is null) return;
        using var dialog = new ProxyPresetsForm(presets, true);
        if (dialog.ShowDialog(this) == DialogResult.OK && dialog.Chosen is not null) CopyPreset(dialog.Chosen);
    }

    internal void CopyPreset(ProxyPreset preset)
    {
        ProxyPresetRepository.Validate(preset);
        assignSingleRadio.Checked = true;
        ClearSingleQuickPasteSilently();
        mode.SelectedIndex = (int)preset.Settings.Protocol - 1;
        host.Text = preset.Settings.Host;
        port.Value = preset.Settings.Port;
        label.Text = preset.Settings.Label;
        username.Clear();
        password.Clear();
        presetStatus.Text = "Preset values copied. Review or edit them before applying; they are not linked to the preset.";
    }

    private async Task Preview()
    {
        if (operation is not null) return;
        previews = null;
        operation = new CancellationTokenSource();
        var token = operation.Token;
        SetBusy(true);
        results.Text = "Loading preview\u2026";
        progress.Value = 0;
        try
        {
            var snapshot = await Task.Run(() => service.Preview(targets, token));
            if (IsDisposed) return;
            previews = snapshot;
            results.Lines = snapshot.Select(item => item.Profile.Slug + " \u2014 " + item.Outcome + ": " + item.Message).ToArray();
            RefreshListPreviewGrid();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            if (!IsDisposed) results.Text = "Could not preview: " + ex.Message;
        }
        finally
        {
            operation.Dispose();
            operation = null;
            if (!IsDisposed) SetBusy(false);
        }
    }

    private async Task Apply()
    {
        if (operation is not null || previews is null) return;
        try
        {
            if (assignListRadio.Checked)
            {
                await ApplyOneToOneModeAsync(previews);
                return;
            }

            await ApplySingleModeAsync(previews);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            if (!IsDisposed) results.Text = "Could not apply proxy drafts: " + ex.Message;
        }
        finally
        {
            operation?.Dispose();
            operation = null;
            if (!IsDisposed) SetBusy(false);
        }
    }

    private async Task ApplySingleModeAsync(IReadOnlyList<ProxyBulkPreview> snapshot)
    {
        var isDirect = mode.SelectedIndex == 3;
        ProxyCredentials? credentials = null;
        if (!isDirect && (username.Text.Length > 0 || password.Text.Length > 0))
        {
            if (username.Text.Length == 0 || password.Text.Length == 0)
                throw new ArgumentException("Enter both username and password for bulk proxy authentication, or leave both empty.");
            var proto = (ProxyProtocol)(mode.SelectedIndex + 1);
            credentials = new ProxyCredentials(username.Text, password.Text);
            ProxyValidation.ValidateCredentialsForProtocol(proto, credentials);
        }

        var draft = isDirect
            ? new ProxyDraft(ProxyProtocol.Direct, "", 0, false, null, "", false)
            : new ProxyDraft(
                (ProxyProtocol)(mode.SelectedIndex + 1),
                host.Text.Trim(),
                decimal.ToInt32(port.Value),
                credentials is not null,
                null,
                label.Text.Trim(),
                true);
        ProxyValidation.Validate(credentials is null ? draft : draft with { CredentialId = Guid.NewGuid() });

        string prompt;
        if (isDirect)
        {
            prompt = "This allows eligible profiles to use browser-default networking. Profiles containing credentials are skipped. Continue?";
        }
        else if (credentials is not null)
        {
            prompt = $"Apply {ProtocolDisplayName(draft.Protocol)} proxy {ProxyBulkLineEntry.FormatHostPort(draft.Host, draft.Port)} across eligible profiles in Standard application proxy \u2014 no OS kill switch mode? " +
                     "Each profile receives its own DPAPI-encrypted credential. Continue?";
        }
        else
        {
            prompt = "This saves non-secret Standard application proxy \u2014 no OS kill switch settings to eligible profiles. Profiles with saved credentials are skipped. Continue?";
        }

        if (!confirm(prompt)) return;

        operation = new CancellationTokenSource();
        var token = operation.Token;
        SetBusy(true);
        progress.Maximum = snapshot.Count;
        progress.Value = 0;
        results.Clear();
        var reporter = new Progress<ProfileOperationProgress>(value =>
        {
            if (!IsDisposed) progress.Value = Math.Min(progress.Maximum, value.Completed);
        });

        var output = credentials is null
            ? await Task.Run(() => service.Apply(snapshot, draft, token, reporter))
            : await Task.Run(() => service.ApplyShared(snapshot, draft, credentials, token, reporter));

        if (!IsDisposed)
        {
            results.Lines = output.Select(item => item.Slug + " \u2014 " + item.Outcome + ": " + item.Message).ToArray();
            if (credentials is not null)
            {
                username.Clear();
                password.Clear();
                ClearSingleQuickPasteSilently();
            }
        }
        previews = null;
    }

    private async Task ApplyOneToOneModeAsync(IReadOnlyList<ProxyBulkPreview> snapshot)
    {
        var plan = ProxyBulkDrafts.BuildOneToOnePlan(targets, listInput.Text, snapshot);
        if (plan.Lines.Count == 0)
            throw new ArgumentException("Paste at least one proxy line before applying.");
        if (plan.InvalidLineCount > 0)
        {
            var bad = plan.Lines.First(l => !l.IsValid);
            throw new ArgumentException($"Line {bad.LineNumber} is invalid: {bad.Error}");
        }

        string prompt;
        if (plan.Lines.Count < snapshot.Count)
        {
            prompt = $"Line count mismatch: {plan.Lines.Count} proxy line(s) for {snapshot.Count} selected profiles. " +
                     $"Assign the first {plan.Lines.Count} profile(s) 1-to-1 in Standard application proxy \u2014 no OS kill switch mode and leave the remaining {plan.UnassignedProfileCount} profile(s) unchanged? Continue?";
        }
        else if (plan.Lines.Count > snapshot.Count)
        {
            prompt = $"Line count mismatch: {plan.Lines.Count} proxy lines for {snapshot.Count} selected profiles. " +
                     $"Assign the first {snapshot.Count} proxy line(s) 1-to-1 in Standard application proxy \u2014 no OS kill switch mode and ignore {plan.ExtraLineCount} extra line(s)? Continue?";
        }
        else
        {
            prompt = $"Assign {plan.Lines.Count} proxy line(s) 1-to-1 across {snapshot.Count} selected profile(s) in Standard application proxy \u2014 no OS kill switch mode? " +
                     "Credentials are saved individually per profile via Windows DPAPI. Continue?";
        }

        if (!confirm(prompt)) return;

        operation = new CancellationTokenSource();
        var token = operation.Token;
        SetBusy(true);
        progress.Maximum = snapshot.Count;
        progress.Value = 0;
        results.Clear();
        var reporter = new Progress<ProfileOperationProgress>(value =>
        {
            if (!IsDisposed) progress.Value = Math.Min(progress.Maximum, value.Completed);
        });

        var output = await Task.Run(() => service.ApplyOneToOne(
            snapshot,
            plan,
            label.Text.Trim(),
            allowCountMismatch: true,
            token,
            reporter));

        if (!IsDisposed)
        {
            results.Lines = output.Select(item => item.Slug + " \u2014 " + item.Outcome + ": " + item.Message).ToArray();
            var byId = output.ToDictionary(r => r.Id);
            foreach (DataGridViewRow row in previewGrid.Rows)
            {
                if (row.Tag is ProxyBulkProfileMapping mapping && byId.TryGetValue(mapping.Profile.Id, out var res))
                    row.Cells["Status"].Value = $"{res.Outcome}: {res.Message}";
            }
            if (output.All(r => r.Outcome != ProfileOperationOutcome.Failed))
            {
                listInput.Clear();
                var succeeded = output.Count(r => r.Outcome == ProfileOperationOutcome.Succeeded);
                listCountStatus.ForeColor = Color.FromArgb(24, 106, 59);
                listCountStatus.Text = $"Applied {succeeded} proxy assignment(s). Click Refresh preview before starting another batch change.";
            }
        }
        previews = null;
    }

    private static string ProtocolDisplayName(ProxyProtocol value) => value switch
    {
        ProxyProtocol.Http => "HTTP",
        ProxyProtocol.Https => "HTTPS",
        ProxyProtocol.Socks5 => "SOCKS5h",
        _ => "Direct"
    };
}
