using AegisBrowser.Core;

namespace AegisBrowser;

// This editor stores intent for the explicitly selected synthetic profile only.
// It never starts a network connection or changes a live browser environment.
internal sealed class SyntheticProxySettingsForm : Form
{
    private readonly SyntheticProxySettings settings;
    private ProxyConfiguration? original;
    private readonly ComboBox protocol = new() { Name = "SyntheticProxyProtocol", AccessibleName = "Proxy type", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly TextBox host = new() { Name = "SyntheticProxyHost", AccessibleName = "Proxy hostname or IP", Dock = DockStyle.Fill, MaxLength = 253 };
    private readonly NumericUpDown port = new() { Name = "SyntheticProxyPort", AccessibleName = "Proxy port", Dock = DockStyle.Fill, Minimum = 1, Maximum = 65535, Value = 8080 };
    private readonly CheckBox auth = new() { Name = "SyntheticProxyAuth", AccessibleName = "Proxy requires authentication", Text = "Requires authentication", AutoSize = true };
    private readonly TextBox username = new() { Name = "SyntheticProxyUsername", AccessibleName = "New proxy username", Dock = DockStyle.Fill, MaxLength = 512 };
    private readonly TextBox password = new() { Name = "SyntheticProxyPassword", AccessibleName = "New proxy password", Dock = DockStyle.Fill, MaxLength = 4096, UseSystemPasswordChar = true };
    private readonly Label status = new() { Name = "SyntheticProxyStatus", AccessibleName = "Proxy settings status", Dock = DockStyle.Fill, AutoSize = true };
    private readonly Button save = new() { Name = "SyntheticProxySave", AccessibleName = "Save proxy configuration", Text = "Save", AutoSize = true };
    private readonly Button remove = new() { Name = "SyntheticProxyRemove", AccessibleName = "Remove saved proxy configuration", Text = "Remove saved proxy", AutoSize = true };
    private readonly Button test = new() { Name = "SyntheticProxyTest", Text = "Test connection", AccessibleName = "Test proxy connection", AutoSize = true };
    private readonly Button apply = new() { Name = "SyntheticProxyApply", Text = "Apply", AccessibleName = "Apply proxy", AutoSize = true };
    private readonly Button disconnect = new() { Name = "SyntheticProxyDisconnect", Text = "Disconnect", AccessibleName = "Disconnect proxy", AutoSize = true };
    private readonly Func<ProxyConfiguration, Task<string>>? testAction;
    private readonly Func<ProxyConfiguration, Task<string>>? applyAction;
    private readonly Func<Task<string>>? disconnectAction;
    private readonly Func<Task<bool>>? prepareChange;
    private bool busy;
    private bool dirty;
    internal ProxyConfiguration? SavedConfiguration { get; private set; }

    internal SyntheticProxySettingsForm(SyntheticProxySettings settings, string profileName,
        Func<ProxyConfiguration, Task<string>>? testAction = null,
        Func<ProxyConfiguration, Task<string>>? applyAction = null, Func<Task<string>>? disconnectAction = null,
        Func<Task<bool>>? prepareChange = null)
    {
        this.settings = settings ?? throw new ArgumentNullException(nameof(settings));
        this.testAction = testAction; this.applyAction = applyAction; this.disconnectAction = disconnectAction;
        this.prepareChange = prepareChange;
        original = settings.Load();
        Text = "Synthetic profile proxy settings";
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(620, 590);
        MinimumSize = new Size(440, 400);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 11, Padding = new Padding(16), AutoScroll = true };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 11; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var notice = new Label { AutoSize = true, Dock = DockStyle.Fill, AccessibleName = "Proxy settings scope",
            Text = "Synthetic profile: " + profileName + ". Saved settings do not apply to a running browser. Routing and network containment are not verified." };
        layout.Controls.Add(notice, 0, 0); layout.SetColumnSpan(notice, 2);
        void Field(string text, Control control, int row)
        {
            layout.Controls.Add(new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 8, 12, 4) }, 0, row);
            control.Margin = new Padding(0, 4, 0, 4); layout.Controls.Add(control, 1, row);
        }
        protocol.Items.AddRange(["HTTP", "HTTPS", "SOCKS5"]);
        protocol.SelectedIndex = original?.Settings.Protocol switch { ProxyProtocol.Https => 1, ProxyProtocol.Socks5 => 2, _ => 0 };
        if (original?.Settings.Protocol is not (null or ProxyProtocol.Direct))
        {
            host.Text = original!.Settings.Host;
            port.Value = original.Settings.Port;
            auth.Checked = original.Settings.AuthenticationRequired;
        }
        Field("Type", protocol, 1); Field("Host", host, 2); Field("Port", port, 3);
        layout.Controls.Add(auth, 1, 4); Field("Username", username, 5); Field("Password", password, 6);
        var hint = new Label { AutoSize = true, Dock = DockStyle.Fill, AccessibleName = "Credential replacement instructions",
            Text = "Leave both fields empty to retain credentials for the same endpoint. Enter both to replace them." };
        layout.Controls.Add(hint, 0, 7); layout.SetColumnSpan(hint, 2);
        layout.Controls.Add(status, 0, 8); layout.SetColumnSpan(status, 2);
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        actions.Controls.AddRange([save, remove, test, apply, disconnect]);
        layout.Controls.Add(actions, 0, 9); layout.SetColumnSpan(actions, 2);
        var close = new Button { Text = "Close", AccessibleName = "Close proxy settings", AutoSize = true, DialogResult = DialogResult.Cancel };
        layout.Controls.Add(close, 1, 10);
        Controls.Add(layout);
        CancelButton = close;
        auth.CheckedChanged += (_, _) => UpdateControls();
        protocol.SelectedIndexChanged += (_, _) => MarkDirty();
        host.TextChanged += (_, _) => MarkDirty();
        port.ValueChanged += (_, _) => MarkDirty();
        auth.CheckedChanged += (_, _) => MarkDirty();
        username.TextChanged += (_, _) => MarkDirty();
        password.TextChanged += (_, _) => MarkDirty();
        save.Click += async (_, _) => await SaveAsync(removeConfiguration: false);
        remove.Click += async (_, _) => await SaveAsync(removeConfiguration: true);
        test.Click += async (_, _) => await RunActionAsync(testAction);
        apply.Click += async (_, _) => await RunActionAsync(applyAction);
        disconnect.Click += async (_, _) => await RunDisconnectAsync();
        FormClosing += (_, e) => { if (busy) e.Cancel = true; };
        status.Text = original?.Settings.Protocol is null or ProxyProtocol.Direct ? "No proxy configured. Route not verified." : "Proxy configured. Route not verified.";
        UpdateControls();
    }

    private void UpdateControls()
    {
        username.Enabled = password.Enabled = auth.Checked && !busy;
        protocol.Enabled = host.Enabled = port.Enabled = auth.Enabled = save.Enabled = remove.Enabled = !busy;
        test.Enabled = !busy && !dirty && testAction is not null && original?.Settings.Protocol is not (null or ProxyProtocol.Direct);
        apply.Enabled = !busy && !dirty && applyAction is not null && original?.Settings.Protocol is not (null or ProxyProtocol.Direct);
        disconnect.Enabled = !busy && disconnectAction is not null;
    }

    private void MarkDirty()
    {
        dirty = true;
        if (!busy) status.Text = "Unsaved changes. Save before testing or applying this configuration.";
        UpdateControls();
    }

    private async Task RunActionAsync(Func<ProxyConfiguration, Task<string>>? action)
    {
        if (busy || dirty || action is null || original is null || original.Settings.Protocol == ProxyProtocol.Direct) return;
        busy = true; UpdateControls();
        try { status.Text = await action(original); }
        catch (Exception) { if (!IsDisposed) status.Text = "Proxy operation failed; routing remains blocked or unchanged."; }
        finally { busy = false; if (!IsDisposed) UpdateControls(); }
    }

    private async Task RunDisconnectAsync()
    {
        if (busy || disconnectAction is null) return;
        busy = true; UpdateControls();
        try { status.Text = await disconnectAction(); }
        catch (Exception) { if (!IsDisposed) status.Text = "Proxy disconnect incomplete; routing remains blocked."; }
        finally { busy = false; if (!IsDisposed) UpdateControls(); }
    }

    private async Task SaveAsync(bool removeConfiguration)
    {
        if (busy) return;
        try
        {
            ProxyCredentials? replacement = null;
            ProxyDraft draft;
            if (removeConfiguration)
            {
                if (MessageBox.Show(this, "Remove the saved proxy and its credential? This does not change a running browser.",
                    "Remove synthetic proxy", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                draft = new(ProxyProtocol.Direct, "", 0, false, null, "", false);
            }
            else
            {
                if (auth.Checked && (username.Text.Length != 0 || password.Text.Length != 0))
                    replacement = new ProxyCredentials(username.Text, password.Text);
                var oldCredential = auth.Checked && replacement is null ? original?.Settings.CredentialId : null;
                var selected = protocol.SelectedIndex switch { 0 => ProxyProtocol.Http, 1 => ProxyProtocol.Https, 2 => ProxyProtocol.Socks5, _ => throw new ArgumentException("Select a proxy type.") };
                draft = new(selected, host.Text.Trim(), decimal.ToInt32(port.Value), auth.Checked, oldCredential, "Synthetic proxy", true);
            }
            ProxyValidation.Validate(replacement is null ? draft : draft with { CredentialId = Guid.NewGuid() });
            busy = true; UpdateControls(); status.Text = "Saving synthetic proxy configuration…";
            if (prepareChange is not null && !await prepareChange())
            { status.Text = "Proxy shutdown incomplete; configuration was not changed."; return; }
            var result = await Task.Run(() => settings.Save(draft, original?.Revision ?? 0, replacement));
            if (IsDisposed) return;
            original = SavedConfiguration = result.Configuration;
            username.Clear(); password.Clear();
            dirty = false;
            status.Text = result.CleanupWarning ?? (removeConfiguration ? "Saved proxy removed; running browser unchanged." : "Proxy configured. Route not verified; running browser unchanged.");
        }
        catch (ArgumentException) { if (!IsDisposed) status.Text = "Invalid settings or credentials. Check the endpoint and enter both credentials when required."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
        { if (!IsDisposed) status.Text = "Could not save the synthetic proxy. Confirm the profile lease and re-enter credentials after changing the endpoint."; }
        finally { busy = false; if (!IsDisposed) UpdateControls(); }
    }
}
