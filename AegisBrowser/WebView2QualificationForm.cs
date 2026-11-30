using AegisBrowser.Core;

namespace AegisBrowser;

// A deliberately limited application shell, not a separate executable or fixture.
internal sealed class WebView2QualificationForm : Form
{
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    private readonly Label status = new() { Dock = DockStyle.Bottom, Height = 28, Text = "Initializing" };
    private readonly Label storageStatus = new() { Dock = DockStyle.Bottom, Height = 28, Text = "Synthetic storage probe not run", AccessibleName = "Synthetic storage probe result" };
    private readonly Label loopbackStatus = new() { Dock = DockStyle.Bottom, Height = 28, Text = "Loopback checks not run", AccessibleName = "Loopback fixture result" };
    private readonly SemaphoreSlim closeGate = new(1, 1);
    private readonly WebView2Diagnostics journal = new(1024);
    private int nextHostId;
    private readonly string folder;
    private readonly ProfileLease lease;
    private bool closing;
    private bool closeComplete;

    internal WebView2QualificationForm(Guid profileId)
    {
        Text = "Aegis Browser — WebView2 synthetic qualification only";
        Width = 1100; Height = 750;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        WebView2ProfilePaths.CheckExistingDirectoryChain(local);
        var root = Path.Combine(local, "AegisBrowser-WebView2-Qualification");
        Directory.CreateDirectory(root);
        WebView2ProfilePaths.CheckExistingDirectoryChain(root);
        folder = WebView2ProfilePaths.FolderFor(root, profileId);
        Directory.CreateDirectory(folder);
        WebView2ProfilePaths.CheckExistingDirectoryChain(folder);
        lease = new ProfileLease(folder);
        try
        {
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 42, AutoSize = false };
            void Button(string text, Action action) { var b = new Button { Text = text, AutoSize = true }; b.Click += (_, _) => action(); bar.Controls.Add(b); }
            Button("Back", () => Current?.Back());
            Button("Forward", () => Current?.Forward());
            Button("Reload", () => Current?.Reload());
            Button("Stop", () => Current?.Stop());
            Button("Page 1", () => Current?.Navigate(WebView2QualificationPolicy.First));
            Button("Page 2", () => Current?.Navigate(WebView2QualificationPolicy.Second));
            Button("New tab", () => _ = AddTabAsync());
            Button("Close tab", () => _ = CloseSelectedAsync());
            Button("Hold next resource", () =>
            {
                if (Current?.ArmNextResourceHold() != true) status.Text = "Resource hold unavailable.";
            });
            Button("Release held resource", () =>
            {
                if (Current?.ReleaseHeldResource() != true) status.Text = "No synthetic resource is held.";
            });
            Button("Diagnostics", () =>
            {
                var entries = journal.Snapshot();
                MessageBox.Show(this, string.Join(Environment.NewLine, entries.Select(x =>
                    $"{x.Sequence}: {x.TimestampUtc:O} ticks={x.MonotonicTicks} tab={x.HostId} " +
                    $"thread={x.ManagedThreadId}/{x.OwnerThreadId} work={x.Operations}/{x.Deferrals} " +
                    $"navigation={x.ObservedNavigations} {x.Kind} {(x.ErrorCode is int code ? $"0x{code:X8}" : "")}")),
                    "Sanitized lifecycle observations");
            });
            var storageBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, AutoSize = false };
            var marker = new TextBox { Width = 270, Text = Guid.NewGuid().ToString("D"), AccessibleName = "Synthetic storage marker" };
            storageBar.Controls.Add(marker);
            void StorageButton(string text, WebView2StorageProbe.Operation operation)
            {
                var button = new Button { Text = text, AutoSize = true, AccessibleName = text };
                button.Click += async (_, _) =>
                {
                    if (!Guid.TryParseExact(marker.Text, "D", out var id) || id == Guid.Empty)
                    { storageStatus.Text = "Enter a nonempty synthetic GUID."; return; }
                    var host = Current;
                    if (host is null || closing) { storageStatus.Text = "Storage probe unavailable."; return; }
                    button.Enabled = false;
                    try
                    {
                        storageStatus.Text = "Synthetic storage probe running";
                        var outcome = await host.ProbeStorageAsync(operation, id, TimeSpan.FromSeconds(25));
                        if (IsDisposed || storageStatus.IsDisposed) return;
                        storageStatus.Text = outcome.Report is null
                            ? "Storage probe: " + outcome.Status
                            : "Storage probe: " + outcome.Status + " " + string.Join("; ", outcome.Report.Observations.Select(x =>
                                x.Mechanism + "=" + x.Status + (x.Matches is bool match ? ",matches=" + match : "")));
                    }
                    catch (Exception) { if (!IsDisposed) storageStatus.Text = "Storage probe failed."; }
                    finally { if (!button.IsDisposed) button.Enabled = true; }
                };
                storageBar.Controls.Add(button);
            }
            StorageButton("Write synthetic storage", WebView2StorageProbe.Operation.Write);
            StorageButton("Inspect synthetic storage", WebView2StorageProbe.Operation.Inspect);
            void LoopbackButton(string text, bool tls)
            {
                var button = new Button { Text = text, AutoSize = true, AccessibleName = text };
                button.Click += (_, _) => { if (!closing) Current?.NavigateLoopback(tls); };
                storageBar.Controls.Add(button);
            }
            LoopbackButton("Loopback HTTP", false);
            LoopbackButton("Loopback HTTPS invalid cert", true);
            Controls.Add(tabs); Controls.Add(storageBar); Controls.Add(bar); Controls.Add(loopbackStatus); Controls.Add(storageStatus); Controls.Add(status);
            tabs.SelectedIndexChanged += (_, _) => UpdateStatus();
            Shown += (_, _) => _ = AddTabAsync();
            FormClosing += OnClosing;
        }
        catch { lease.Dispose(); throw; }
    }

    private WebView2QualificationHost? Current => tabs.SelectedTab?.Tag as WebView2QualificationHost;
    private void UpdateStatus()
    {
        if (IsDisposed) return;
        var host = Current;
        status.Text = host is null ? "No tab" : host.Status + " | Synthetic pages only; no network containment claim.";
        loopbackStatus.Text = host?.LoopbackSummary ?? "Loopback checks not run";
    }
    private async Task AddTabAsync()
    {
        if (closing || closeComplete) return;
        var page = new TabPage("Initializing");
        var host = new WebView2QualificationHost(folder, journal, ++nextHostId);
        page.Tag = host;
        host.Changed += () =>
        {
            if (page.IsDisposed || IsDisposed) return;
            page.Text = host.Title;
            if (tabs.SelectedTab == page) UpdateStatus();
        };
        page.Controls.Add(host.View); tabs.TabPages.Add(page); tabs.SelectedTab = page;
        await host.InitializeAsync();
    }
    private async Task<bool> ClosePageAsync(TabPage page)
    {
        if (page.Tag is not WebView2QualificationHost host) return false;
        if (!await host.CloseAsync()) { status.Text = host.Status; return false; }
        tabs.TabPages.Remove(page); page.Dispose();
        return true;
    }
    private async Task CloseSelectedAsync()
    {
        if (closing || closeComplete) return;
        await closeGate.WaitAsync();
        try { if (!closing && tabs.SelectedTab is { } page) await ClosePageAsync(page); }
        finally { closeGate.Release(); }
    }
    private async void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (closeComplete) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        await closeGate.WaitAsync();
        try
        {
            foreach (var page in tabs.TabPages.Cast<TabPage>().ToArray())
                if (!await ClosePageAsync(page)) { closing = false; return; }
            lease.Dispose();
            // This qualification-only stream contains enum names, timestamps,
            // thread IDs and counts; it does not contain page data or paths.
            // Failure to collect observations must not prevent lease release.
            try
            {
                foreach (var record in journal.Snapshot())
                    Console.WriteLine("QUALIFICATION_EVENT " + System.Text.Json.JsonSerializer.Serialize(record));
            }
            catch (Exception) { }
            closeComplete = true;
            BeginInvoke((Action)Close);
        }
        catch (Exception) { closing = false; status.Text = "Shutdown incomplete; close the window again to retry."; }
        finally { closeGate.Release(); }
    }
}
