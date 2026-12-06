using System.Drawing;
using System.Windows.Forms;
using AegisBrowser.Core;

namespace AegisBrowser;

/// <summary>Edits per-profile Standard application proxy settings with live transport testing and real-time updates.</summary>
internal sealed class ProxySettingsForm : Form
{
    private readonly IProxyConfigurationEditor editor;
    private readonly ProfileDefinition profile;
    private ProxyConfiguration? currentSaved;
    private readonly Func<string, bool> confirm;
    private readonly IProxySavedDiagnostics? diagnostics;
    private readonly IProxyConfigurationTransfer? transfer;
    private readonly IProxyTransportTester? transportTester;
    private readonly IProxyCredentialVault? credentialVault;
    private readonly bool isLiveProfile;
    private readonly bool hasCliProxyOverride;
    private ProfileProxyStatus? activeStatus;
    private readonly Func<ProxyConfiguration, Task<ProfileProxyStatus>>? onSavedLiveAsync;
    private readonly Func<string?> chooseExportPath, chooseImportPath;
    private readonly Label availabilityBanner = new()
    {
        Name = "ProxyAvailability",
        AccessibleName = "Proxy networking availability",
        Dock = DockStyle.Fill,
        AutoSize = true
    };
    private readonly ComboBox protocol = new() { Name = "ProxyProtocol", AccessibleName = "Saved proxy mode", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly TextBox host = new() { Name = "ProxyHost", AccessibleName = "Proxy hostname or IP address", Dock = DockStyle.Fill };
    private readonly NumericUpDown port = new() { Name = "ProxyPort", AccessibleName = "Proxy port", Minimum = 1, Maximum = 65535, Value = 8080, Dock = DockStyle.Fill };
    private readonly TextBox label = new() { Name = "ProxyLabel", AccessibleName = "Proxy label", Dock = DockStyle.Fill, MaxLength = 120 };
    private readonly CheckBox authentication = new() { Name = "ProxyAuthentication", AccessibleName = "Proxy requires authentication", Text = "Requires username and password", AutoSize = true };
    private readonly TextBox username = new() { Name = "ProxyUsername", AccessibleName = "New proxy username", Dock = DockStyle.Fill, MaxLength = 512 };
    private readonly TextBox password = new() { Name = "ProxyPassword", AccessibleName = "New proxy password", Dock = DockStyle.Fill, MaxLength = 4096, UseSystemPasswordChar = true };
    private readonly Label credentialHint = new() { Name = "ProxyCredentialHint", AccessibleName = "Credential status", AutoSize = true, Dock = DockStyle.Fill };
    private readonly Label feedback = new() { Name = "ProxyFeedback", AccessibleName = "Proxy settings messages", AutoSize = true, Dock = DockStyle.Fill };
    private readonly Button save = new() { Name = "SaveProxyDraft", Text = "Save", AccessibleName = "Save proxy settings", AutoSize = true };
    private readonly Button cancel = new() { Name = "CancelProxyDraft", Text = "Cancel", AccessibleName = "Cancel proxy editing", AutoSize = true, DialogResult = DialogResult.Cancel };
    private readonly Button clearCredentials = new() { Name = "ClearProxyCredentials", Text = "Clear credentials on save", AccessibleName = "Clear proxy credentials on save", AutoSize = true };
    private readonly Button export = new() { Name = "ExportSavedProxy", Text = "Export saved proxy", AccessibleName = "Export saved proxy configuration", AutoSize = true };
    private readonly Button import = new() { Name = "ImportProxyConfiguration", Text = "Import proxy", AccessibleName = "Preview and load proxy configuration", AutoSize = true };
    private readonly TextBox diagnosticEndpoint = new() { Name = "ProxyDiagnosticEndpoint", AccessibleName = "Trusted diagnostic endpoint URL", Dock = DockStyle.Fill, MaxLength = 2048, PlaceholderText = "https://your-trusted-endpoint/ip (optional for handshake/auth check)" };
    private readonly Button test = new() { Name = "TestSavedProxy", Text = "Test proxy", AccessibleName = "Test entered proxy endpoint", AutoSize = true };
    private readonly Button cancelTest = new() { Name = "CancelProxyTest", Text = "Cancel test", AccessibleName = "Cancel proxy transport test", AutoSize = true, Enabled = false };
    private readonly Label testResult = new() { Name = "ProxyTestResult", AccessibleName = "Proxy transport test result", AutoSize = true, Dock = DockStyle.Fill };
    private CancellationTokenSource? testCancellation;
    private bool saving, testing, transferring, importedConfiguration;
    public string? SavedMessage { get; private set; }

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
        Func<ProxyConfiguration, Task<ProfileProxyStatus>>? onSavedLiveAsync = null)
    {
        this.editor = editor;
        this.profile = profile;
        currentSaved = original;
        this.diagnostics = diagnostics;
        this.transfer = transfer;
        this.transportTester = transportTester ?? (diagnostics is null ? new ProxyTransportTester() : null);
        this.credentialVault = credentialVault;
        this.isLiveProfile = isLiveProfile;
        this.hasCliProxyOverride = hasCliProxyOverride;
        this.activeStatus = activeStatus;
        this.onSavedLiveAsync = onSavedLiveAsync;
        this.chooseExportPath = chooseExportPath ?? ChooseExportPath;
        this.chooseImportPath = chooseImportPath ?? ChooseImportPath;
        this.confirm = confirm ?? (message => MessageBox.Show(this, message, "Proxy settings", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes);

        Text = "Proxy settings — Standard application proxy";
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        Width = 760;
        Height = 850;
        MinimumSize = new Size(550, 570);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 17, Padding = new Padding(16), AutoScroll = true };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 17; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        UpdateAvailabilityBanner();
        layout.Controls.Add(availabilityBanner, 0, 0);
        layout.SetColumnSpan(availabilityBanner, 2);

        void Field(string text, Control control, int row)
        {
            layout.Controls.Add(new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 8, 8, 4) }, 0, row);
            control.Margin = new Padding(0, 4, 0, 4);
            layout.Controls.Add(control, 1, row);
        }

        protocol.Items.AddRange([
            "No saved proxy (browser defaults)",
            "HTTP — Standard application proxy",
            "HTTPS — Standard application proxy",
            "SOCKS5h — Standard application proxy"
        ]);
        Field("Mode", protocol, 1);
        Field("Host", host, 2);
        Field("Port", port, 3);
        Field("Label", label, 4);
        layout.Controls.Add(authentication, 1, 5);
        Field("Username", username, 6);
        Field("Password", password, 7);
        layout.Controls.Add(credentialHint, 1, 8);

        clearCredentials.Click += (_, _) => { authentication.Checked = false; username.Clear(); password.Clear(); };
        layout.Controls.Add(clearCredentials, 1, 9);

        var transferButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        transferButtons.Controls.AddRange([export, import, new Label { AutoSize = true, Text = "Files are unencrypted and exclude credentials; imports only fill this editor." }]);
        export.Visible = import.Visible = transfer is not null;
        layout.Controls.Add(transferButtons, 0, 10);
        layout.SetColumnSpan(transferButtons, 2);

        var diagnosticWarning = new Label
        {
            Name = "ProxyTestWarning",
            AccessibleName = "Proxy test limitations",
            Dock = DockStyle.Fill,
            AutoSize = true,
            Text = "Tests the entered HTTP, HTTPS, or SOCKS5h endpoint and credentials directly with .NET socket transport and reports the exact HTTP/SOCKS status (e.g., 200 OK vs 407 Proxy Authentication Required). " +
                   "This does not test Chromium or prove OS-level isolation. Leave Diagnostic URL empty for a proxy-only handshake/authentication check, or enter a trusted HTTPS URL (or loopback HTTP URL) to verify end-to-end forwarding."
        };
        layout.Controls.Add(diagnosticWarning, 0, 11);
        layout.SetColumnSpan(diagnosticWarning, 2);

        Field("Diagnostic URL", diagnosticEndpoint, 12);
        var testButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        testButtons.Controls.AddRange([test, cancelTest]);
        layout.Controls.Add(testButtons, 1, 13);
        layout.Controls.Add(testResult, 0, 14);
        layout.SetColumnSpan(testResult, 2);
        layout.Controls.Add(feedback, 0, 15);
        layout.SetColumnSpan(feedback, 2);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.AddRange([cancel, save]);
        layout.Controls.Add(buttons, 0, 16);
        layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);

        var settings = currentSaved?.Settings;
        protocol.SelectedIndex = settings is null ? 0 : (int)settings.Protocol;
        if (settings is not null && settings.Protocol != ProxyProtocol.Direct)
        {
            host.Text = settings.Host;
            port.Value = settings.Port;
            label.Text = settings.Label;
            authentication.Checked = settings.AuthenticationRequired;
        }
        UpdateCredentialHint();

        protocol.SelectedIndexChanged += (_, _) => UpdateControls();
        authentication.CheckedChanged += (_, _) => UpdateControls();
        UpdateControls();
        AcceptButton = save;
        CancelButton = cancel;

        save.Click += async (_, _) => await SaveSettingsAsync();
        export.Click += async (_, _) => await ExportSaved();
        import.Click += async (_, _) => await ImportConfiguration();
        test.Click += async (_, _) => await TestEnteredProxyAsync();
        cancelTest.Click += (_, _) => testCancellation?.Cancel();
        FormClosing += (_, e) => { if (saving || testing || transferring) { e.Cancel = true; testCancellation?.Cancel(); } };
    }

    private void UpdateAvailabilityBanner()
    {
        if (isLiveProfile && hasCliProxyOverride)
        {
            availabilityBanner.Text =
                "Active status: Standard application proxy — no OS kill switch (CLI --dev-proxy-url override active for this session). " +
                "Saved changes update this profile's stored proxy configuration and require restarting the profile without --dev-proxy-url to take effect.";
            return;
        }
        if (isLiveProfile)
        {
            var statusSummary = activeStatus switch
            {
                { IsFailClosed: true, ErrorMessage: { } err } => $"Standard application proxy — fail-closed (traffic blocked: {err})",
                { IsActiveProxy: true } => activeStatus.ProxyModeText,
                _ => "Browser defaults (Standard application proxy — no OS kill switch ready)"
            };
            availabilityBanner.Text =
                $"Active status: {statusSummary}. " +
                "Changes saved here apply immediately in real time to all new connections via this profile's local loopback gateway without restarting Aegis Browser. " +
                "OS-level WFP kill-switch containment remains disabled.";
            return;
        }
        var closedSummary = currentSaved is not null && currentSaved.Settings.Protocol != ProxyProtocol.Direct
            ? $"Configured ({ProtocolDisplayName(currentSaved.Settings.Protocol)} {FormatEndpoint(currentSaved.Settings.Host, currentSaved.Settings.Port)}) — Standard application proxy — no OS kill switch"
            : "No saved proxy (browser defaults)";
        availabilityBanner.Text =
            $"Saved status: {closedSummary}. " +
            "Profiles launch directly using LoopbackProxyGateway in Standard application proxy — no OS kill switch mode (OS-level WFP containment remains disabled). " +
            "Because this profile is currently closed, saved changes take effect when launched (and can be switched in real time while running).";
    }

    private void UpdateCredentialHint()
    {
        credentialHint.Text = currentSaved?.Settings.CredentialId is not null && !importedConfiguration
            ? "A DPAPI-protected credential is saved for this endpoint. Leave both fields empty to keep it; enter both to replace it."
            : "Enter both fields to save a DPAPI-protected credential for this profile.";
    }

    private void UpdateControls()
    {
        var proxied = protocol.SelectedIndex > 0;
        host.Enabled = port.Enabled = label.Enabled = authentication.Enabled = proxied;
        username.Enabled = password.Enabled = proxied && authentication.Checked;
        test.Enabled = proxied && (transportTester is not null || (diagnostics is not null && currentSaved is not null && currentSaved.Settings.Protocol != ProxyProtocol.Direct)) &&
            !saving && !testing && !transferring;
        export.Enabled = transfer is not null && currentSaved is not null && currentSaved.Settings.Protocol != ProxyProtocol.Direct &&
            !saving && !testing && !transferring;
        import.Enabled = transfer is not null && !saving && !testing && !transferring;
    }

    private (ProxyDraft Draft, ProxyCredentials? Replacement) BuildDraftFromEditor()
    {
        var selected = (ProxyProtocol)protocol.SelectedIndex;
        if (selected == ProxyProtocol.Direct)
            return (new ProxyDraft(ProxyProtocol.Direct, "", 0, false, null, "", false), null);

        ProxyCredentials? replacement = null;
        Guid? credential = null;
        if (authentication.Checked)
        {
            if (importedConfiguration && (username.Text.Length == 0 || password.Text.Length == 0))
                throw new ArgumentException("Enter new credentials for the imported proxy configuration.");
            if (username.Text.Length > 0 || password.Text.Length > 0)
            {
                if (username.Text.Length == 0 || password.Text.Length == 0)
                    throw new ArgumentException("Enter both username and password for proxy authentication.");
                replacement = new ProxyCredentials(username.Text, password.Text);
                ProxyValidation.ValidateCredentialsForProtocol(selected, replacement);
            }
            else
            {
                credential = currentSaved?.Settings.AuthenticationRequired == true ? currentSaved.Settings.CredentialId : null;
            }
        }
        var draft = new ProxyDraft(selected, host.Text.Trim(), decimal.ToInt32(port.Value), authentication.Checked, credential, label.Text.Trim(), true);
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
                    ? "Switch this profile to browser-default networking immediately for all new connections? Any saved proxy credential for this profile will be removed. Continue?"
                    : "Remove the saved proxy and use browser-default networking? Any saved proxy credential for this profile will be removed. Continue?";
            }
            else if (isLiveProfile && hasCliProxyOverride)
            {
                prompt = "Save this proxy configuration for future launches? The active --dev-proxy-url CLI override remains in effect until this profile is restarted without --dev-proxy-url. Continue?";
            }
            else if (isLiveProfile)
            {
                prompt = $"Apply {ProtocolDisplayName(selected)} proxy {FormatEndpoint(draft.Host, draft.Port)} immediately in Standard application proxy — no OS kill switch mode? New connections will route through this proxy without OS-level containment. Continue?";
            }
            else
            {
                prompt = $"Save {ProtocolDisplayName(selected)} proxy {FormatEndpoint(draft.Host, draft.Port)} in Standard application proxy — no OS kill switch mode? When launched, this profile will route browser traffic through this proxy without OS-level containment. Continue?";
            }
            if (importedConfiguration && currentSaved?.Settings.CredentialId is not null)
                prompt += " Saving imported settings may replace or remove the current protected credential.";
            if ((selected != ProxyProtocol.Direct || (currentSaved is not null && currentSaved.Settings.Protocol != ProxyProtocol.Direct)) && !confirm(prompt))
                return;

            saving = true;
            SetBusy(true);
            feedback.Text = "Saving proxy settings…";
            var expectedRevision = currentSaved?.Revision ?? 0;
            var result = await Task.Run(() => editor.Save(profile, draft, expectedRevision, replacement));
            if (IsDisposed) return;

            currentSaved = result.Configuration;
            importedConfiguration = false;
            password.Clear();
            username.Clear();
            UpdateCredentialHint();

            if (onSavedLiveAsync is not null)
            {
                var liveResult = await onSavedLiveAsync(result.Configuration);
                if (IsDisposed) return;
                activeStatus = liveResult;
                UpdateAvailabilityBanner();
                if (liveResult.IsFailClosed)
                {
                    feedback.Text = "Saved proxy settings, but real-time activation failed (fail-closed — traffic blocked): " +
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
                        ? $"Applied {activeStatus?.ProxyModeText ?? "Standard application proxy — no OS kill switch"} immediately."
                        : $"Saved Standard application proxy — no OS kill switch ({ProtocolDisplayName(selected)} {FormatEndpoint(draft.Host, draft.Port)})."));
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
                testResult.Text = "Testing proxy using .NET transport…";
                var legacyResult = await Task.Run(() => diagnostics.TestAsync(profile, currentSaved, endpointText, legacyCts.Token));
                if (IsDisposed) return;
                var legacyIp = legacyResult.ReportedIp is null ? "" : " Endpoint-reported IP: " + legacyResult.ReportedIp + ".";
                testResult.Text = $"{legacyResult.Outcome} ({ProtocolDisplayName(legacyResult.Protocol)}, {legacyResult.Elapsed.TotalMilliseconds:0} ms). {legacyResult.Detail}{legacyIp}";
                return;
            }

            var enteredHost = host.Text.Trim();
            var enteredPort = decimal.ToInt32(port.Value);
            var enteredLabel = label.Text.Trim();
            ProxyCredentials? testCredentials = null;
            ProxyDraft testDraft;

            if (authentication.Checked)
            {
                if (username.Text.Length > 0 || password.Text.Length > 0)
                {
                    if (username.Text.Length == 0 || password.Text.Length == 0)
                        throw new ArgumentException("Enter both username and password to test proxy authentication.");
                    testCredentials = new ProxyCredentials(username.Text, password.Text);
                    ProxyValidation.ValidateCredentialsForProtocol(selected, testCredentials);
                    testDraft = new ProxyDraft(selected, enteredHost, enteredPort, true, Guid.NewGuid(), enteredLabel, true);
                }
                else
                {
                    if (importedConfiguration)
                        throw new ArgumentException("Enter new credentials for the imported proxy configuration before testing.");
                    if (currentSaved?.Settings.AuthenticationRequired != true || currentSaved.Settings.CredentialId is not Guid savedId)
                        throw new ArgumentException("Enter both username and password to test proxy authentication.");
                    if (currentSaved.Settings.Protocol != selected || currentSaved.Settings.Port != enteredPort ||
                        !string.Equals(currentSaved.Settings.Host, enteredHost, StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("Enter credentials again when testing a changed proxy endpoint.");
                    if (credentialVault is null)
                        throw new IOException("Saved proxy credentials cannot be loaded in this context; enter username and password to test.");
                    testCredentials = credentialVault.Read(profile.Id, savedId);
                    ProxyValidation.ValidateCredentialsForProtocol(selected, testCredentials);
                    testDraft = currentSaved.Settings;
                }
            }
            else
            {
                testDraft = new ProxyDraft(selected, enteredHost, enteredPort, false, null, enteredLabel, true);
            }

            ProxyValidation.Validate(testDraft);
            var hasDiagnosticUrl = !string.IsNullOrWhiteSpace(endpointText);
            if (hasDiagnosticUrl)
                _ = ProxyTransportTester.ValidateEndpoint(endpointText);

            using var cancellation = new CancellationTokenSource();
            testCancellation = cancellation;
            testing = true;
            SetBusy(true);
            testResult.Text = $"Testing {ProtocolDisplayName(selected)} proxy {FormatEndpoint(enteredHost, enteredPort)}…";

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
            var ip = result.ReportedIp is null ? "" : " Endpoint-reported IP: " + result.ReportedIp + ".";
            testResult.Text = $"{result.Outcome} ({ProtocolDisplayName(result.Protocol)}, {result.Elapsed.TotalMilliseconds:0} ms): {result.Detail}{ip}";
        }
        catch (OperationCanceledException) { if (!IsDisposed) testResult.Text = "The transport test was canceled."; }
        catch (ArgumentException ex) { if (!IsDisposed) testResult.Text = ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!IsDisposed) testResult.Text = "Could not test proxy: " + ex.Message;
        }
        finally
        {
            testing = false;
            testCancellation = null;
            if (!IsDisposed) SetBusy(false);
        }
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
            transferring = true; SetBusy(true); feedback.Text = "Exporting saved proxy…";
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
            transferring = true; SetBusy(true); feedback.Text = "Validating proxy configuration…";
            var preview = await Task.Run(() => transfer.Preview(path));
            if (IsDisposed) return;
            var auth = preview.AuthenticationRequired ? "Authentication is required; enter new credentials before saving." : "No credentials are included.";
            var endpoint = FormatEndpoint(preview.Host, preview.Port);
            if (!confirm($"Load {ProtocolDisplayName(preview.Protocol)} proxy {endpoint} into this editor? {auth} " +
                "Nothing is saved yet. The checksum does not prove who created the file."))
            { feedback.Text = "Proxy import canceled; no settings changed."; return; }
            protocol.SelectedIndex = (int)preview.Protocol;
            host.Text = preview.Host;
            port.Value = preview.Port;
            label.Text = preview.Label;
            authentication.Checked = preview.AuthenticationRequired;
            username.Clear();
            password.Clear();
            importedConfiguration = true;
            credentialHint.Text = "Imported files never contain credentials. Enter new credentials if authentication is required.";
            feedback.Text = "Imported values loaded for review. Save to apply them; no profile settings changed yet.";
            UpdateControls();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { if (!IsDisposed) feedback.Text = "Could not import proxy: " + ex.Message; }
        finally { transferring = false; if (!IsDisposed) SetBusy(false); }
    }

    private void SetBusy(bool busy)
    {
        protocol.Enabled = !busy;
        clearCredentials.Enabled = !busy;
        save.Enabled = cancel.Enabled = !busy;
        diagnosticEndpoint.Enabled = !busy;
        cancelTest.Enabled = testing;
        if (busy) export.Enabled = import.Enabled = false;
        if (busy) test.Enabled = false;
        if (busy) host.Enabled = port.Enabled = label.Enabled = authentication.Enabled = username.Enabled = password.Enabled = false;
        else UpdateControls();
    }
}
