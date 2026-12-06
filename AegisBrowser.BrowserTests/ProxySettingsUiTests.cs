using System.Drawing;
using System.Windows.Forms;
using AegisBrowser;
using AegisBrowser.Core;

namespace AegisBrowser.BrowserTests;

#if !PROXY_SETTINGS_STANDALONE
internal static partial class Program
{
    private static async Task ProxySettingsUi(string root, ProfileRepository profiles, Form owner)
    {
        T Control<T>(Control parent, string name) where T : Control => parent.Controls.Find(name, true).OfType<T>().Single();
        Check(Control<Button>(owner, "EditProxyDraft").AccessibleName == "Edit saved proxy settings", "dashboard exposes an accessible proxy-settings action");

        var grid = Control<DataGridView>(owner, "ProfileGrid");
        await ProxySettingsUiVerification.RunAllAsync(
            root,
            profiles,
            owner,
            Check,
            Wait,
            onProfileSavedAsync: async profile =>
            {
                await Wait(() => grid.Rows.Cast<DataGridViewRow>().Any(row =>
                    (row.Tag as DashboardProfile)?.Slug == profile.Slug &&
                    (row.Tag as DashboardProfile)?.ProxyState == SavedProxyState.StandardProxy), "dashboard standard proxy status");
                var configuredRow = grid.Rows.Cast<DataGridViewRow>().Single(row => (row.Tag as DashboardProfile)?.Slug == profile.Slug);
                Check((configuredRow.Cells["SavedProxy"].Value as string)?.Contains("no OS kill switch", StringComparison.OrdinalIgnoreCase) == true &&
                    (configuredRow.Tag as DashboardProfile)?.CanLaunch == true, "dashboard renders standard application proxy and allows launch");
            },
            onProfileResetToDirectAsync: async profile =>
            {
                await Wait(() => grid.Rows.Cast<DataGridViewRow>().Any(row =>
                    (row.Tag as DashboardProfile)?.Slug == profile.Slug &&
                    (row.Tag as DashboardProfile)?.ProxyState == SavedProxyState.BrowserDefaults), "dashboard browser-default status");
                Check(grid.Rows.Cast<DataGridViewRow>().Single(row => (row.Tag as DashboardProfile)?.Slug == profile.Slug).Cells["SavedProxy"].Value as string == "Browser defaults",
                    "dashboard refreshes saved proxy status after draft removal");
            });
    }
}
#endif

internal static class ProxySettingsUiVerification
{
    public static async Task RunAllAsync(
        string root,
        ProfileRepository profiles,
        Form? owner,
        Action<bool, string> check,
        Func<Func<bool>, string, Task> wait,
        Func<ProfileDefinition, Task>? onProfileSavedAsync = null,
        Func<ProfileDefinition, Task>? onProfileResetToDirectAsync = null)
    {
        T Find<T>(Control parent, string name) where T : Control => parent.Controls.Find(name, true).OfType<T>().Single();

        void ShowModelessForTest(Form dialog)
        {
            if (owner is not null)
            {
                dialog.Show(owner);
            }
            else
            {
                dialog.ShowInTaskbar = false;
                dialog.StartPosition = FormStartPosition.Manual;
                dialog.Location = new Point(-32000, -32000);
                dialog.Show();
            }
        }

        var profile = profiles.Create("ui-proxy");
        var proxyRepository = new ProxyRepository(root);
        var vault = new ProxyCredentialVault(root);
        var editor = new ProxyConfigurationEditor(root, proxyRepository, vault);

        // 1. Compact layout, zero scrolling, pinned footer, collapsible Advanced toggle, and Quick paste formats.
        using (var declined = new ProxySettingsForm(editor, profile, null, _ => false))
        {
            ShowModelessForTest(declined);

            var bodyScroll = Find<Panel>(declined, "ProxyBodyScroll");
            var footer = Find<Panel>(declined, "ProxyFooterPanel");
            var saveBtn = Find<Button>(declined, "SaveProxyDraft");
            var cancelBtn = Find<Button>(declined, "CancelProxyDraft");
            var protocolBox = Find<ComboBox>(declined, "ProxyProtocol");
            var hostBox = Find<TextBox>(declined, "ProxyHost");
            var portBox = Find<NumericUpDown>(declined, "ProxyPort");
            var userBox = Find<TextBox>(declined, "ProxyUsername");
            var passBox = Find<TextBox>(declined, "ProxyPassword");
            var togglePass = Find<Button>(declined, "ToggleProxyPassword");
            var clearCreds = Find<Button>(declined, "ClearProxyCredentials");
            var quickPaste = Find<TextBox>(declined, "ProxyQuickPaste");
            var quickHint = Find<Label>(declined, "ProxyQuickPasteHint");
            var advToggle = Find<Button>(declined, "ToggleProxyAdvanced");
            var advPanel = Find<TableLayoutPanel>(declined, "ProxyAdvancedPanel");

            var dpiScale = declined.DeviceDpi / 96.0;
            check(declined.ClientSize.Width >= (int)Math.Floor(740 * dpiScale),
                "dialog default width provides ample room so the window title does not truncate");
            check(!bodyScroll.VerticalScroll.Visible, "compact default ProxySettingsForm layout requires zero vertical scrolling");
            check(footer.Dock == DockStyle.Bottom && footer.Contains(saveBtn) && footer.Contains(cancelBtn),
                "Cancel and Save buttons are pinned in a fixed bottom footer panel");
            check(protocolBox.Items.Cast<string>().SequenceEqual(["No proxy (direct)", "HTTP", "HTTPS", "SOCKS5h"]),
                "Mode dropdown uses concise labels: No proxy (direct), HTTP, HTTPS, SOCKS5h");
            portBox.Value = 65535;
            check(ReferenceEquals(hostBox.Parent, portBox.Parent) &&
                  hostBox.Parent is TableLayoutPanel { ColumnCount: 3 } &&
                  portBox.Width >= (int)Math.Floor(100 * dpiScale),
                "Host and Port share a single row and Port NumericUpDown is wide enough for 5-digit ports like 65535 without clipping");
            portBox.Value = 8080;
            check(!advPanel.Visible && advToggle.Text == "Advanced \u25b8",
                "Advanced panel is collapsed by default");

            // Expand Advanced ▸ -> check Diagnostic URL placeholder, single-line label (no mid-word wrap), and technical note.
            advToggle.PerformClick();
            check(advPanel.Visible && advToggle.Text == "Advanced \u25be",
                "clicking Advanced toggle expands secondary options");
            var diagLabel = Find<Label>(declined, "ProxyDiagnosticEndpointLabel");
            var diagBox = Find<TextBox>(declined, "ProxyDiagnosticEndpoint");
            var techNote = Find<Label>(declined, "ProxyTestWarning");
            check(diagLabel.Text == "Diagnostic URL" && diagLabel.Height < diagLabel.Font.Height * 2,
                "Diagnostic URL label stays on a single line without wrapping mid-word");
            check(diagBox.PlaceholderText == "https://api.ipify.org",
                "Diagnostic URL uses clear https://api.ipify.org placeholder");
            check(techNote.Text.Contains("LoopbackProxyGateway", StringComparison.Ordinal) &&
                  techNote.Text.Contains("WFP", StringComparison.Ordinal) &&
                  techNote.Text.Contains(".NET", StringComparison.Ordinal) &&
                  techNote.Text.Contains("does not test Chromium", StringComparison.Ordinal),
                "Advanced technical note explains LoopbackProxyGateway, disabled OS-level WFP containment, and .NET socket test scope");
            check(!bodyScroll.VerticalScroll.Visible,
                "expanding Advanced resizes dialog cleanly without requiring scrollbars on standard displays");

            advToggle.PerformClick();
            check(!advPanel.Visible && advToggle.Text == "Advanced \u25b8",
                "clicking Advanced toggle again collapses the Advanced panel");

            // Quick paste auto-detection and parsing checks (never exposing plaintext credentials in hints or files).
            quickPaste.Text = "  proxy.example:8080  ";
            check(protocolBox.SelectedIndex == (int)ProxyProtocol.Http &&
                  hostBox.Text == "proxy.example" &&
                  portBox.Value == 8080 &&
                  userBox.Text == "" &&
                  passBox.Text == "" &&
                  quickHint.Visible &&
                  quickHint.Text.Contains("HTTP", StringComparison.Ordinal),
                "Quick paste trims whitespace and parses host:port as HTTP by default");

            quickPaste.Text = "secure.example:1001";
            check(protocolBox.SelectedIndex == (int)ProxyProtocol.Https && portBox.Value == 1001,
                "Quick paste auto-detects port 1001 as HTTPS");

            quickPaste.Text = "socks-alt.example:1002";
            check(protocolBox.SelectedIndex == (int)ProxyProtocol.Socks5 && portBox.Value == 1002,
                "Quick paste auto-detects port 1002 as SOCKS5h");

            var complexPass = "p@ss_w0rd:with:colons_99";
            quickPaste.Text = $"  gate.example:1080:my_user_01:{complexPass}  ";
            check(protocolBox.SelectedIndex == (int)ProxyProtocol.Socks5 &&
                  hostBox.Text == "gate.example" &&
                  portBox.Value == 1080 &&
                  userBox.Text == "my_user_01" &&
                  passBox.Text == complexPass &&
                  !quickHint.Text.Contains("my_user_01", StringComparison.Ordinal) &&
                  !quickHint.Text.Contains(complexPass, StringComparison.Ordinal),
                "Quick paste parses host:port:user:pass with underscores/colons/@ in password and never echoes secrets in the hint");

            quickPaste.Text = "acct_user:sec:ret_1@http-gate.example:3128";
            check(protocolBox.SelectedIndex == (int)ProxyProtocol.Http &&
                  hostBox.Text == "http-gate.example" &&
                  portBox.Value == 3128 &&
                  userBox.Text == "acct_user" &&
                  passBox.Text == "sec:ret_1",
                "Quick paste parses user:pass@host:port with colons in password");

            quickPaste.Text = "socks5h://tor_user:tor_pass:123@127.0.0.1:9050";
            check(protocolBox.SelectedIndex == (int)ProxyProtocol.Socks5 &&
                  hostBox.Text == "127.0.0.1" &&
                  portBox.Value == 9050 &&
                  userBox.Text == "tor_user" &&
                  passBox.Text == "tor_pass:123",
                "Quick paste parses socks5h://user:pass@host:port on non-default port");

            quickPaste.Text = "ftp://invalid.example:21";
            check(quickHint.Visible && quickHint.Text.Contains("Unsupported scheme", StringComparison.Ordinal) &&
                  hostBox.Text == "127.0.0.1" && editor.Load(profile) is null,
                "invalid Quick paste input displays inline validation hint without persisting or corrupting fields");

            // Show/Hide password toggle and direct optional auth (no "Requires username and password" checkbox needed).
            check(userBox.Enabled && passBox.Enabled && !clearCreds.Visible,
                "Username and Password are directly usable in proxy modes and Clear saved credentials is hidden when none exist");
            check(passBox.UseSystemPasswordChar && togglePass.Text == "Show", "Password is masked by default");
            togglePass.PerformClick();
            check(!passBox.UseSystemPasswordChar && togglePass.Text == "Hide", "Show button reveals password characters");
            togglePass.PerformClick();
            check(passBox.UseSystemPasswordChar && togglePass.Text == "Show", "Hide button re-masks password characters");

            // Declining save leaves profile untouched.
            userBox.Clear();
            passBox.Clear();
            protocolBox.SelectedIndex = (int)ProxyProtocol.Http;
            hostBox.Text = "proxy.example";
            portBox.Value = 8080;
            saveBtn.PerformClick();
            check(declined.Visible && editor.Load(profile) is null, "declining a proxy change leaves the profile unchanged");

            // Incomplete credentials (username only) blocked without saving.
            protocolBox.SelectedIndex = (int)ProxyProtocol.Socks5;
            userBox.Text = "ui-fixture-user";
            passBox.Text = "";
            saveBtn.PerformClick();
            check(Find<Label>(declined, "ProxyFeedback").Text.Contains("username and password", StringComparison.OrdinalIgnoreCase) &&
                  editor.Load(profile) is null,
                "incomplete SOCKS5h authentication is not saved");
            declined.Close();
        }

        // 2. Save authenticated proxy via Quick paste and verify DPAPI storage + no plaintext leakage on disk.
        using (var form = new ProxySettingsForm(editor, profile, null, _ => true))
        {
            ShowModelessForTest(form);
            var banner = Find<Label>(form, "ProxyAvailability");
            check(banner.Text.Contains("Direct (no proxy)", StringComparison.Ordinal) &&
                  banner.Text.Contains("Standard application proxy \u2014 no OS kill switch", StringComparison.Ordinal) &&
                  Find<TextBox>(form, "ProxyPassword").UseSystemPasswordChar,
                "compact 1-line status banner discloses Direct state, Standard application proxy — no OS kill switch, and masks password");

            Find<TextBox>(form, "ProxyQuickPaste").Text = "proxy.example:8080:ui-fixture-user:ui-fixture-password";
            Find<Button>(form, "SaveProxyDraft").PerformClick();
            await wait(() => form.IsDisposed || !form.Visible, "proxy settings save");
        }

        var saved = editor.Load(profile) ?? throw new Exception("Proxy settings did not persist.");
        var secret = saved.Settings.CredentialId ?? throw new Exception("Proxy credential reference is missing.");
        check(saved.Settings.Protocol == ProxyProtocol.Http &&
              saved.Settings.Host == "proxy.example" &&
              saved.Settings.Port == 8080 &&
              saved.Settings.AuthenticationRequired &&
              vault.Read(profile.Id, secret).Password == "ui-fixture-password",
            "Quick paste + Save stores DPAPI-protected, profile-scoped credentials");

        var credentialBlobPath = Path.Combine(root, ProxyCredentialVault.DirectoryName, profile.Id.ToString("N"), secret.ToString("N") + ".bin");
        var rawBlobText = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(credentialBlobPath));
        check(!rawBlobText.Contains("ui-fixture-user", StringComparison.Ordinal) &&
              !rawBlobText.Contains("ui-fixture-password", StringComparison.Ordinal),
            "DPAPI credential file never stores plaintext Quick paste credentials");

        if (onProfileSavedAsync is not null)
            await onProfileSavedAsync(profile);

        using (var lease = new ProfileLease(BrowserPolicy.ProfilePath(root, profile.Slug)))
        {
            proxyRepository.EnsureRuntimeReady(profile, lease);
            check(true, "saved proxy passes runtime readiness");
        }

        // 3. Import/Export inside collapsible Advanced panel.
        await ProxyConfigurationTransferUi(root, profiles, ShowModelessForTest, editor, proxyRepository, profile, saved, secret, check, wait);

        // 4. Test connection button, plain-language result formatting, Cancel test, and Clear saved credentials visibility.
        var diagnostics = new FakeProxySavedDiagnostics();
        using (var form = new ProxySettingsForm(editor, profile, saved, _ => true, diagnostics))
        {
            ShowModelessForTest(form);
            check(Find<Button>(form, "ClearProxyCredentials").Visible,
                "Clear saved credentials button is shown when saved DPAPI credentials exist");

            var endpoint = Find<TextBox>(form, "ProxyDiagnosticEndpoint");
            var test = Find<Button>(form, "TestSavedProxy");
            check(test.Text == "Test connection", "prominent Test connection button is displayed");

            endpoint.Text = "http://example.invalid/ip";
            test.PerformClick();
            check(diagnostics.Calls == 0 && Find<Label>(form, "ProxyTestResult").Text.Contains("HTTPS", StringComparison.Ordinal),
                "invalid endpoint does not start a diagnostic");

            Find<TextBox>(form, "ProxyHost").Text = "unsaved.example";
            endpoint.Text = "https://example.invalid/ip";
            test.PerformClick();
            await wait(() => test.Enabled && Find<Label>(form, "ProxyTestResult").Text.Contains("203.0.113.42", StringComparison.Ordinal), "saved proxy preflight result");
            check(diagnostics.Calls == 1 &&
                  diagnostics.LastConfiguration == saved &&
                  diagnostics.LastEndpoint == endpoint.Text &&
                  Find<Label>(form, "ProxyTestResult").Text.StartsWith("Connected (", StringComparison.Ordinal),
                "Test connection formats plain-language Connected (...) result with reported IP");

            diagnostics.WaitForCancellation = true;
            test.PerformClick();
            await wait(() => diagnostics.Calls == 2 && Find<Button>(form, "CancelProxyTest").Enabled && Find<Button>(form, "CancelProxyTest").Visible, "proxy diagnostic starts");
            Find<Button>(form, "CancelProxyTest").PerformClick();
            await wait(() => test.Enabled && Find<Label>(form, "ProxyTestResult").Text.Contains("canceled", StringComparison.OrdinalIgnoreCase), "proxy diagnostic cancellation");
            check(Find<TextBox>(form, "ProxyHost").Text == "unsaved.example" && !Find<Button>(form, "CancelProxyTest").Visible,
                "canceling a diagnostic hides Cancel test and preserves unsaved editor input");
            form.Close();
        }

        // 5. Verify Clear saved credentials removes DPAPI secret while keeping proxy mode, then verify stale-revision guard & Direct reset.
        var clearProfile = profiles.Create("ui-proxy-clear-creds");
        var clearSaved = editor.Save(
            clearProfile,
            new ProxyDraft(ProxyProtocol.Socks5, "socks.example", 1080, true, Guid.NewGuid(), "", true),
            0,
            new ProxyCredentials("clear-user", "clear-pass")).Configuration;
        var clearSecret = clearSaved.Settings.CredentialId!.Value;
        using (var clearForm = new ProxySettingsForm(editor, clearProfile, clearSaved, _ => true))
        {
            ShowModelessForTest(clearForm);
            var clearBtn = Find<Button>(clearForm, "ClearProxyCredentials");
            check(clearBtn.Visible, "Clear saved credentials button appears for authenticated saved profile");
            clearBtn.PerformClick();
            check(!clearBtn.Visible && Find<Label>(clearForm, "ProxyCredentialHint").Text.Contains("removed", StringComparison.OrdinalIgnoreCase),
                "clicking Clear saved credentials hides action and shows removal hint");
            Find<Button>(clearForm, "SaveProxyDraft").PerformClick();
            await wait(() => clearForm.IsDisposed || !clearForm.Visible, "save after clearing credentials");
        }
        var afterClear = editor.Load(clearProfile)!;
        check(!afterClear.Settings.AuthenticationRequired &&
              afterClear.Settings.CredentialId is null &&
              !File.Exists(Path.Combine(root, ProxyCredentialVault.DirectoryName, clearProfile.Id.ToString("N"), clearSecret.ToString("N") + ".bin")),
            "Clear saved credentials removes DPAPI secret on save while keeping the proxy endpoint");

        using (var stale = new ProxySettingsForm(editor, profile, saved, _ => true))
        {
            ShowModelessForTest(stale);
            var direct = new ProxyDraft(ProxyProtocol.Direct, "", 0, false, null, "", false);
            var removed = editor.Save(profile, direct, saved.Revision, null);
            check(removed.CleanupWarning is null && !File.Exists(Path.Combine(root, ProxyCredentialVault.DirectoryName,
                profile.Id.ToString("N"), secret.ToString("N") + ".bin")), "explicit browser defaults remove the protected credential");
            Find<TextBox>(stale, "ProxyLabel").Text = "stale draft";
            Find<Button>(stale, "SaveProxyDraft").PerformClick();
            await wait(() => Find<Label>(stale, "ProxyFeedback").Text.Contains("changed", StringComparison.OrdinalIgnoreCase), "stale proxy edit warning");
            check(stale.Visible && Find<TextBox>(stale, "ProxyLabel").Text == "stale draft", "stale proxy editor preserves input without overwriting");
            stale.Close();
        }

        using (var lease = new ProfileLease(BrowserPolicy.ProfilePath(root, profile.Slug)))
        {
            proxyRepository.EnsureRuntimeReady(profile, lease);
            check(proxyRepository.Get(profile, lease)?.Settings.Protocol == ProxyProtocol.Direct, "explicit browser defaults restore startup readiness");
        }

        if (onProfileResetToDirectAsync is not null)
            await onProfileResetToDirectAsync(profile);

        await VerifyBulkProxyDialogUiAsync(root, profiles, ShowModelessForTest, editor, vault, check, wait);
        await VerifyBulkProfileCreateDialogUiAsync(root, profiles, ShowModelessForTest, editor, vault, check, wait);
    }

    private static async Task VerifyBulkProfileCreateDialogUiAsync(
        string root,
        ProfileRepository profiles,
        Action<Form> showModeless,
        ProxyConfigurationEditor proxyEditor,
        ProxyCredentialVault vault,
        Action<bool, string> check,
        Func<Func<bool>, string, Task> wait)
    {
        T Find<T>(Control parent, string name) where T : Control => parent.Controls.Find(name, true).OfType<T>().Single();

        var existing = profiles.Create(new ProfileDraft("rs-2", "Preexisting RS 2", "untouched", [], []));
        var bulkCreateService = new ProfileBulkCreateService(root, profiles, proxyEditor);

        var allowConfirm = false;
        var lastPrompt = "";
        using (var form = new ProfileBulkCreateForm(bulkCreateService, prompt => { lastPrompt = prompt; return allowConfirm; }))
        {
            showModeless(form);
            var dpiScale = form.DeviceDpi / 96.0;

            var footer = Find<Panel>(form, "BulkCreateFooterPanel");
            var startBtn = Find<Button>(form, "StartBulkCreate");
            var cancelBtn = Find<Button>(form, "CancelBulkCreate");
            var prefixBox = Find<TextBox>(form, "BulkSlugPrefix");
            var startNum = Find<NumericUpDown>(form, "BulkStartNumber");
            var countNum = Find<NumericUpDown>(form, "BulkProfileCount");
            var displayPrefix = Find<TextBox>(form, "BulkDisplayNamePrefix");
            var compatCheck = Find<CheckBox>(form, "BulkWebCompatibility");
            var qaToggle = Find<Button>(form, "ToggleBulkRegionalQa");
            var qaPanel = Find<TableLayoutPanel>(form, "BulkRegionalQaPanel");
            var proxyInput = Find<TextBox>(form, "BulkCreateProxyList");
            var proxyStatus = Find<Label>(form, "BulkCreateProxyStatus");
            var grid = Find<DataGridView>(form, "BulkCreatePreviewGrid");

            check(footer.Dock == DockStyle.Bottom && footer.Contains(startBtn) && footer.Contains(cancelBtn),
                "Bulk create dialog pins Create profiles and Cancel buttons in a fixed bottom footer");
            check(prefixBox.Text == "rs-" && startNum.Value == 1 && countNum.Value == 10 &&
                  countNum.Minimum == 1 && countNum.Maximum == 100 &&
                  startNum.Width >= (int)Math.Floor(100 * dpiScale) &&
                  countNum.Width >= (int)Math.Floor(100 * dpiScale),
                "Bulk create dialog defaults to rs-, Start=1, Count=10 (1-100) with DPI-safe NumericUpDown widths");
            check(!qaPanel.Visible && qaToggle.Text == "Regional QA defaults \u25b8" && grid.Rows.Count == 10,
                "Bulk create dialog starts with Regional QA collapsed and previews rs-1 through rs-10");

            // Expand Regional QA defaults ▸ and verify single-line labels and QA fields.
            qaToggle.PerformClick();
            var qaAcceptLabel = Find<Label>(form, "BulkQaAcceptLanguageLabel");
            check(qaPanel.Visible && qaToggle.Text == "Regional QA defaults \u25be" &&
                  qaAcceptLabel.Height < qaAcceptLabel.Font.Height * 2,
                "expanding Regional QA defaults reveals QA controls without mid-word label wrapping");

            countNum.Value = 4;
            displayPrefix.Text = "RS ";
            compatCheck.Checked = true;
            Find<TextBox>(form, "BulkQaTimezoneId").Text = "America/New_York";
            Find<TextBox>(form, "BulkQaLocale").Text = "en-US";
            Find<TextBox>(form, "BulkQaAcceptLanguage").Text = "en-US,en;q=0.9";
            Find<TextBox>(form, "BulkQaLatitude").Text = "40.7128";
            Find<TextBox>(form, "BulkQaLongitude").Text = "-74.0060";

            check(grid.Rows.Count == 4 &&
                  grid.Rows[0].Cells["Slug"].Value as string == "rs-1" &&
                  grid.Rows[0].Cells["DisplayName"].Value as string == "RS 1" &&
                  (grid.Rows[1].Cells["Status"].Value as string)?.Contains("Exists", StringComparison.Ordinal) == true,
                "Bulk create live preview shows generated slugs/names and flags existing slugs for safe skipping");

            var secret = "bulk_create_sec:ret_1";
            proxyInput.Text = $"bc1.example:8080\r\n  bc3.example:1080:bc_user:{secret}  ";
            check(proxyStatus.Text.Contains("Warning: 2 proxy line(s) for 3 new profile(s) being created", StringComparison.Ordinal),
                "Bulk create warns when optional 1-to-1 proxy line count does not match new profiles being created");

            var previewDump = string.Join(" | ", grid.Rows.Cast<DataGridViewRow>()
                .SelectMany(r => r.Cells.Cast<DataGridViewCell>().Select(c => c.Value?.ToString() ?? "")));
            check(!previewDump.Contains("bc_user", StringComparison.Ordinal) &&
                  !previewDump.Contains(secret, StringComparison.Ordinal),
                "Bulk create preview grid redacts usernames and passwords");

            // Declining mismatch prompt creates nothing.
            allowConfirm = false;
            startBtn.PerformClick();
            check(lastPrompt.Contains("Proxy count mismatch", StringComparison.Ordinal) &&
                  profiles.GetBySlug("rs-1") is null,
                "declining Bulk create proxy mismatch confirmation leaves profiles uncreated");

            // Confirming creates rs-1, rs-3, rs-4 (skipping rs-2), saves Web compatibility + QA + DPAPI proxies, and closes dialog.
            allowConfirm = true;
            startBtn.PerformClick();
            await wait(() => form.IsDisposed || !form.Visible, "Bulk create dialog completes and closes");

            var summary = form.ResultSummary!;
            check(summary.CreatedCount == 3 && summary.SkippedCount == 1 && summary.FailedCount == 0,
                "Bulk create summary reports exact created and skipped counts");
            check(profiles.GetBySlug("rs-2")?.Notes == "untouched",
                "Bulk create skips existing profile without overwriting metadata");

            var createdRs1 = profiles.GetBySlug("rs-1")!;
            var createdRs3 = profiles.GetBySlug("rs-3")!;
            var createdRs4 = profiles.GetBySlug("rs-4")!;
            var rs3Dir = BrowserPolicy.ProfilePath(root, "rs-3");
            check(new PrivacySettingsStore(rs3Dir).Load().Mode == PrivacyMode.WebCompatibility &&
                  new QaRegionalSettingsStore(rs3Dir).Load().QaTimezoneId == "America/New_York" &&
                  proxyEditor.Load(createdRs1)?.Settings.Host == "bc1.example" &&
                  proxyEditor.Load(createdRs3)?.Settings.CredentialId is Guid bcCred &&
                  vault.Read(createdRs3.Id, bcCred).Password == secret &&
                  proxyEditor.Load(createdRs4) is null,
                "Bulk create applies Web compatibility, Regional QA defaults, and 1-to-1 DPAPI proxies to newly created profiles");
        }
    }

    private static async Task VerifyBulkProxyDialogUiAsync(
        string root,
        ProfileRepository profiles,
        Action<Form> showModeless,
        ProxyConfigurationEditor editor,
        ProxyCredentialVault vault,
        Action<bool, string> check,
        Func<Func<bool>, string, Task> wait)
    {
        T Find<T>(Control parent, string name) where T : Control => parent.Controls.Find(name, true).OfType<T>().Single();

        var p1 = profiles.Create("ui-bulk-1");
        var p2 = profiles.Create("ui-bulk-2");
        var p3 = profiles.Create("ui-bulk-3");
        var service = new ProxyBulkDrafts(editor);

        var allowConfirm = false;
        string lastPrompt = "";
        using (var bulkForm = new ProxyBulkDraftForm(service, [p1, p2, p3], prompt => { lastPrompt = prompt; return allowConfirm; }))
        {
            showModeless(bulkForm);
            await wait(() => Find<Button>(bulkForm, "ApplyBulkProxy").Enabled, "initial bulk preview loaded");

            var dpiScale = bulkForm.DeviceDpi / 96.0;
            var footer = Find<Panel>(bulkForm, "BulkProxyFooterPanel");
            var applyBtn = Find<Button>(bulkForm, "ApplyBulkProxy");
            var closeBtn = Find<Button>(bulkForm, "CloseBulkProxy");
            var previewBtn = Find<Button>(bulkForm, "PreviewBulkProxy");
            var portBox = Find<NumericUpDown>(bulkForm, "BulkProxyPort");
            var resultsBox = Find<TextBox>(bulkForm, "BulkProxyResults");

            check(footer.Dock == DockStyle.Bottom && footer.Contains(applyBtn) && footer.Contains(closeBtn),
                "Bulk proxy dialog pins Apply and Cancel buttons in a fixed bottom footer");
            portBox.Value = 65535;
            check(portBox.Width >= (int)Math.Floor(100 * dpiScale),
                "Bulk proxy Port NumericUpDown accommodates 5-digit ports without clipping");

            // Mode 1: Quick paste shared proxy with per-profile DPAPI credentials.
            Find<TextBox>(bulkForm, "BulkProxyQuickPaste").Text = "shared-gate.example:1080:shared_u:shared_p:1";
            check(Find<ComboBox>(bulkForm, "BulkProxyMode").SelectedIndex == 2 &&
                  Find<TextBox>(bulkForm, "BulkProxyHost").Text == "shared-gate.example" &&
                  portBox.Value == 1080 &&
                  Find<TextBox>(bulkForm, "BulkProxyUsername").Text == "shared_u",
                "Bulk single-proxy mode Quick paste fills Mode, Host, Port, and credentials");

            allowConfirm = true;
            applyBtn.PerformClick();
            await wait(() => resultsBox.Text.Contains("ui-bulk-1 \u2014 Succeeded", StringComparison.Ordinal) &&
                             resultsBox.Text.Contains("ui-bulk-3 \u2014 Succeeded", StringComparison.Ordinal),
                "Bulk shared authenticated proxy apply");
            var s1 = editor.Load(p1)!;
            var s2 = editor.Load(p2)!;
            check(s1.Settings.CredentialId is Guid sc1 && s2.Settings.CredentialId is Guid sc2 && sc1 != sc2 &&
                  vault.Read(p1.Id, sc1).Password == "shared_p:1",
                "Bulk shared mode stores distinct DPAPI credentials per profile");

            // Mode 2: 1-to-1 multi-line list mode + live preview grid + count mismatch confirmation.
            previewBtn.PerformClick();
            await wait(() => applyBtn.Enabled, "Bulk re-preview before 1-to-1 mode");

            Find<RadioButton>(bulkForm, "BulkAssignListMode").Checked = true;
            var listInput = Find<TextBox>(bulkForm, "BulkProxyListInput");
            var countStatus = Find<Label>(bulkForm, "BulkListCountStatus");
            var grid = Find<DataGridView>(bulkForm, "BulkProxyPreviewGrid");

            var secretPass = "sec_p@ss:colon_77";
            listInput.Text = $"line1.example:8080\r\n  line2.example:1080:line2_user:{secretPass}  ";
            check(countStatus.Text.Contains("Warning: 2 proxy line(s) for 3 selected profiles", StringComparison.Ordinal),
                "Bulk 1-to-1 mode warns immediately when line count does not match profile count");
            check(grid.Rows.Count == 3 &&
                  grid.Rows[0].Cells["Mode"].Value as string == "HTTP" &&
                  grid.Rows[0].Cells["Endpoint"].Value as string == "line1.example:8080" &&
                  grid.Rows[0].Cells["Auth"].Value as string == "None" &&
                  grid.Rows[1].Cells["Mode"].Value as string == "SOCKS5h" &&
                  grid.Rows[1].Cells["Endpoint"].Value as string == "line2.example:1080" &&
                  grid.Rows[1].Cells["Auth"].Value as string == "Present" &&
                  grid.Rows[2].Cells["Status"].Value?.ToString()?.Contains("unchanged", StringComparison.OrdinalIgnoreCase) == true,
                "Bulk 1-to-1 live preview table maps Profile -> Mode / Host:Port / Auth / Parse status");

            var allCellsText = string.Join(" | ", grid.Rows.Cast<DataGridViewRow>()
                .SelectMany(r => r.Cells.Cast<DataGridViewCell>().Select(c => c.Value?.ToString() ?? "")));
            check(!allCellsText.Contains("line2_user", StringComparison.Ordinal) &&
                  !allCellsText.Contains(secretPass, StringComparison.Ordinal),
                "Bulk 1-to-1 preview table never echoes plaintext usernames or passwords");

            // Declining mismatch prompt leaves profiles untouched.
            allowConfirm = false;
            applyBtn.PerformClick();
            check(lastPrompt.Contains("Line count mismatch", StringComparison.Ordinal) &&
                  editor.Load(p1)?.Settings.Host == "shared-gate.example",
                "declining count-mismatch confirmation prevents misalignment and leaves profiles unchanged");

            // Accepting mismatch prompt assigns first 2 profiles 1-to-1 and leaves 3rd unchanged.
            allowConfirm = true;
            applyBtn.PerformClick();
            await wait(() => resultsBox.Text.Contains("ui-bulk-1 \u2014 Succeeded", StringComparison.Ordinal) &&
                             resultsBox.Text.Contains("ui-bulk-2 \u2014 Succeeded", StringComparison.Ordinal) &&
                             resultsBox.Text.Contains("ui-bulk-3 \u2014 Canceled", StringComparison.Ordinal),
                "confirmed count-mismatch 1-to-1 apply");
            var m1 = editor.Load(p1)!;
            var m2 = editor.Load(p2)!;
            var m3 = editor.Load(p3)!;
            check(m1.Settings.Host == "line1.example" && !m1.Settings.AuthenticationRequired &&
                  m2.Settings.Host == "line2.example" && m2.Settings.CredentialId is Guid mc2 &&
                  vault.Read(p2.Id, mc2).Password == secretPass &&
                  m3.Settings.Host == "shared-gate.example",
                "confirmed 1-to-1 count mismatch assigns first N profiles with DPAPI credentials and preserves remaining profiles");

            bulkForm.Close();
        }

        // Partial error reporting in GUI when middle profile holds an active lease in another window.
        using (var externalLease = new ProfileLease(BrowserPolicy.ProfilePath(root, p2.Slug)))
        using (var partialForm = new ProxyBulkDraftForm(service, [p1, p2, p3], _ => true))
        {
            showModeless(partialForm);
            var applyBtn = Find<Button>(partialForm, "ApplyBulkProxy");
            var resultsBox = Find<TextBox>(partialForm, "BulkProxyResults");
            await wait(() => applyBtn.Enabled, "partial-error bulk preview loaded");

            Find<RadioButton>(partialForm, "BulkAssignListMode").Checked = true;
            var grid = Find<DataGridView>(partialForm, "BulkProxyPreviewGrid");
            Find<TextBox>(partialForm, "BulkProxyListInput").Text =
                "part1.example:8080:u1:p1\r\npart2.example:8080:u2:p2\r\nsocks5h://u3:p3@part3.example:1080";
            check((grid.Rows[1].Cells["Status"].Value as string)?.Contains("Skipped:", StringComparison.Ordinal) == true,
                "Bulk 1-to-1 preview flags currently running external profile as skipped");

            applyBtn.PerformClick();
            await wait(() => resultsBox.Text.Contains("ui-bulk-1 \u2014 Succeeded", StringComparison.Ordinal) &&
                             resultsBox.Text.Contains("ui-bulk-2 \u2014 Failed", StringComparison.Ordinal) &&
                             resultsBox.Text.Contains("ui-bulk-3 \u2014 Succeeded", StringComparison.Ordinal),
                "Bulk 1-to-1 partial error reporting completes");
            check(editor.Load(p1)?.Settings.Host == "part1.example" &&
                  editor.Load(p3)?.Settings.Host == "part3.example",
                "Bulk 1-to-1 applies healthy profiles while skipping and reporting locked running profiles");
            partialForm.Close();
        }
    }

    private static async Task ProxyConfigurationTransferUi(
        string root,
        ProfileRepository profiles,
        Action<Form> showModeless,
        ProxyConfigurationEditor editor,
        ProxyRepository repository,
        ProfileDefinition source,
        ProxyConfiguration saved,
        Guid sourceSecret,
        Action<bool, string> check,
        Func<Func<bool>, string, Task> wait)
    {
        T Find<T>(Control parent, string name) where T : Control => parent.Controls.Find(name, true).OfType<T>().Single();
        var transfer = new ProxyConfigurationTransfer(root, repository);
        var file = Path.Combine(Path.GetTempPath(), "aegis-ui-proxy-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            using (var form = new ProxySettingsForm(editor, source, saved, _ => true, transfer: transfer,
                chooseExportPath: () => file, chooseImportPath: () => file))
            {
                showModeless(form);
                // Expand Advanced ▸ to access Import/Export buttons.
                Find<Button>(form, "ToggleProxyAdvanced").PerformClick();
                check(Find<Button>(form, "ExportSavedProxy").AccessibleName == "Export saved proxy configuration" &&
                    Find<Button>(form, "ImportProxyConfiguration").AccessibleName == "Preview and load proxy configuration",
                    "proxy configuration transfer controls are accessible inside Advanced");
                Find<Button>(form, "ExportSavedProxy").PerformClick();
                await wait(() => Find<Label>(form, "ProxyFeedback").Text.Contains("exported", StringComparison.OrdinalIgnoreCase), "saved proxy export");
                var text = File.ReadAllText(file);
                check(!text.Contains("ui-fixture-user", StringComparison.Ordinal) && !text.Contains("ui-fixture-password", StringComparison.Ordinal) &&
                    !text.Contains(sourceSecret.ToString("D"), StringComparison.OrdinalIgnoreCase), "proxy export contains no source credential or reference");
                Find<Button>(form, "ImportProxyConfiguration").PerformClick();
                await wait(() => Find<Label>(form, "ProxyFeedback").Text.Contains("loaded for review", StringComparison.OrdinalIgnoreCase), "same-profile proxy import preview");
                Find<Button>(form, "SaveProxyDraft").PerformClick();
                await wait(() => Find<Label>(form, "ProxyFeedback").Text.Contains("Enter new credentials", StringComparison.OrdinalIgnoreCase), "same-profile imported credentials required");
                check(editor.Load(source) == saved, "imported settings never silently reuse an existing credential even for the same profile");
                form.Close();
            }

            var target = profiles.Create("ui-proxy-import");
            var allow = false;
            using (var form = new ProxySettingsForm(editor, target, null, _ => allow, transfer: transfer,
                chooseExportPath: () => file, chooseImportPath: () => file))
            {
                showModeless(form);
                Find<Button>(form, "ToggleProxyAdvanced").PerformClick();
                Find<ComboBox>(form, "ProxyProtocol").SelectedIndex = (int)ProxyProtocol.Http;
                Find<TextBox>(form, "ProxyHost").Text = "unsaved.example";
                Find<Button>(form, "ImportProxyConfiguration").PerformClick();
                await wait(() => Find<Label>(form, "ProxyFeedback").Text.Contains("canceled", StringComparison.OrdinalIgnoreCase), "proxy import declined");
                check(Find<TextBox>(form, "ProxyHost").Text == "unsaved.example" && editor.Load(target) is null,
                    "declining proxy import leaves editor input and target unchanged");
                allow = true;
                Find<Button>(form, "ImportProxyConfiguration").PerformClick();
                await wait(() => Find<Label>(form, "ProxyFeedback").Text.Contains("loaded for review", StringComparison.OrdinalIgnoreCase), "proxy import preview accepted");
                check(Find<Label>(form, "ProxyCredentialHint").Text.Contains("enter username and password", StringComparison.OrdinalIgnoreCase) &&
                    Find<TextBox>(form, "ProxyUsername").Text.Length == 0 &&
                    Find<TextBox>(form, "ProxyPassword").Text.Length == 0 &&
                    editor.Load(target) is null,
                    "import preserves authentication requirement without applying settings or importing credentials");
                Find<Button>(form, "SaveProxyDraft").PerformClick();
                await wait(() => Find<Label>(form, "ProxyFeedback").Text.Contains("Enter new credentials", StringComparison.OrdinalIgnoreCase), "imported proxy requires credentials");
                check(editor.Load(target) is null, "missing imported credentials leave the target configuration unchanged");
                Find<TextBox>(form, "ProxyUsername").Text = "import-fixture-user";
                Find<TextBox>(form, "ProxyPassword").Text = "import-fixture-password";
                Find<Button>(form, "SaveProxyDraft").PerformClick();
                await wait(() => form.IsDisposed || !form.Visible, "imported proxy saved with new credentials");
            }

            var imported = editor.Load(target) ?? throw new Exception("Imported proxy did not persist.");
            var vault = new ProxyCredentialVault(root);
            check(imported.Settings.AuthenticationRequired && imported.Settings.CredentialId is Guid importedSecret && importedSecret != sourceSecret &&
                vault.Read(target.Id, importedSecret).Username == "import-fixture-user" && vault.Read(source.Id, sourceSecret).Username == "ui-fixture-user",
                "import creates a separate protected credential without sharing the source secret");
            using (var lease = new ProfileLease(BrowserPolicy.ProfilePath(root, target.Slug)))
            {
                repository.EnsureRuntimeReady(target, lease);
                check(true, "imported proxy passes runtime readiness");
            }
            _ = editor.Save(target, new ProxyDraft(ProxyProtocol.Direct, "", 0, false, null, "", false), imported.Revision, null);
        }
        finally { if (File.Exists(file)) File.Delete(file); }
    }

    private sealed class FakeProxySavedDiagnostics : IProxySavedDiagnostics
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);
        public bool WaitForCancellation { get; set; }
        public ProxyConfiguration? LastConfiguration { get; private set; }
        public string? LastEndpoint { get; private set; }
        public async Task<ProxyTransportResult> TestAsync(ProfileDefinition profile, ProxyConfiguration expected, string endpoint, CancellationToken cancellation)
        {
            LastConfiguration = expected; LastEndpoint = endpoint;
            Interlocked.Increment(ref calls);
            if (WaitForCancellation) await Task.Delay(Timeout.Infinite, cancellation);
            return new(expected.Settings.Protocol, ProxyTransportOutcome.Connected, DateTimeOffset.UtcNow,
                TimeSpan.FromMilliseconds(1), "203.0.113.42", "Fixture result.");
        }
    }
}
