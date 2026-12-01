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
    private readonly WebView2Diagnostics journal;
    private readonly WebView2Scenario? scenario;
    private readonly bool storageQualification;
    private readonly bool storageInPrivate;
    private readonly int ownerThread = Environment.CurrentManagedThreadId;
    private WebView2Scenario? actualScenario;
    private bool scenarioPreconditions;
    private bool injectedFailureObserved;
    private bool scenarioObservedIncomplete;
    private bool scenarioSummaryEmitted;
    private long emittedSequence;
    private int nextHostId;
    private readonly string folder;
    private readonly WebView2ProfileReservation reservation;
    private bool closing;
    private bool closeComplete;

    internal WebView2QualificationForm(Guid profileId, WebView2Scenario? scenario = null, bool storageQualification = false, bool storageInPrivate = false)
    {
        this.scenario = scenario;
        this.storageQualification = storageQualification;
        this.storageInPrivate = storageInPrivate;
        journal = new WebView2Diagnostics(1024, profileId, scenario);
        Text = "Aegis Browser — WebView2 synthetic qualification only";
        Width = 1100; Height = 750;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var root = Path.Combine(local, "AegisBrowser-WebView2-Qualification");
        reservation = WebView2ProfileReservation.Acquire(root, profileId);
        folder = reservation.Folder;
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
            if (scenario is not null)
                Button("Release scenario barriers", () =>
                {
                    foreach (var page in tabs.TabPages.Cast<TabPage>())
                        (page.Tag as WebView2QualificationHost)?.ReleaseScenarioBarrier();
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
                button.Enabled = storageQualification;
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
                    finally { if (!button.IsDisposed) button.Enabled = storageQualification; }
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
            Shown += (_, _) => { if (scenario is null) _ = AddTabAsync(); else _ = RunScenarioAsync(); };
            FormClosing += OnClosing;
            FormClosed += (_, _) =>
            {
                journal.Add(WebView2Diagnostics.Event.FormClosed, ownerThreadId: ownerThread);
                if (scenario is not null && !scenarioSummaryEmitted)
                    EmitScenarioSummary(closeComplete && scenarioPreconditions && !scenarioObservedIncomplete ? "COMPLETED" : "INCOMPLETE");
                EmitNewEvents();
            };
        }
        catch { reservation.Dispose(); throw; }
    }

    private WebView2QualificationHost? Current => tabs.SelectedTab?.Tag as WebView2QualificationHost;
    private void UpdateStatus()
    {
        if (IsDisposed) return;
        var host = Current;
        status.Text = host is null ? "No tab" : host.Status + " | Synthetic pages only; no network containment claim.";
        loopbackStatus.Text = host?.LoopbackSummary ?? "Loopback checks not run";
    }
    private async Task<WebView2QualificationHost?> AddTabAsync(bool injectFailure = false)
    {
        if (closing || closeComplete) return null;
        var page = new TabPage("Initializing");
        var host = new WebView2QualificationHost(folder, journal, ++nextHostId,
            storageQualification: storageQualification, injectInitializationFailure: injectFailure, storageInPrivate: storageInPrivate);
        page.Tag = host;
        host.Changed += () =>
        {
            if (page.IsDisposed || IsDisposed) return;
            page.Text = host.Title;
            if (tabs.SelectedTab == page) UpdateStatus();
        };
        page.Controls.Add(host.View); tabs.TabPages.Add(page); tabs.SelectedTab = page;
        await host.InitializeAsync();
        return host;
    }
    private async Task<bool> ClosePageAsync(TabPage page)
    {
        if (page.Tag is not WebView2QualificationHost host) { scenarioObservedIncomplete = true; return false; }
        if (!await host.CloseAsync()) { scenarioObservedIncomplete = true; status.Text = host.Status; return false; }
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
        journal.Add(closing ? WebView2Diagnostics.Event.FormCloseRepeated : WebView2Diagnostics.Event.FormCloseRequested,
            ownerThreadId: ownerThread);
        if (closing) return;
        closing = true;
        await closeGate.WaitAsync();
        try
        {
            foreach (var page in tabs.TabPages.Cast<TabPage>().ToArray())
                if (!await ClosePageAsync(page)) { closing = false; return; }
            reservation.Dispose();
            closeComplete = true;
            BeginInvoke((Action)Close);
        }
        catch (Exception) { scenarioObservedIncomplete = true; closing = false; status.Text = "Shutdown incomplete; close the window again to retry."; }
        finally { closeGate.Release(); }
    }

    internal void RecordMessageLoopReturned()
    {
        journal.Add(WebView2Diagnostics.Event.MessageLoopReturned, ownerThreadId: ownerThread);
        journal.Add(WebView2Diagnostics.Event.ProcessExitIntent, Environment.ExitCode, ownerThreadId: ownerThread);
        if (scenario is not null && !scenarioSummaryEmitted) EmitScenarioSummary("INCOMPLETE");
        EmitNewEvents();
    }

    private void EmitNewEvents()
    {
        try
        {
            foreach (var record in journal.Snapshot())
            {
                if (record.Sequence <= emittedSequence) continue;
                Console.WriteLine("QUALIFICATION_EVENT " + System.Text.Json.JsonSerializer.Serialize(record));
                emittedSequence = record.Sequence;
            }
        }
        catch (Exception) { }
    }

    private void EmitScenarioSummary(string outcome)
    {
        if (scenario is null || scenarioSummaryEmitted) return;
        scenarioSummaryEmitted = true;
        journal.Add(outcome == "COMPLETED" ? WebView2Diagnostics.Event.ScenarioCompleted : WebView2Diagnostics.Event.ScenarioIncomplete,
            ownerThreadId: ownerThread);
        try
        {
            Console.WriteLine("QUALIFICATION_SCENARIO " + System.Text.Json.JsonSerializer.Serialize(new
            {
                requestedScenario = scenario.Value.ToString(), actualScenario = actualScenario?.ToString(),
                preconditionsVerified = scenarioPreconditions, scenarioOutcome = outcome,
                injectedFailure = injectedFailureObserved
            }));
        }
        catch (Exception) { }
        EmitNewEvents();
    }

    private async Task RunScenarioAsync()
    {
        journal.Add(WebView2Diagnostics.Event.ScenarioRequested, ownerThreadId: ownerThread);
        EmitNewEvents();
        try
        {
            bool inject = scenario == WebView2Scenario.PartialInitializationFailure;
            var first = await AddTabAsync(inject).WaitAsync(TimeSpan.FromSeconds(30));
            var second = await AddTabAsync().WaitAsync(TimeSpan.FromSeconds(30));
            if (first is null || second is null ||
                first.LifecyclePhase != (inject ? WebView2Lifecycle.Phase.Failed : WebView2Lifecycle.Phase.Ready) ||
                (inject && !first.InjectedInitializationFailureObserved) ||
                second.LifecyclePhase != WebView2Lifecycle.Phase.Ready)
                throw new InvalidOperationException("Scenario initialization precondition not met.");
            // Wait without blocking the STA until the observed initial synthetic
            // navigations have completed and tracked work is idle. These managed
            // observations are not a claim of native browser quiescence.
            var idleDeadline = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                var firstIdle = inject || first.ScenarioNavigationSettled;
                var firstCounts = first.ScenarioCounts;
                var secondCounts = second.ScenarioCounts;
                if (firstIdle && second.ScenarioNavigationSettled && firstCounts.Operations == 0 && firstCounts.Deferrals == 0 &&
                    secondCounts.Operations == 0 && secondCounts.Deferrals == 0) break;
                if (idleDeadline.Elapsed >= TimeSpan.FromSeconds(20))
                    throw new TimeoutException("Scenario managed-work precondition was not observed.");
                await Task.Delay(50);
            }
            injectedFailureObserved = inject;
            if (scenario is WebView2Scenario.OnePending or WebView2Scenario.BothPending or WebView2Scenario.RepeatedClose or WebView2Scenario.DrainTimeout)
                if (!first.AcquireScenarioBarrier()) throw new InvalidOperationException("First barrier unavailable.");
            if (scenario == WebView2Scenario.BothPending && !second.AcquireScenarioBarrier())
                throw new InvalidOperationException("Second barrier unavailable.");
            if (scenario is WebView2Scenario.OnePending or WebView2Scenario.BothPending or WebView2Scenario.RepeatedClose or WebView2Scenario.DrainTimeout)
                if (!first.ScenarioBarrierPending) throw new InvalidOperationException("First barrier not held.");
            if (scenario == WebView2Scenario.BothPending && !second.ScenarioBarrierPending)
                throw new InvalidOperationException("Second barrier not held.");
            var expectedFirst = scenario is WebView2Scenario.OnePending or WebView2Scenario.BothPending or WebView2Scenario.RepeatedClose or WebView2Scenario.DrainTimeout ? 1 : 0;
            var expectedSecond = scenario == WebView2Scenario.BothPending ? 1 : 0;
            if (first.ScenarioCounts.Operations != expectedFirst || first.ScenarioCounts.Deferrals != 0 ||
                second.ScenarioCounts.Operations != expectedSecond || second.ScenarioCounts.Deferrals != 0)
                throw new InvalidOperationException("Scenario managed-work counts did not match the selected barriers.");
            scenarioPreconditions = true;
            actualScenario = scenario;
            journal.Add(WebView2Diagnostics.Event.ScenarioPreconditionsMet, ownerThreadId: ownerThread);
            EmitNewEvents();
            Close(); // FormClosing yields while each actual host drains.
            if (scenario is WebView2Scenario.OnePending or WebView2Scenario.BothPending or WebView2Scenario.RepeatedClose or WebView2Scenario.DrainTimeout)
            {
                await first.ScenarioDrainStarted.WaitAsync(TimeSpan.FromSeconds(5));
                if (scenario == WebView2Scenario.RepeatedClose) Close();
                if (scenario == WebView2Scenario.DrainTimeout)
                {
                    await first.ScenarioDrainTimedOut.WaitAsync(TimeSpan.FromSeconds(15));
                    status.Text = "Scenario drain timed out; shutdown is incomplete. Release barriers and retry close.";
                    EmitScenarioSummary("INCOMPLETE");
                    return;
                }
                if (!first.ReleaseScenarioBarrier()) throw new InvalidOperationException("First barrier release failed.");
                if (scenario == WebView2Scenario.BothPending)
                {
                    await second.ScenarioDrainStarted.WaitAsync(TimeSpan.FromSeconds(15));
                    if (!second.ReleaseScenarioBarrier()) throw new InvalidOperationException("Second barrier release failed.");
                }
            }
        }
        catch (Exception)
        {
            scenarioObservedIncomplete = true;
            if (!scenarioPreconditions)
                journal.Add(WebView2Diagnostics.Event.ScenarioPreconditionsFailed, ownerThreadId: ownerThread);
            if (!IsDisposed) status.Text = "Scenario incomplete. Keep the profile reserved and inspect diagnostics.";
            EmitScenarioSummary("INCOMPLETE");
        }
    }
}
