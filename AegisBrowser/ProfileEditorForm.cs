using AegisBrowser.Core;

namespace AegisBrowser;

internal sealed class ProfileEditorForm : Form
{
    private readonly ProfileDashboard dashboard;
    private readonly ProfileDefinition? original;
    private readonly TextBox slug = new() { Name = "EditSlug", AccessibleName = "Storage slug", Dock = DockStyle.Fill };
    private readonly TextBox displayName = new() { Name = "EditDisplayName", AccessibleName = "Display name", Dock = DockStyle.Fill };
    private readonly TextBox notes = new() { Name = "EditNotes", AccessibleName = "Profile notes", Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly TextBox tags = new() { Name = "EditTags", AccessibleName = "Tags, one per line", Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly TextBox folders = new() { Name = "EditFolders", AccessibleName = "Folders, one per line", Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly CheckBox compatibility = new() { Name = "WebCompatibilityPreset", Text = "Web compatibility preset", AutoSize = true };
    private readonly ComboBox deviceIsolationMode = new()
    {
        Name = "DeviceFingerprintMode",
        AccessibleName = "Fingerprint isolation mode",
        DropDownStyle = ComboBoxStyle.DropDownList,
        Width = 290,
        Anchor = AnchorStyles.Left,
        Margin = new Padding(0, 2, 8, 2)
    };
    private readonly Button regenerateDevice = new()
    {
        Name = "RegenerateDeviceFingerprint",
        Text = "Regenerate",
        AccessibleName = "Regenerate device fingerprint profile",
        AutoSize = true,
        Anchor = AnchorStyles.Left,
        Margin = new Padding(4, 0, 0, 2)
    };
    private readonly Label deviceSummary = new()
    {
        Name = "DeviceFingerprintSummary",
        AccessibleName = "Device fingerprint summary",
        AutoSize = true,
        ForeColor = SystemColors.ControlDarkDark,
        Margin = new Padding(0, 2, 0, 4)
    };
    private readonly TextBox qaTimezone = new() { Name = "QaTimezoneId", AccessibleName = "QA time zone", Dock = DockStyle.Fill };
    private readonly TextBox qaLocale = new() { Name = "QaLocale", AccessibleName = "QA locale", Dock = DockStyle.Fill };
    private readonly TextBox qaLanguage = new() { Name = "QaAcceptLanguage", AccessibleName = "QA Accept-Language", Dock = DockStyle.Fill };
    private readonly TextBox qaLatitude = new() { Name = "QaLatitude", AccessibleName = "QA latitude", Dock = DockStyle.Fill };
    private readonly TextBox qaLongitude = new() { Name = "QaLongitude", AccessibleName = "QA longitude", Dock = DockStyle.Fill };
    private readonly QaRegionalSettings originalRegional;
    private readonly DeviceFingerprintProfile? originalDeviceFingerprint;
    private DeviceFingerprintProfile currentDeviceFingerprint;
    private readonly Label message = new() { Name = "EditorFeedback", AccessibleName = "Profile editor messages", Dock = DockStyle.Fill, AutoSize = true };
    private readonly Button save = new() { Name = "SaveProfile", Text = "Save", AccessibleName = "Save profile", AutoSize = true };
    private readonly Button cancel = new() { Text = "Cancel", AccessibleName = "Cancel editing", DialogResult = DialogResult.Cancel, AutoSize = true };
    public string? SavedSlug { get; private set; }

    public ProfileEditorForm(ProfileDashboard dashboard, ProfileDefinition? original)
    {
        this.dashboard = dashboard; this.original = original;
        Text = original is null ? "Create profile" : "Edit profile metadata";
        DesktopStyle.Apply(this); StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(650, 780); MinimumSize = new Size(490, 680);
        DesktopStyle.Button(save, primary: true);
        DesktopStyle.Button(cancel);
        DesktopStyle.Button(regenerateDevice);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 15, Padding = new Padding(16), AutoScroll = true };
        string[] fieldNames = ["Storage slug", "Display name", "Notes", "Tags", "Folders", "QA time zone", "QA locale", "QA Accept-Language", "QA latitude", "QA longitude", "Device profile"];
        var labelWidth = fieldNames.Max(field => TextRenderer.MeasureText(field, Font).Width) + 12;
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, labelWidth));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 30)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 30));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        for (var i = 0; i < 6; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        void Field(string title, Control control, int row)
        { layout.Controls.Add(new Label { Text = title, Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0, 8, 4, 4) }, 0, row); control.Margin = new Padding(0, 4, 0, 4); layout.Controls.Add(control, 1, row); }
        Field(fieldNames[0], slug, 0); Field(fieldNames[1], displayName, 1);
        var identity = new Label { Name = "ProfileIdentity", AccessibleName = "Profile ID and revision", Dock = DockStyle.Fill, AutoSize = true,
            Text = original is null ? "A stable ID is assigned on creation." : $"ID: {original.Id:D}   Revision: {original.Revision}" };
        layout.Controls.Add(identity, 1, 2);
        Field(fieldNames[2], notes, 3); Field(fieldNames[3], tags, 4); Field(fieldNames[4], folders, 5);
        var hints = new ToolTip();
        hints.SetToolTip(tags, "One tag per line");
        hints.SetToolTip(folders, "One folder per line");
        Disposed += (_, _) => hints.Dispose();
        layout.ClientSizeChanged += (_, _) =>
        {
            var maxContentWidth = Math.Max(1, layout.ClientSize.Width - layout.Padding.Horizontal);
            message.MaximumSize = new Size(maxContentWidth, 0);
            deviceSummary.MaximumSize = new Size(Math.Max(1, maxContentWidth - labelWidth - 8), 0);
        };
        compatibility.Visible = original is null;
        Field(fieldNames[5], qaTimezone, 6); Field(fieldNames[6], qaLocale, 7); Field(fieldNames[7], qaLanguage, 8);
        Field(fieldNames[8], qaLatitude, 9); Field(fieldNames[9], qaLongitude, 10);

        var devicePanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0, 4, 0, 4)
        };
        devicePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        devicePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        devicePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var deviceHeaderRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = Padding.Empty
        };
        deviceIsolationMode.Items.AddRange([
            "Off (host browser defaults)",
            "CDP-only clean (native overrides, zero JS hooks)",
            "Full deterministic (Canvas / WebGL / Audio / Font)"
        ]);
        deviceHeaderRow.Controls.AddRange([deviceIsolationMode, regenerateDevice]);
        devicePanel.Controls.Add(deviceHeaderRow, 0, 0);
        devicePanel.Controls.Add(deviceSummary, 0, 1);
        Field(fieldNames[10], devicePanel, 11);

        layout.Controls.Add(compatibility, 1, 12);
        layout.Controls.Add(message, 0, 13); layout.SetColumnSpan(message, 2);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.AddRange([cancel, save]); layout.Controls.Add(buttons, 0, 14); layout.SetColumnSpan(buttons, 2); Controls.Add(layout);

        originalRegional = original is null ? new QaRegionalSettings() : dashboard.ReadRegionalSettings(original.Slug);
        originalDeviceFingerprint = original is null ? null : dashboard.ReadDeviceFingerprint(original.Slug);
        currentDeviceFingerprint = originalDeviceFingerprint ?? dashboard.PreviewNewDeviceFingerprint(enabled: original is null);
        deviceIsolationMode.SelectedIndex = (int)currentDeviceFingerprint.Mode;
        UpdateDeviceSummary();

        deviceIsolationMode.SelectedIndexChanged += (_, _) =>
        {
            var selectedMode = (FingerprintIsolationMode)Math.Clamp(deviceIsolationMode.SelectedIndex, 0, 2);
            currentDeviceFingerprint = currentDeviceFingerprint with { Mode = selectedMode };
            UpdateDeviceSummary();
        };
        regenerateDevice.Click += (_, _) =>
        {
            var nextMode = currentDeviceFingerprint.Mode == FingerprintIsolationMode.CdpOnlyClean
                ? FingerprintIsolationMode.CdpOnlyClean
                : FingerprintIsolationMode.FullDeterministic;
            currentDeviceFingerprint = DeviceFingerprintGenerator.CreateUnique(
                [currentDeviceFingerprint],
                enabled: true,
                avoidPrevious: currentDeviceFingerprint,
                mode: nextMode);
            deviceIsolationMode.SelectedIndex = (int)nextMode;
            UpdateDeviceSummary();
        };

        qaTimezone.Text = originalRegional.QaTimezoneId ?? ""; qaLocale.Text = originalRegional.QaLocale ?? "";
        qaLanguage.Text = originalRegional.QaAcceptLanguage ?? "";
        qaLatitude.Text = originalRegional.QaLatitude?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
        qaLongitude.Text = originalRegional.QaLongitude?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
        if (original is not null)
        {
            slug.Text = original.Slug; slug.ReadOnly = true; displayName.Text = original.DisplayName; notes.Text = original.Notes;
            tags.Lines = original.Tags.ToArray(); folders.Lines = original.Folders.ToArray();
        }
        AcceptButton = save; CancelButton = cancel;
        save.Click += async (_, _) => await SaveProfile();
    }

    private void UpdateDeviceSummary()
    {
        deviceSummary.Text = currentDeviceFingerprint.SummaryText;
    }

    private async Task SaveProfile()
    {
        save.Enabled = false; cancel.Enabled = false; regenerateDevice.Enabled = false; message.Text = "Saving…";
        var name = displayName.Text.Trim();
        var note = notes.Text;
        var selectedTags = Lines(tags); var selectedFolders = Lines(folders);
        var storageSlug = slug.Text.Trim();
        var createCompatibility = compatibility.Checked;
        var selectedMode = (FingerprintIsolationMode)Math.Clamp(deviceIsolationMode.SelectedIndex, 0, 2);
        var selectedDeviceProfile = currentDeviceFingerprint with { Mode = selectedMode };
        var deviceChanged = original is not null && originalDeviceFingerprint != selectedDeviceProfile;
        try
        {
            static string? Optional(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            static double? Coordinate(string value)
            {
                if (string.IsNullOrWhiteSpace(value)) return null;
                if (!double.TryParse(value.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var result))
                    throw new ArgumentException("Enter coordinates as decimal numbers.");
                return result;
            }
            var latVal = Coordinate(qaLatitude.Text);
            var lonVal = Coordinate(qaLongitude.Text);
            var preservedAcc = (latVal.HasValue && lonVal.HasValue &&
                                latVal == originalRegional.QaLatitude &&
                                lonVal == originalRegional.QaLongitude)
                ? originalRegional.QaAccuracyMeters
                : null;
            var regional = new QaRegionalSettings
            {
                QaTimezoneId = Optional(qaTimezone.Text),
                QaLocale = Optional(qaLocale.Text),
                QaAcceptLanguage = Optional(qaLanguage.Text),
                QaLatitude = latVal,
                QaLongitude = lonVal,
                QaAccuracyMeters = preservedAcc
            };
            regional.Validate();
            var saved = await Task.Run(() => original is null
                ? dashboard.CreateWithRegionalSettings(
                    new ProfileDraft(storageSlug, name, note, selectedTags, selectedFolders),
                    regional,
                    createCompatibility,
                    enableDeviceFingerprint: selectedDeviceProfile.Enabled,
                    explicitDeviceFingerprint: selectedDeviceProfile)
                : dashboard.SaveWithRegionalSettings(
                    original with { DisplayName = name, Notes = note, Tags = selectedTags, Folders = selectedFolders },
                    originalRegional,
                    regional,
                    updatedDeviceFingerprint: deviceChanged ? selectedDeviceProfile : null));
            if (IsDisposed) return;
            SavedSlug = saved.Slug; DialogResult = DialogResult.OK; Close();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            if (!IsDisposed) message.Text = "Could not save: " + ex.Message + " Your edits remain here; reload the profile if it changed elsewhere.";
        }
        finally { if (!IsDisposed) { save.Enabled = true; cancel.Enabled = true; regenerateDevice.Enabled = true; } }
    }

    private static string[] Lines(TextBox box) => box.Lines.Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();
}
