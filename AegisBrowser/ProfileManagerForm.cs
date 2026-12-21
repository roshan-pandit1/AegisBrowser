using System.ComponentModel;
using AegisBrowser.Core;

namespace AegisBrowser;

/// <summary>Profile dashboard. Browser processes retain their own native close lifecycle.</summary>
public sealed class ProfileManagerForm : Form
{
    private readonly string rootPath;
    private readonly ProfileProcessSupervisor processes;
    private readonly ProfileDashboard dashboard;
    private readonly IProfileDuplicationService duplication;
    private readonly ProfileFreshCloner freshCloner;
    private readonly ProfileTemplateRepository templateRepository;
    private readonly ProfileTemplateService templates;
    private readonly ProfileBulkOperations bulk;
    private readonly ProfileTransfer transfer;
    private readonly ProfileBackupService backups;
    private readonly ProfileSettingsTransactions settingsTransactions;
    private readonly ProfileRepository repository;
    private readonly IProxyCredentialVault proxyVault;
    private readonly IProxyConfigurationEditor proxyEditor;
    private readonly IProxySavedDiagnostics proxyDiagnostics;
    private readonly IProxyConfigurationTransfer proxyConfigurationTransfer;
    private readonly ProxyBulkDrafts proxyBulk;
    private readonly ProfileBulkCreateService bulkCreate;
    private readonly IProxyPresetRepository proxyPresets;
    private readonly IProxyPresetTransfer proxyPresetTransfer;
    private readonly string? activeProfileSlug;
    private readonly Action? openActiveProfileProxySettings;
    private readonly System.Windows.Forms.Timer refreshTimer = new() { Interval = 3000 };
    private readonly TextBox search = new() { Name = "ProfileSearch", AccessibleName = "Search profiles, tags and folders", Width = 220, PlaceholderText = "Search profiles, tags, folders" };
    private readonly ComboBox statusFilter = new() { Name = "StatusFilter", AccessibleName = "Filter by status", DropDownStyle = ComboBoxStyle.DropDownList, Width = 125 };
    private readonly ComboBox folderFilter = new() { Name = "FolderFilter", AccessibleName = "Filter by folder", DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    private readonly ComboBox sort = new() { Name = "SortProfiles", AccessibleName = "Sort profiles", DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
    private readonly DataGridView grid = new()
    {
        Name = "ProfileGrid", AccessibleName = "Profiles", Dock = DockStyle.Fill, ReadOnly = false,
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
        MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, RowHeadersVisible = false,
        BackgroundColor = Color.White, BorderStyle = BorderStyle.None, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None
    };
    private readonly Label summary = new() { Dock = DockStyle.Fill, AccessibleName = "Profile list status", AutoSize = true };
    private readonly Label feedback = new() { Name = "DashboardFeedback", AccessibleName = "Dashboard messages", Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly TextBox details = new() { Name = "ProfileDetails", AccessibleName = "Selected profile details", Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle };
    private readonly Button openDetails = new() { Text = "Launch", AccessibleName = "Launch selected profile", AutoSize = true };
    private readonly Button editDetails = new() { Text = "Edit", AccessibleName = "Edit selected profile", AutoSize = true };
    private readonly Button proxyDetails = new() { Name = "EditProxyDraft", Text = "Proxy settings", AccessibleName = "Edit saved proxy settings", AutoSize = true };
    private readonly Button cloneFreshDetails = new() { Name = "CloneFreshProfile", Text = "Clone as Fresh Profile", AccessibleName = "Clone selected profile as fresh profile", AutoSize = true };
    private readonly ContextMenuStrip actions = new();
    private IReadOnlyList<DashboardProfile> allProfiles = [];
    private readonly HashSet<Guid> selectedIds = [];
    private readonly Label selectionCount = new() { Name = "SelectedProfileCount", AccessibleName = "Selected profile count", AutoSize = true };
    private bool loading, pendingRefresh, filterUpdating, updatingRows;
    private string? pendingSelection;

    public ProfileManagerForm(
        string root,
        string? activeProfileSlug = null,
        Action? openActiveProfileProxySettings = null,
        IProxyConfigurationEditor? activeProfileProxyEditor = null,
        Action<ProfileDefinition, ProxyConfiguration>? onActiveProfileProxyApplied = null)
    {
        this.rootPath = Path.GetFullPath(root);
        this.activeProfileSlug = activeProfileSlug;
        this.openActiveProfileProxySettings = openActiveProfileProxySettings;
        var executable = Environment.ProcessPath ?? throw new IOException("Could not find the application executable.");
        processes = new ProfileProcessSupervisor(new ProfileLeaseProbe(root),
            new ProfileChildStarter(executable, typeof(ProfileManagerForm).Assembly.Location, AppContext.BaseDirectory));
        repository = new ProfileRepository(root);
        var proxyRepository = new ProxyRepository(root);
        proxyVault = new ProxyCredentialVault(root);
        proxyEditor = new ProxyConfigurationEditor(root, proxyRepository, proxyVault);
        proxyDiagnostics = new ProxySavedDiagnostics(root, proxyRepository, proxyVault, new ProxyTransportTester());
        proxyConfigurationTransfer = new ProxyConfigurationTransfer(root, proxyRepository);
        proxyBulk = new ProxyBulkDrafts(proxyEditor, activeProfileSlug, activeProfileProxyEditor, onActiveProfileProxyApplied);
        bulkCreate = new ProfileBulkCreateService(root, repository, proxyEditor);
        proxyPresets = new ProxyPresetRepository(root);
        proxyPresetTransfer = new ProxyPresetTransfer(root, proxyPresets);
        dashboard = new ProfileDashboard(root, repository, processes, proxyRepository);
        duplication = new ProfileDuplicationService(root, repository);
        freshCloner = new ProfileFreshCloner(root, repository, proxyRepository, proxyVault, activeProfileSlug, activeProfileProxyEditor);
        bulk = new ProfileBulkOperations(root, repository, duplication);
        templateRepository = new ProfileTemplateRepository(root);
        templates = new ProfileTemplateService(root, repository, templateRepository);
        transfer = new ProfileTransfer(root, repository, templateRepository);
        backups = new ProfileBackupService(root, repository);
        settingsTransactions = new ProfileSettingsTransactions(root, repository, templateRepository);
        Text = $"{PreviewStatus.Label} — Aegis Browser — Profiles";
        DesktopStyle.Apply(this);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1060, 640); MinimumSize = new Size(650, 460);
        KeyPreview = true;
        BuildLayout();
        BindEvents();
        summary.Text = "Loading profiles…";
        Shown += async (_, _) => { await RefreshProfiles(); refreshTimer.Start(); };
        FormClosed += (_, _) => { refreshTimer.Stop(); refreshTimer.Dispose(); processes.Dispose(); actions.Dispose(); };
    }

    private void BuildLayout()
    {
        var create = new Button { Name = "CreateProfile", Text = "New profile", AccessibleName = "Create profile", AutoSize = true };
        DesktopStyle.Button(create, primary: true);
        create.Click += (_, _) => CreateProfile();
        var bulkCreateButton = new Button { Name = "BulkCreateProfiles", Text = "Bulk create", AccessibleName = "Bulk create profiles", AutoSize = true };
        DesktopStyle.Button(bulkCreateButton);
        bulkCreateButton.Click += async (_, _) => await OpenBulkCreateAsync();
        var advanced = new Button { Name = "ProfileManagementActions", Text = "Actions", AccessibleName = "Profile management actions", AutoSize = true };
        DesktopStyle.Button(advanced);
        var management = new ContextMenuStrip();
        advanced.ContextMenuStrip = management;
        advanced.Click += (_, _) => management.Show(advanced, new Point(0, advanced.Height));
        management.Items.Add("Refresh (F5)", null, async (_, _) => await RefreshProfiles(manual: true));
        management.Items.Add("Templates", null, (_, _) => ManageTemplates());
        management.Items.Add("Backups", null, async (_, _) => await ManageBackups());
        var presets = management.Items.Add("Proxy presets", null, (_, _) => ManageProxyPresets());
        presets.Name = "ManageProxyPresets";
        presets.AccessibleName = "Manage proxy presets";
        Disposed += (_, _) => management.Dispose();

        var content = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 7, ColumnCount = 1, Padding = new Padding(16) };
        for (var i = 0; i < 4; i++) content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.Controls.Add(new Label { Text = "Browser profiles", Font = new Font(Font.FontFamily, 20, FontStyle.Bold), AutoSize = true, Margin = new Padding(0, 0, 0, 8) }, 0, 0);
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, RowCount = 1 };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        search.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        header.Controls.Add(search, 0, 0);
        header.Controls.Add(create, 1, 0);
        header.Controls.Add(bulkCreateButton, 2, 0);
        header.Controls.Add(advanced, 3, 0);
        content.Controls.Add(header, 0, 1);
        var tools = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 8) };
        statusFilter.Items.AddRange(["All statuses", "Running / in use", "Stopped"]); statusFilter.SelectedIndex = 0;
        sort.Items.AddRange(["Name A–Z", "Recently updated"]); sort.SelectedIndex = 0;
        folderFilter.Items.Add("All folders"); folderFilter.SelectedIndex = 0;
        var clear = new Button { Text = "Clear filters", AccessibleName = "Clear profile filters", AutoSize = true };
        clear.Click += (_, _) => { search.Clear(); statusFilter.SelectedIndex = 0; folderFilter.SelectedIndex = 0; sort.SelectedIndex = 0; };
        var selectVisible = new Button { Name = "SelectVisible", Text = "Select visible", AccessibleName = "Select visible profiles", AutoSize = true };
        var clearSelection = new Button { Name = "ClearProfileSelection", Text = "Clear selection", AccessibleName = "Clear profile selection", AutoSize = true };
        var bulkEdit = new Button { Name = "BulkEdit", Text = "Bulk labels", AccessibleName = "Bulk edit tags and folders", AutoSize = true };
        var bulkCopy = new Button { Name = "BulkCopy", Text = "Clean copy selected", AccessibleName = "Clean duplicate selected profiles", AutoSize = true };
        var bulkProxyButton = new Button { Name = "BulkProxyDrafts", Text = "Bulk proxy drafts", AccessibleName = "Edit selected proxy drafts", AutoSize = true };
        var export = new Button { Name = "ExportProfiles", Text = "Export selected", AccessibleName = "Export selected profiles", AutoSize = true };
        var import = new Button { Name = "ImportProfiles", Text = "Import", AccessibleName = "Import profiles or templates", AutoSize = true };
        var applyTemplate = new Button { Name = "ApplyTemplateSettings", Text = "Apply template settings", AccessibleName = "Apply template settings to selected profiles", AutoSize = true };
        selectVisible.Click += (_, _) => { foreach (DataGridViewRow row in grid.Rows) if (row.Tag is DashboardProfile p && p.Metadata is not null) selectedIds.Add(p.Metadata.Id); UpdateSelectionCells(); };
        clearSelection.Click += (_, _) => { selectedIds.Clear(); UpdateSelectionCells(); };
        bulkEdit.Click += (_, _) => RunBulk(false);
        bulkCopy.Click += (_, _) => RunBulk(true);
        bulkProxyButton.Click += (_, _) => RunProxyBulk();
        export.Click += (_, _) => ExportSelected();
        import.Click += async (_, _) => await ImportProfiles();
        applyTemplate.Click += (_, _) => ApplyTemplateSettings();
        selectionCount.Text = "0 selected";
        foreach (var filter in new[] { statusFilter, folderFilter, sort })
        {
            var textWidth = filter.Items.Cast<string>().Max(item => TextRenderer.MeasureText(item, filter.Font).Width);
            filter.Width = Math.Max(filter.Width, textWidth + SystemInformation.VerticalScrollBarWidth + 12);
        }
        tools.Controls.AddRange([statusFilter, folderFilter, sort, clear]);
        foreach (Control filter in tools.Controls) filter.Margin = new Padding(0, 4, 8, 4);
        content.Controls.Add(tools, 0, 2);
        var bulkTools = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        bulkTools.Controls.AddRange([selectVisible, clearSelection, bulkEdit, bulkCopy, bulkProxyButton, applyTemplate, export, import, selectionCount]);
        content.Controls.Add(bulkTools, 0, 3);
        var main = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 8, 0, 0) };
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 70));
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "SelectProfile", HeaderText = "Select", Width = 52 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "DisplayName", HeaderText = "Profile name", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 145, MinimumWidth = 76 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "ProfileId", HeaderText = "Profile ID", Visible = false });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Slug", HeaderText = "Storage slug", Visible = false });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Tags", HeaderText = "Tags", Visible = false });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Folders", HeaderText = "Folder", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 85, MinimumWidth = 60 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Updated", HeaderText = "Last updated", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 110, MinimumWidth = 74 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "Status", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 76, MinimumWidth = 68 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "SavedProxy", HeaderText = "Saved proxy", Visible = false });
        grid.Columns.Add(new DataGridViewButtonColumn { Name = "Launch", HeaderText = "", Text = "Launch", UseColumnTextForButtonValue = true, Visible = false });
        grid.Columns.Add(new DataGridViewButtonColumn { Name = "Edit", HeaderText = "", Text = "Edit", UseColumnTextForButtonValue = true, Visible = false });
        grid.Columns.Add(new DataGridViewButtonColumn { Name = "Actions", HeaderText = "Actions", Text = "Actions", UseColumnTextForButtonValue = true, Width = 75 });
        foreach (DataGridViewColumn column in grid.Columns) if (column.Name != "SelectProfile") column.ReadOnly = true;
        grid.Columns["Status"]!.DisplayIndex = 2;
        grid.RowTemplate.Height = Math.Max(34, TextRenderer.MeasureText("Ag", grid.Font).Height + 8);
        foreach (var name in new[] { "SelectProfile", "Actions" })
        {
            var column = grid.Columns[name]!;
            column.AutoSizeMode = DataGridViewAutoSizeColumnMode.ColumnHeader;
        }
        grid.BackgroundColor = SystemColors.Window;
        if (!SystemInformation.HighContrast)
            grid.AlternatingRowsDefaultCellStyle.BackColor = DesktopStyle.Surface;
        main.Controls.Add(grid, 0, 0);
        var detailPanel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, Padding = new Padding(12, 0, 0, 0) };
        detailPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); detailPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); detailPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        detailPanel.Controls.Add(new Label { Text = "Profile details", Font = new Font(Font, FontStyle.Bold), AutoSize = true }, 0, 0);
        detailPanel.Controls.Add(details, 0, 1);
        var detailButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        DesktopStyle.Button(openDetails, primary: true);
        DesktopStyle.Button(editDetails);
        DesktopStyle.Button(proxyDetails);
        DesktopStyle.Button(cloneFreshDetails);
        detailButtons.Controls.AddRange([openDetails, editDetails, proxyDetails, cloneFreshDetails]); detailPanel.Controls.Add(detailButtons, 0, 2);
        main.Controls.Add(detailPanel, 1, 0); content.Controls.Add(main, 0, 4);
        content.Controls.Add(summary, 0, 5);
        feedback.AutoSize = true;
        content.Controls.Add(feedback, 0, 6);
        Controls.Add(content);
        actions.Items.Add("Launch", null, async (_, _) => await LaunchSelected());
        actions.Items.Add("Edit metadata", null, async (_, _) => await EditSelected());
        actions.Items.Add("Proxy settings", null, async (_, _) => await EditProxyDraft());
        actions.Items.Add("Clone as Fresh Profile", null, async (_, _) => await CloneSelectedAsFreshProfileAsync()).Name = "ActionCloneFreshProfile";
        actions.Items.Add("Duplicate clean profile", null, async (_, _) => await DuplicateSelected());
        actions.Items.Add("Save as template", null, async (_, _) => await SaveTemplate());
        actions.Items.Add("Recover interrupted settings", null, async (_, _) => await RecoverSettings());
        actions.Items.Add("Refresh", null, async (_, _) => await RefreshProfiles(manual: true));
    }

    private void BindEvents()
    {
        search.TextChanged += (_, _) => ApplyFilters();
        statusFilter.SelectedIndexChanged += (_, _) => ApplyFilters();
        folderFilter.SelectedIndexChanged += (_, _) => { if (!filterUpdating) ApplyFilters(); };
        sort.SelectedIndexChanged += (_, _) => ApplyFilters();
        grid.SelectionChanged += (_, _) => ShowDetails();
        grid.CurrentCellDirtyStateChanged += (_, _) => { if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        grid.CellValueChanged += (_, e) =>
        {
            if (updatingRows || e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Columns[e.ColumnIndex].Name != "SelectProfile") return;
            var row = grid.Rows[e.RowIndex];
            if (row.Tag is not DashboardProfile p || p.Metadata is null) return;
            if (row.Cells[e.ColumnIndex].Value is true) selectedIds.Add(p.Metadata.Id); else selectedIds.Remove(p.Metadata.Id);
            UpdateSelectionCount();
        };
        grid.CellDoubleClick += async (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && grid.Columns[e.ColumnIndex] is not DataGridViewButtonColumn and not DataGridViewCheckBoxColumn)
                await LaunchSelected();
        };
        grid.CellContentClick += async (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            if (grid.Columns[e.ColumnIndex].Name == "SelectProfile") return;
            grid.ClearSelection(); grid.Rows[e.RowIndex].Selected = true;
            switch (grid.Columns[e.ColumnIndex].Name)
            {
                case "Launch": await LaunchSelected(); break;
                case "Edit": await EditSelected(); break;
                case "Actions":
                    var bounds = grid.GetCellDisplayRectangle(e.ColumnIndex, e.RowIndex, true);
                    actions.Show(grid.PointToScreen(new Point(bounds.Left, bounds.Bottom))); break;
            }
        };
        grid.CellMouseDown += (_, e) => { if (e.Button == MouseButtons.Right && e.RowIndex >= 0) { grid.ClearSelection(); grid.Rows[e.RowIndex].Selected = true; actions.Show(Cursor.Position); } };
        openDetails.Click += async (_, _) => await LaunchSelected();
        editDetails.Click += async (_, _) => await EditSelected();
        proxyDetails.Click += async (_, _) => await EditProxyDraft();
        cloneFreshDetails.Click += async (_, _) => await CloneSelectedAsFreshProfileAsync();
        refreshTimer.Tick += async (_, _) => await RefreshProfiles();
        KeyDown += async (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.F) { search.Focus(); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.N) { CreateProfile(); e.Handled = true; }
            else if (e.KeyCode == Keys.F5) { await RefreshProfiles(manual: true); e.Handled = true; }
            else if (e.KeyCode == Keys.Enter && grid.Focused)
            {
                e.Handled = true; e.SuppressKeyPress = true;
                var cell = grid.CurrentCell;
                if (cell is not null && grid.Columns[cell.ColumnIndex].Name == "SelectProfile" && !cell.ReadOnly)
                    cell.Value = !(cell.Value is true);
                else if (cell is not null && grid.Columns[cell.ColumnIndex].Name == "Edit") await EditSelected();
                else if (cell is not null && grid.Columns[cell.ColumnIndex].Name == "Actions")
                {
                    var bounds = grid.GetCellDisplayRectangle(cell.ColumnIndex, cell.RowIndex, true);
                    actions.Show(grid.PointToScreen(new Point(bounds.Left, bounds.Bottom)));
                }
                else await LaunchSelected();
            }
        };
    }

    private DashboardProfile? Selected => grid.SelectedRows.Count == 0 ? null : grid.SelectedRows[0].Tag as DashboardProfile;

    private async Task RefreshProfiles(string? select = null, bool manual = false)
    {
        if (loading) { pendingRefresh = true; pendingSelection = select ?? pendingSelection; return; }
        loading = true;
        try
        {
            var loaded = await Task.Run(dashboard.Load);
            if (IsDisposed) return;
            allProfiles = loaded;
            UpdateFolders();
            ApplyFilters(select);
            if (manual) feedback.Text = "Profiles refreshed.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            if (!IsDisposed) { summary.Text = "Could not refresh profiles."; feedback.Text = ex.Message; }
        }
        finally
        {
            loading = false;
            if (!IsDisposed && pendingRefresh)
            {
                var next = pendingSelection; pendingSelection = null; pendingRefresh = false;
                BeginInvoke(new Action(async () => await RefreshProfiles(next)));
            }
        }
    }

    private void UpdateFolders()
    {
        var selected = folderFilter.SelectedIndex > 0 ? folderFilter.SelectedItem as string : null;
        var folders = allProfiles.SelectMany(p => p.Metadata?.Folders ?? []).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray();
        if (folderFilter.Items.Count == folders.Length + 1 &&
            folderFilter.Items.Cast<string>().Skip(1).SequenceEqual(folders, StringComparer.Ordinal)) return;
        filterUpdating = true;
        try
        {
            folderFilter.Items.Clear(); folderFilter.Items.Add("All folders"); folderFilter.Items.AddRange(folders);
            folderFilter.DropDownWidth = folders.Select(folder => TextRenderer.MeasureText(folder, folderFilter.Font).Width)
                .Append(folderFilter.Width).Max() + SystemInformation.VerticalScrollBarWidth;
            folderFilter.SelectedIndex = selected is null ? 0 :
                Array.FindIndex(folders, value => string.Equals(value, selected, StringComparison.OrdinalIgnoreCase)) + 1;
        }
        finally { filterUpdating = false; }
    }

    private void ApplyFilters(string? select = null)
    {
        if (filterUpdating || statusFilter.SelectedIndex < 0 || sort.SelectedIndex < 0) return;
        var previous = select ?? Selected?.Slug;
        var filter = statusFilter.SelectedIndex switch { 1 => DashboardStatusFilter.Running, 2 => DashboardStatusFilter.Stopped, _ => DashboardStatusFilter.All };
        var folder = folderFilter.SelectedIndex > 0 ? folderFilter.SelectedItem as string : null;
        var rows = ProfileDashboard.Filter(allProfiles, search.Text, filter, folder, sort.SelectedIndex == 1 ? DashboardSort.Updated : DashboardSort.Name);
        // Periodic status refreshes must not steal keyboard focus or reset the scroll position.
        var unchanged = rows.Count == grid.Rows.Count && rows.Select((profile, index) =>
        {
            var old = grid.Rows[index].Tag as DashboardProfile;
            return old is not null && old.Slug == profile.Slug && old.Metadata?.Revision == profile.Metadata?.Revision &&
                old.Metadata?.Id == profile.Metadata?.Id && old.Status == profile.Status && old.ProxyState == profile.ProxyState;
        }).All(equal => equal);
        if (unchanged && (select is null || Selected?.Slug == select))
        {
            for (var i = 0; i < rows.Count; i++) grid.Rows[i].Tag = rows[i];
            summary.Text = rows.Count == 0 ? "No profiles match these filters. Clear filters or create a profile." : $"{rows.Count} profile(s) shown · Refreshes every 3 seconds";
            ShowDetails();
            return;
        }
        var scroll = grid.Rows.Count > 0 ? grid.FirstDisplayedScrollingRowIndex : -1;
        var column = grid.CurrentCell?.ColumnIndex ?? 0;
        grid.SuspendLayout();
        try
        {
            updatingRows = true;
            grid.Rows.Clear();
            foreach (var profile in rows)
            {
                var metadata = profile.Metadata;
                var index = grid.Rows.Add(metadata is not null && selectedIds.Contains(metadata.Id), profile.DisplayName, metadata?.Id.ToString("D") ?? "Not registered", profile.Slug,
                    metadata is null ? "" : string.Join(", ", metadata.Tags), metadata is null ? "" : string.Join(", ", metadata.Folders),
                    metadata?.UpdatedUtc.ToLocalTime().ToString("d") ?? "—",
                    profile.Status.Activity == ProfileActivity.Missing ? "Missing" : StatusText(profile.Status.Activity),
                    ProxyStateText(profile.ProxyState));
                grid.Rows[index].Tag = profile;
                grid.Rows[index].Cells["Updated"].ToolTipText = metadata?.UpdatedUtc.ToLocalTime().ToString("g") ?? "";
                grid.Rows[index].Cells["Status"].ToolTipText = profile.Status.Detail;
                grid.Rows[index].Cells["SelectProfile"].ReadOnly = metadata is null;
            }
            grid.ClearSelection();
            var selected = grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => (r.Tag as DashboardProfile)?.Slug == previous);
            if (selected is null && grid.Rows.Count > 0) selected = grid.Rows[0];
            if (selected is not null)
            {
                selected.Selected = true;
                grid.CurrentCell = selected.Cells[grid.Columns[column].Visible ? column : 0];
            }
            if (scroll >= 0 && grid.Rows.Count > 0) grid.FirstDisplayedScrollingRowIndex = Math.Min(scroll, grid.Rows.Count - 1);
        }
        finally { updatingRows = false; grid.ResumeLayout(); }
        summary.Text = rows.Count == 0 ? "No profiles match these filters. Clear filters or create a profile." : $"{rows.Count} profile(s) shown · Refreshes every 3 seconds";
        ShowDetails();
        UpdateSelectionCount();
    }

    private void UpdateSelectionCount() => selectionCount.Text = selectedIds.Count + " selected";
    private void UpdateSelectionCells()
    {
        updatingRows = true;
        try { foreach (DataGridViewRow row in grid.Rows) row.Cells["SelectProfile"].Value = row.Tag is DashboardProfile p && p.Metadata is not null && selectedIds.Contains(p.Metadata.Id); }
        finally { updatingRows = false; }
        UpdateSelectionCount();
    }

    private void RunBulk(bool duplicate)
    {
        var targets = allProfiles.Where(p => p.Metadata is not null && selectedIds.Contains(p.Metadata.Id)).Select(p => p.Metadata!).ToArray();
        if (targets.Length == 0 || targets.Length != selectedIds.Count) { feedback.Text = "Select registered profiles and refresh before starting a bulk operation."; return; }
        using var form = new ProfileBulkForm(bulk, targets, duplicate);
        form.ShowDialog(this);
        _ = RefreshProfiles(manual: true);
    }

    private void RunProxyBulk()
    {
        var targets = allProfiles.Where(p => p.Metadata is not null && selectedIds.Contains(p.Metadata.Id)).Select(p => p.Metadata!).ToArray();
        if (targets.Length == 0 || targets.Length != selectedIds.Count) { feedback.Text = "Select registered profiles and refresh before starting a bulk operation."; return; }
        using var form = new ProxyBulkDraftForm(proxyBulk, targets, presets: proxyPresets);
        form.ShowDialog(this);
        _ = RefreshProfiles(manual: true);
    }

    private void ManageProxyPresets()
    {
        using var form = new ProxyPresetsForm(proxyPresets, false, transfer: proxyPresetTransfer);
        form.ShowDialog(this);
    }

    private static string StatusText(ProfileActivity state) => state switch
    {
        ProfileActivity.InUse => "In use", ProfileActivity.Unknown => "Unknown", ProfileActivity.Missing => "Not created / missing",
        _ => state.ToString()
    };

    private static string ProxyStateText(SavedProxyState state) => state switch
    {
        SavedProxyState.BrowserDefaults => "Browser defaults",
        SavedProxyState.StandardProxy => "Standard application proxy — no OS kill switch",
        SavedProxyState.RequiredDraft => "Draft · launch blocked",
        SavedProxyState.NeedsRepair => "Needs repair · blocked",
        _ => "Not inspected"
    };

    private void ShowDetails()
    {
        var p = Selected;
        openDetails.Enabled = p?.CanLaunch == true; editDetails.Enabled = proxyDetails.Enabled = cloneFreshDetails.Enabled = p is not null;
        if (p is null) { details.Text = "Select a profile to view its details."; return; }
        var m = p.Metadata;
        var deviceInfo = m is null ? "—" : (repository.GetDeviceFingerprint(m.Id)?.SummaryText ?? "Disabled");
        details.Text = $"{p.DisplayName}\r\nStatus: {StatusText(p.Status.Activity)}\r\nSaved proxy: {ProxyStateText(p.ProxyState)}\r\nDevice profile: {deviceInfo}\r\n{p.Status.Detail}\r\n\r\n" +
            $"Profile ID: {m?.Id.ToString("D") ?? "Not registered"}\r\nStorage slug: {p.Slug}\r\n" +
            $"Metadata version: {m?.MetadataVersion.ToString() ?? "—"}\r\nRevision: {m?.Revision.ToString() ?? "—"}\r\n" +
            $"Created: {m?.MetadataCreatedUtc.ToLocalTime().ToString("g") ?? "—"}\r\nUpdated: {m?.UpdatedUtc.ToLocalTime().ToString("g") ?? "—"}\r\n\r\n" +
            $"Tags: {(m is null ? "" : string.Join(", ", m.Tags))}\r\nFolders: {(m is null ? "" : string.Join(", ", m.Folders))}\r\n\r\nNotes:\r\n{m?.Notes ?? ""}";
    }

    private void CreateProfile()
    {
        using var dialog = new ProfileEditorForm(dashboard, null);
        if (dialog.ShowDialog(this) == DialogResult.OK) _ = RefreshProfiles(dialog.SavedSlug, true);
    }

    private async Task OpenBulkCreateAsync()
    {
        using var dialog = new ProfileBulkCreateForm(bulkCreate);
        var dialogResult = dialog.ShowDialog(this);
        if (IsDisposed) return;
        if (dialog.ResultSummary is { } summaryResult)
        {
            await ApplyBulkCreateSummaryAsync(summaryResult);
        }
        else if (dialogResult == DialogResult.OK)
        {
            await RefreshProfiles(manual: true);
        }
    }

    internal async Task ApplyBulkCreateSummaryAsync(ProfileBulkCreateSummary summaryResult)
    {
        if (IsDisposed) return;
        if (summaryResult.CreatedProfiles.Count > 0)
        {
            selectedIds.Clear();
            foreach (var created in summaryResult.CreatedProfiles)
                selectedIds.Add(created.Id);
        }
        await RefreshProfiles(summaryResult.CreatedProfiles.FirstOrDefault()?.Slug);
        if (IsDisposed) return;
        UpdateSelectionCells();
        feedback.Text = summaryResult.SummaryText;
    }

    private async Task EditSelected()
    {
        var profile = Selected; if (profile is null) return;
        try
        {
            feedback.Text = "Loading profile metadata…";
            var definition = await Task.Run(() => dashboard.PrepareEdit(profile.Slug));
            if (IsDisposed) return;
            using var dialog = new ProfileEditorForm(dashboard, definition);
            if (dialog.ShowDialog(this) == DialogResult.OK) await RefreshProfiles(dialog.SavedSlug, true);
            else await RefreshProfiles(profile.Slug);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { if (!IsDisposed) feedback.Text = "Could not edit profile: " + ex.Message; }
    }

    private async Task EditProxyDraft()
    {
        var selected = Selected; if (selected is null) return;
        if (activeProfileSlug is not null && openActiveProfileProxySettings is not null &&
            string.Equals(selected.Slug, activeProfileSlug, StringComparison.OrdinalIgnoreCase))
        {
            openActiveProfileProxySettings();
            if (!IsDisposed) await RefreshProfiles(selected.Slug, true);
            return;
        }
        try
        {
            var definition = await Task.Run(() => dashboard.PrepareEdit(selected.Slug));
            var saved = await Task.Run(() => proxyEditor.Load(definition));
            if (IsDisposed) return;
            var tester = new ProxyTransportTester();
            using var dialog = new ProxySettingsForm(
                proxyEditor,
                definition,
                saved,
                diagnostics: proxyDiagnostics,
                transfer: proxyConfigurationTransfer,
                transportTester: tester,
                credentialVault: proxyVault,
                geoResolver: tester,
                onRegionalSettingsSynced: synced =>
                {
                    ProfileRepository.CheckSafeProfilePath(rootPath, definition.Slug);
                    var profileDir = BrowserPolicy.ProfilePath(rootPath, definition.Slug);
                    using var lease = new ProfileLease(profileDir);
                    var store = new QaRegionalSettingsStore(profileDir);
                    var existingQa = store.Load();
                    var mergedQa = synced.QaLatitude.HasValue
                        ? synced
                        : synced with { QaLatitude = existingQa.QaLatitude, QaLongitude = existingQa.QaLongitude };
                    mergedQa.Validate();
                    store.Save(mergedQa);
                });
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                await RefreshProfiles(definition.Slug, true);
                if (!IsDisposed) feedback.Text = dialog.SavedMessage ?? "Proxy settings saved.";
            }
            else if (dialog.SyncedRegionalSettings is { } syncedOnly && !IsDisposed)
            {
                await RefreshProfiles(definition.Slug, true);
                feedback.Text = $"Synced Regional QA ({syncedOnly.QaTimezoneId}, {syncedOnly.QaLocale}).";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { if (!IsDisposed) feedback.Text = "Could not edit proxy settings: " + ex.Message; }
    }

    private async Task LaunchSelected()
    {
        var profile = Selected; if (profile is null) return;
        try
        {
            await Task.Run(() => dashboard.Launch(profile));
            if (!IsDisposed) { feedback.Text = "Starting " + profile.DisplayName + "."; await RefreshProfiles(profile.Slug); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or Win32Exception)
        { if (!IsDisposed) { feedback.Text = "Could not launch profile: " + ex.Message; await RefreshProfiles(profile.Slug); } }
    }

    private async Task CloneSelectedAsFreshProfileAsync()
    {
        var selected = Selected; if (selected is null) return;
        try
        {
            var source = await Task.Run(() => dashboard.PrepareEdit(selected.Slug));
            var suggestedSlug = await Task.Run(() => freshCloner.SuggestFreshSlug(source.Slug));
            if (IsDisposed) return;
            var suggestedDisplay = source.DisplayName.Length <= 52 ? $"{source.DisplayName} (Fresh)" : source.DisplayName;
            using var form = new ProfileCopyForm(
                "Clone as Fresh Profile",
                suggestedDisplay,
                options: false,
                create: (slug, name, _, _, _) => freshCloner.CloneAsFreshProfile(source, slug, name),
                suggestedSlug: suggestedSlug,
                customDescription: "Copies proxy (+ protected credentials), Regional QA, privacy, search, and fingerprint settings into a brand-new profile with a clean user-data directory (zero old cookies or storage).");
            if (form.ShowDialog(this) == DialogResult.OK && !IsDisposed)
            {
                await RefreshProfiles(form.CreatedSlug, manual: false);
                if (!IsDisposed)
                    feedback.Text = $"Cloned '{source.DisplayName}' into fresh profile '{form.CreatedSlug}' with clean cookies & storage.";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            if (!IsDisposed) feedback.Text = "Could not clone profile: " + ex.Message;
        }
    }

    private async Task DuplicateSelected()
    {
        var selected = Selected; if (selected is null) return;
        try
        {
            var source = await Task.Run(() => dashboard.PrepareEdit(selected.Slug));
            if (IsDisposed) return;
            using var form = new ProfileCopyForm("Duplicate profile", source.DisplayName + " copy", true,
                (slug, name, notes, privacy, search) => duplication.DuplicateClean(source, slug, name, notes, privacy, search));
            if (form.ShowDialog(this) == DialogResult.OK) await RefreshProfiles(form.CreatedSlug, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { if (!IsDisposed) feedback.Text = "Could not duplicate profile: " + ex.Message; }
    }

    private async Task SaveTemplate()
    {
        var selected = Selected; if (selected is null) return;
        try
        {
            var source = await Task.Run(() => dashboard.PrepareEdit(selected.Slug));
            if (IsDisposed) return;
            using var form = new TemplateCaptureForm(templates, source);
            if (form.ShowDialog(this) == DialogResult.OK) feedback.Text = "Template saved.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { if (!IsDisposed) feedback.Text = "Could not save template: " + ex.Message; }
    }

    private void ManageTemplates()
    {
        using var form = new ProfileTemplatesForm(templateRepository, templates, transfer);
        form.ShowDialog(this);
        _ = RefreshProfiles(manual: true);
    }

    private void ExportSelected()
    {
        var targets = allProfiles.Where(p => p.Metadata is not null && selectedIds.Contains(p.Metadata.Id)).Select(p => p.Metadata!).ToArray();
        if (targets.Length == 0 || targets.Length != selectedIds.Count) { feedback.Text = "Select registered profiles and refresh before exporting."; return; }
        using var form = new ProfileExportForm(transfer, targets, []);
        form.ShowDialog(this);
    }

    private async Task ImportProfiles()
    {
        using var file = new OpenFileDialog { Title = "Preview profile or template import", Filter = "Aegis exports (*.json;*.zip)|*.json;*.zip|All files (*.*)|*.*", CheckFileExists = true };
        if (file.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            feedback.Text = "Validating import…";
            var preview = await Task.Run(() => transfer.Preview(file.FileName));
            if (IsDisposed) return;
            using var form = new ProfileImportForm(transfer, preview);
            form.ShowDialog(this);
            await RefreshProfiles(manual: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { if (!IsDisposed) feedback.Text = "Could not preview import: " + ex.Message; }
    }

    private async Task ManageBackups()
    {
        var selected = Selected;
        try
        {
            var profile = selected?.Metadata;
            if (IsDisposed) return;
            using var form = new ProfileBackupsForm(backups, repository, profile);
            form.ShowDialog(this);
            await RefreshProfiles(selected?.Slug, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { if (!IsDisposed) feedback.Text = "Could not open backups: " + ex.Message; }
    }

    private void ApplyTemplateSettings()
    {
        var targets = allProfiles.Where(p => p.Metadata is not null && selectedIds.Contains(p.Metadata.Id)).Select(p => p.Metadata!).ToArray();
        if (targets.Length == 0 || targets.Length != selectedIds.Count) { feedback.Text = "Select registered profiles and refresh before applying settings."; return; }
        using var form = new ProfileTemplateApplyForm(templateRepository, settingsTransactions, targets);
        form.ShowDialog(this);
        _ = RefreshProfiles(manual: true);
    }

    private async Task RecoverSettings()
    {
        var profile = Selected?.Metadata;
        if (profile is null) { feedback.Text = "Select a registered profile to recover settings."; return; }
        if (MessageBox.Show(this, "Restore the previous privacy/search settings for this interrupted operation? The profile must be closed.",
            "Recover interrupted settings", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        try
        {
            await Task.Run(() => settingsTransactions.Recover(profile));
            if (!IsDisposed) feedback.Text = "Previous settings restored. The profile can be opened again.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { if (!IsDisposed) feedback.Text = "Could not recover settings: " + ex.Message; }
    }
}
