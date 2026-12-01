using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Automation;

// Functional observation only. This program does not make network requests,
// alter browser policy, install trust, kill processes, or remove test profiles.
// UIA providers can hang; each call has a deadline and the harness stops using
// UIA after one times out. A timed-out provider call may still be in progress.
internal static class Program
{
    private static readonly TimeSpan UiCallDeadline = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ObservationDeadline = TimeSpan.FromSeconds(30);
    private static Process? browser;
    private static readonly AutoResetEvent Changed = new(false);
    private static readonly AutomationEventHandler WindowOpened = (_, _) => Changed.Set();
    private static readonly StructureChangedEventHandler StructureChanged = (_, _) => Changed.Set();
    private static readonly AutomationPropertyChangedEventHandler PropertyChanged = (_, _) => Changed.Set();
    private static AutomationElement? window;
    private static bool uiUnresponsive;
    private static readonly List<Process> Browsers = [];
    private static readonly HashSet<Guid> FixtureProfiles = [];
    private static readonly HashSet<Guid> CleanlyClosedProfiles = [];
    private sealed record Candidate(Process Process, AutomationElement Window, Guid ProfileId, string ProfilePath);
    private static readonly Dictionary<int, (Task<OutputCapture> Stdout, Task<OutputCapture> Stderr)> Captures = [];
    private static readonly Dictionary<Process, OutputCapture> FinishedCaptures = [];
    private sealed record QualificationEvent(long Sequence, int Kind, int? ErrorCode, DateTimeOffset TimestampUtc,
        long MonotonicTicks, int ManagedThreadId, int? OwnerThreadId, int? Operations, int? Deferrals,
        int? ObservedNavigations, int? HostId);
    private sealed record LoopbackObservation(int HostId, string HttpResult, string HttpsResult, int HttpRequests,
        int HttpUnexpected, int HttpsAccepted, int TlsCompleted, int TlsFailed, int HttpsRequests, int HttpsUnexpected,
        string HttpsWebError, int HttpsWebErrorCode, bool? HttpsNavigationSucceeded, int HttpsHttpStatus,
        DateTimeOffset? HttpsNavigationStartedUtc, DateTimeOffset? HttpsNavigationCompletedUtc,
        IReadOnlyList<TlsOutcome>? TlsEvents, bool? TlsEventsTruncated);
    private sealed record TlsOutcome(long Sequence, int ConnectionId, DateTimeOffset TimestampUtc,
        string Kind, string? ErrorKind, string? ErrorTypeName, int? ErrorHResult, string? InnerKind,
        string? InnerTypeName, int? InnerHResult, int? SocketErrorCode, int? NativeErrorCode);
    private sealed record OutputCapture(long Characters, bool Truncated, int InvalidEvents, List<QualificationEvent> Events, List<LoopbackObservation> Loopback);

    private static async Task<OutputCapture> CaptureOutput(StreamReader reader, bool events)
    {
        const int maxLine = 65536, maxEvents = 1024;
        var chunk = new char[1024];
        var line = new StringBuilder();
        var records = new List<QualificationEvent>();
        var loopback = new List<LoopbackObservation>();
        long characters = 0;
        var truncated = false;
        var invalid = 0;
        var oversizedLine = false;
        void FinishLine()
        {
            if (!events || oversizedLine || line.Length == 0) { line.Clear(); oversizedLine = false; return; }
            const string prefix = "QUALIFICATION_EVENT ";
            var value = line.ToString();
            line.Clear();
            const string loopbackPrefix = "QUALIFICATION_LOOPBACK ";
            if (value.StartsWith(loopbackPrefix, StringComparison.Ordinal))
            {
                if (loopback.Count == 16) { truncated = true; return; }
                try
                {
                    using var observation = JsonDocument.Parse(value[loopbackPrefix.Length..], new JsonDocumentOptions { MaxDepth = 3 });
                    var item = observation.RootElement;
                    var http = item.GetProperty("HttpResult").GetString();
                    var https = item.GetProperty("HttpsResult").GetString();
                    var error = item.GetProperty("HttpsWebError").GetString();
                    int Count(string name) { var n = item.GetProperty(name).GetInt32(); return n >= 0 ? n : throw new InvalidDataException("Negative fixture count."); }
                    DateTimeOffset? OptionalTime(string name) => item.GetProperty(name).ValueKind == JsonValueKind.Null ? null : item.GetProperty(name).GetDateTimeOffset();
                    bool? OptionalBool(string name) => item.GetProperty(name).ValueKind == JsonValueKind.Null ? null : item.GetProperty(name).GetBoolean();
                    int? OptionalEventInt(JsonElement record, string name) => record.GetProperty(name).ValueKind == JsonValueKind.Null ? null : record.GetProperty(name).GetInt32();
                    string? OptionalEventKind(JsonElement record, string name)
                    {
                        var property = record.GetProperty(name);
                        if (property.ValueKind == JsonValueKind.Null) return null;
                        var result = property.GetString();
                        return result is "Authentication" or "Io" or "Socket" or "Cancelled" or "Disposed" or "Win32" or "Other" ? result : throw new InvalidDataException("Unknown TLS error kind.");
                    }
                    string? OptionalEventType(JsonElement record, string name)
                    {
                        var property = record.GetProperty(name);
                        if (property.ValueKind == JsonValueKind.Null) return null;
                        var result = property.GetString();
                        return result is "AuthenticationException" or "IOException" or "SocketException" or
                            "OperationCanceledException" or "ObjectDisposedException" or "Win32Exception" or "Other"
                            ? result : throw new InvalidDataException("Unknown TLS exception type.");
                    }
                    if (http is not ("not_run" or "success" or "failed") || https is not ("not_run" or "certificate_invalid" or "failed") ||
                        error is null || !Regex.IsMatch(error, @"^[A-Za-z][A-Za-z0-9_]{0,63}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
                        throw new InvalidDataException("Unknown loopback result.");
                    var tls = item.GetProperty("TlsOutcomes");
                    if (tls.ValueKind != JsonValueKind.Array || tls.GetArrayLength() > 128) throw new InvalidDataException("Invalid TLS event array.");
                    var observations = new List<TlsOutcome>();
                    foreach (var entry in tls.EnumerateArray())
                    {
                        var kind = entry.GetProperty("Kind").GetString();
                        var errorKind = OptionalEventKind(entry, "ErrorKind");
                        var innerKind = OptionalEventKind(entry, "InnerKind");
                        if (kind is not ("Accepted" or "HandshakeSucceeded" or "HandshakeFailed"))
                            throw new InvalidDataException("Unknown TLS event kind.");
                        observations.Add(new(entry.GetProperty("Sequence").GetInt64(), entry.GetProperty("ConnectionId").GetInt32(),
                            entry.GetProperty("TimestampUtc").GetDateTimeOffset(), kind, errorKind, OptionalEventType(entry, "ErrorTypeName"),
                            OptionalEventInt(entry, "ErrorHResult"), innerKind, OptionalEventType(entry, "InnerTypeName"),
                            OptionalEventInt(entry, "InnerHResult"), OptionalEventInt(entry, "SocketErrorCode"), OptionalEventInt(entry, "NativeErrorCode")));
                    }
                    loopback.Add(new(item.GetProperty("HostId").GetInt32(), http, https, Count("HttpRequests"), Count("HttpUnexpected"),
                        Count("HttpsAccepted"), Count("TlsCompleted"), Count("TlsFailed"), Count("HttpsRequests"), Count("HttpsUnexpected"),
                        error, item.GetProperty("HttpsWebErrorCode").GetInt32(), OptionalBool("HttpsNavigationSucceeded"),
                        item.GetProperty("HttpsHttpStatus").GetInt32(), OptionalTime("HttpsNavigationStartedUtc"), OptionalTime("HttpsNavigationCompletedUtc"),
                        observations, item.GetProperty("TlsEventsTruncated").GetBoolean()));
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
                { invalid++; }
                return;
            }
            if (!value.StartsWith(prefix, StringComparison.Ordinal)) return;
            if (records.Count == maxEvents) { truncated = true; return; }
            try
            {
                using var doc = JsonDocument.Parse(value[prefix.Length..], new JsonDocumentOptions { MaxDepth = 3 });
                var item = doc.RootElement;
                int? OptionalInt(string name) => item.GetProperty(name).ValueKind == JsonValueKind.Null ? null : item.GetProperty(name).GetInt32();
                var kind = item.GetProperty("Kind").GetInt32();
                if (!Enum.IsDefined(typeof(AegisBrowser.Core.WebView2Diagnostics.Event), kind))
                    throw new InvalidDataException("Unknown event kind.");
                records.Add(new(item.GetProperty("Sequence").GetInt64(), kind, OptionalInt("ErrorCode"),
                    item.GetProperty("TimestampUtc").GetDateTimeOffset(), item.GetProperty("MonotonicTicks").GetInt64(),
                    item.GetProperty("ManagedThreadId").GetInt32(), OptionalInt("OwnerThreadId"), OptionalInt("Operations"),
                    OptionalInt("Deferrals"), OptionalInt("ObservedNavigations"), OptionalInt("HostId")));
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
            { invalid++; }
        }
        int count;
        while ((count = await reader.ReadAsync(chunk.AsMemory())) > 0)
        {
            characters += count;
            foreach (var character in chunk.AsSpan(0, count))
            {
                if (character == '\n') { FinishLine(); continue; }
                if (character == '\r') continue;
                if (!events || oversizedLine) continue;
                if (line.Length == maxLine) { truncated = true; oversizedLine = true; line.Clear(); }
                else line.Append(character);
            }
        }
        FinishLine();
        return new(characters, truncated, invalid, records, loopback);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint message, IntPtr wParam,
        StringBuilder text, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)]
    private static extern IntPtr SendIntegerMessageTimeout(IntPtr hWnd, uint message, IntPtr wParam,
        IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassName(IntPtr handle, StringBuilder name, int maxCount);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    private delegate bool EnumWindowsCallback(IntPtr handle, IntPtr state);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr state);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr handle);

    private static void Record(string status, string stage, object? detail = null) =>
        Console.WriteLine(JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, status, stage, detail }));

    private static async Task<T> Ui<T>(Func<T> operation)
    {
        if (uiUnresponsive) throw new InvalidOperationException("UI Automation is no longer available.");
        try { return await Task.Run(operation).WaitAsync(UiCallDeadline); }
        catch (TimeoutException) { uiUnresponsive = true; throw; }
    }

    private static async Task WaitFor(Func<Task<bool>> condition, string stage)
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            if (browser!.HasExited) throw new InvalidOperationException("Application exited before " + stage + ".");
            if (await condition()) return;
            var remaining = ObservationDeadline - timer.Elapsed;
            if (remaining <= TimeSpan.Zero) throw new TimeoutException("No observable transition: " + stage);
            // Wait for a UI Automation event, rather than guessing readiness by sleeping.
            if (!await Task.Run(() => Changed.WaitOne(remaining)))
                throw new TimeoutException("No observable transition: " + stage);
        }
    }

    private sealed record Snapshot(int TabCount, string[] Documents, string[] Names, bool Complete, int TabContainers);
    private static Snapshot Observe()
    {
        var descendants = window!.FindAll(TreeScope.Descendants, Condition.TrueCondition);
        if (descendants.Count > 2048) throw new InvalidOperationException("UI tree exceeds the observation limit.");
        var names = new List<string>();
        var documents = new List<string>();
        foreach (AutomationElement item in descendants)
        {
            try
            {
                var current = item.Current;
                if (current.ControlType == ControlType.Document && !current.IsOffscreen)
                    documents.Add(current.Name ?? "");
                if (current.Name is "Ready | Synthetic pages only; no network containment claim." or
                    "WebView2 initialization failed. Check the installed runtime and qualification profile. | Synthetic pages only; no network containment claim." or
                    "Next synthetic resource will be held. | Synthetic pages only; no network containment claim." or
                    "Synthetic resource held; release to continue. | Synthetic pages only; no network containment claim." or
                    "Shutdown waiting for synthetic resource release. | Synthetic pages only; no network containment claim." or "No tab")
                    names.Add(current.Name);
            }
            catch (ElementNotAvailableException)
            {
                // Never turn a partially stale tree into a positive result.
                // The caller waits for the already-registered UIA change event.
                return new(0, [], [], false, 0);
            }
        }
        var candidates = new List<IntPtr>();
        try
        {
            var containers = window.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Tab));
            foreach (AutomationElement container in containers)
            {
                var handle = new IntPtr(container.Current.NativeWindowHandle);
                if (handle == IntPtr.Zero || GetWindowThreadProcessId(handle, out var owner) == 0 || owner != browser!.Id) continue;
                var name = new StringBuilder(256);
                if (GetClassName(handle, name, name.Capacity) == 0)
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                var nativeClass = name.ToString();
                if ((nativeClass == "SysTabControl32" || nativeClass.StartsWith("WindowsForms10.SysTabControl32.app.", StringComparison.Ordinal))
                    && !candidates.Contains(handle)) candidates.Add(handle);
            }
        }
        catch (ElementNotAvailableException) { return new(0, [], [], false, 0); }
        // More than one candidate needs a diagnostic, not an invented tab count.
        if (candidates.Count != 1) return new(0, documents.ToArray(), names.ToArray(), true, candidates.Count);
        // TCM_GETITEMCOUNT is an integer-only query on the PID-verified native tab.
        if (SendIntegerMessageTimeout(candidates[0], 0x1304, IntPtr.Zero, IntPtr.Zero, 0x0002, 2000, out var result) == IntPtr.Zero)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        var count = result.ToInt64();
        if (count < 0 || count > 256) throw new InvalidOperationException("Native tab count is outside the observation bound.");
        return new((int)count, documents.ToArray(), names.ToArray(), true, 1);
    }

    private static async Task WaitForTabs(string title, int count, string stage)
    {
        Snapshot? found = null;
        await WaitFor(async () =>
        {
            found = await Ui(Observe);
            if (!found.Complete) return false;
            Record("OBSERVED", "tab-snapshot", new { stage, containers = found.TabContainers,
                tabCount = found.TabCount, visibleDocuments = found.Documents.Where(t => t is "Qualification one" or "Qualification two").ToArray(),
                ready = found.Names.Contains("Ready | Synthetic pages only; no network containment claim.", StringComparer.Ordinal) });
            if (found.Names.Any(n => n.StartsWith("WebView2 initialization failed.", StringComparison.Ordinal)))
                throw new InvalidOperationException("The application reported WebView2 initialization failure.");
            return found.TabContainers == 1 && found.TabCount == count && found.Documents.Length == 1 && found.Documents[0] == title
                && found.Names.Contains("Ready | Synthetic pages only; no network containment claim.", StringComparer.Ordinal);
        }, stage);
        Record("PASS", stage, new { tabCount = found!.TabCount, expectedTitle = title });
    }

    private static async Task Invoke(string name)
    {
        await Ui(() =>
        {
            var condition = new AndCondition(
                new PropertyCondition(AutomationElement.NameProperty, name),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            var element = window!.FindFirst(TreeScope.Descendants, condition)
                ?? throw new InvalidOperationException("Expected control was not exposed by UI Automation: " + name);
            if (!element.Current.IsEnabled) throw new InvalidOperationException("Control is disabled: " + name);
            ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            return true;
        });
        Record("OBSERVED", "invoke", new { control = name });
    }

    private static async Task<Candidate> StartCandidate(string exe, Guid? reopen = null, bool storageQualification = false, bool storageInPrivate = false)
    {
        var id = reopen ?? Guid.NewGuid();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var profile = Path.Combine(local, "AegisBrowser-WebView2-Qualification", id.ToString("N"));
        if (reopen is null)
        {
            if (id == Guid.Empty || Directory.Exists(profile) || File.Exists(profile) || !FixtureProfiles.Add(id))
                throw new InvalidOperationException("Generated test profile already exists or is invalid.");
        }
        else
        {
            if (!FixtureProfiles.Contains(id) || !CleanlyClosedProfiles.Remove(id) || !Directory.Exists(profile))
                throw new InvalidOperationException("Only this run's cleanly closed synthetic profile may be reopened.");
        }
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)!,
            RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("--engine=webview2");
        start.ArgumentList.Add("--qualification-profile=" + id.ToString("D"));
        if (storageQualification) start.ArgumentList.Add("--storage-qualification=true");
        if (storageInPrivate)
        {
            if (!storageQualification) throw new ArgumentException("InPrivate storage testing requires storage qualification.");
            start.ArgumentList.Add("--storage-inprivate=true");
        }
        browser = Process.Start(start) ?? throw new InvalidOperationException("Could not start the application.");
        Browsers.Add(browser);
        Captures.Add(browser.Id, (CaptureOutput(browser.StandardOutput, true), CaptureOutput(browser.StandardError, false)));
        Record("OBSERVED", "process-start", new { pid = browser.Id,
            creationUtc = browser.StartTime.ToUniversalTime(), reusedFixtureProfile = reopen is not null });
        await WaitFor(async () =>
        {
            browser.Refresh();
            var handle = browser.MainWindowHandle;
            if (handle == IntPtr.Zero) return false;
            window = await Ui(() => AutomationElement.FromHandle(handle));
            return window is not null && await Ui(() => window.Current.ProcessId == browser.Id);
        }, "main-window");
        await Ui(() =>
        {
            Automation.AddStructureChangedEventHandler(window!, TreeScope.Descendants, StructureChanged);
            Automation.AddAutomationPropertyChangedEventHandler(window!, TreeScope.Descendants, PropertyChanged,
                AutomationElement.NameProperty, AutomationElement.IsEnabledProperty, ValuePattern.ValueProperty);
            return true;
        });
        Record("OBSERVED", "main-window", new { pid = browser.Id });
        await WaitForTabs("Qualification one", 1, "startup-page-one");
        return new(browser, window!, id, profile);
    }

    private static void Select(Candidate candidate)
    {
        browser = candidate.Process;
        window = candidate.Window;
    }

    private static readonly string[] Mechanisms = ["cookie", "httpOnlyCookie", "localStorage", "sessionStorage", "indexedDB", "cacheStorage", "serviceWorker"];
    private sealed record StorageItem(string Status, bool? Matches);

    private static AutomationElement Named(string name) => window!.FindFirst(TreeScope.Descendants,
        new PropertyCondition(AutomationElement.NameProperty, name))
        ?? throw new InvalidOperationException("Expected UI Automation element is unavailable.");

    private static string ControlLabel(string name)
    {
        var label = Named(name);
        var handle = new IntPtr(label.Current.NativeWindowHandle);
        if (handle == IntPtr.Zero || GetWindowThreadProcessId(handle, out var pid) == 0 || pid != browser!.Id)
            throw new InvalidOperationException("The result label could not be independently identified.");
        var text = new StringBuilder(4096);
        // WM_GETTEXT for this identified label only; the label's accessible name
        // is fixed, so its changing display text is not its UIA Name property.
        if (SendMessageTimeout(handle, 0x000D, new IntPtr(text.Capacity), text, 0x0002, 2000, out _) == IntPtr.Zero || text.Length >= 4095)
            throw new InvalidOperationException("The result label is unavailable or too long.");
        return text.ToString();
    }

    private static Dictionary<string, StorageItem> ParseStorage(string text, bool write)
    {
        const string prefix = "Storage probe: Completed ";
        if (!text.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidOperationException("The storage probe did not complete.");
        var result = new Dictionary<string, StorageItem>(StringComparer.Ordinal);
        foreach (var part in text[prefix.Length..].Split("; ", StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = part.Split(',');
            var first = fields[0].Split('=');
            if (first.Length != 2 || !Mechanisms.Contains(first[0], StringComparer.Ordinal) || result.ContainsKey(first[0]))
                throw new InvalidOperationException("Malformed storage result.");
            var status = first[1];
            bool? match = null;
            if ((status == "ERROR" || (first[0] == "serviceWorker" && status == "UNSUPPORTED")) && fields.Length == 1) { }
            else if (write && status is "POSITIVE_CONTROL_PASS" or "POSITIVE_CONTROL_FAIL" && fields.Length == 1) { }
            else if (!write && status == "OBSERVED" && fields.Length == 2 && fields[1].StartsWith("matches=", StringComparison.Ordinal)
                && bool.TryParse(fields[1][8..], out var value)) match = value;
            else throw new InvalidOperationException("Malformed storage observation.");
            result.Add(first[0], new(status, match));
        }
        if (result.Count != Mechanisms.Length) throw new InvalidOperationException("Incomplete storage observations.");
        return result;
    }

    private static async Task<Dictionary<string, StorageItem>> ProbeStorage(Guid marker, bool write, string stage)
    {
        var before = await Ui(() => ControlLabel("Synthetic storage probe result"));
        await Ui(() =>
        {
            var edit = Named("Synthetic storage marker");
            ((ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern)).SetValue(marker.ToString("D"));
            return true;
        });
        await Invoke(write ? "Write synthetic storage" : "Inspect synthetic storage");
        string? observed = null;
        await WaitFor(async () =>
        {
            observed = await Ui(() => ControlLabel("Synthetic storage probe result"));
            if (observed == before || observed == "Synthetic storage probe running") return false;
            return observed.StartsWith("Storage probe:", StringComparison.Ordinal) || observed == "Storage probe failed."
                || observed == "Storage probe unavailable." || observed == "Enter a nonempty synthetic GUID.";
        }, stage);
        var parsed = ParseStorage(observed!, write);
        Record("OBSERVED", stage, new { mechanisms = parsed.Select(x => new { mechanism = x.Key, status = x.Value.Status, matches = x.Value.Matches }) });
        return parsed;
    }

    private static async Task<int> CloseCandidate(Candidate candidate)
    {
        Select(candidate);
        await Ui(() => { ((WindowPattern)window!.GetCurrentPattern(WindowPattern.Pattern)).Close(); return true; });
        return await FinishCandidate(candidate);
    }

    private static async Task<int> FinishCandidate(Candidate candidate)
    {
        Select(candidate);
        await browser!.WaitForExitAsync().WaitAsync(ObservationDeadline);
        var exit = browser.ExitCode;
        Record(exit == 0 ? "PASS" : "FAILED", "application-exit", new { pid = browser.Id, exitCode = exit });
        var leaseAvailable = false;
        try
        {
            // Open only the existing test-owned lock file; do not create, write or delete it.
            using var leaseProbe = new FileStream(Path.Combine(candidate.ProfilePath, ".profile.lock"),
                FileMode.Open, FileAccess.Read, FileShare.None);
            leaseAvailable = true;
            Record("PASS", "post-exit-profile-lock", new { pid = browser.Id, interpretation = "Exclusive open succeeded after process exit; no graceful-release claim follows from this alone." });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Record("INCONCLUSIVE", "post-exit-profile-lock", new { pid = browser.Id, reason = ex.GetType().Name });
        }
        var capture = Captures[browser.Id];
        var stdout = await capture.Stdout.WaitAsync(UiCallDeadline);
        var stderr = await capture.Stderr.WaitAsync(UiCallDeadline);
        Record(stdout.Truncated || stdout.InvalidEvents != 0 ? "INCONCLUSIVE" : "OBSERVED", "output-capture",
            new { pid = browser.Id, stdoutCharacters = stdout.Characters, stderrCharacters = stderr.Characters,
                stdout.Truncated, stdout.InvalidEvents, eventCount = stdout.Events.Count,
                interpretation = "Missing events do not establish native quiescence." });
        foreach (var entry in stdout.Events) Record("OBSERVED", "qualification-event", entry);
        foreach (var observation in stdout.Loopback) Record("OBSERVED", "loopback-listener-final", observation);
        FinishedCaptures.Add(candidate.Process, stdout);
        Captures.Remove(browser.Id);
        if (exit == 0 && leaseAvailable) CleanlyClosedProfiles.Add(candidate.ProfileId);
        return exit != 0 ? 1 : leaseAvailable ? 0 : 2;
    }

    private static int ObserveLeaseHeld(Candidate candidate)
    {
        try
        {
            using var probe = new FileStream(Path.Combine(candidate.ProfilePath, ".profile.lock"),
                FileMode.Open, FileAccess.Read, FileShare.None);
            Record("FAILED", "live-profile-lock", new { pid = candidate.Process.Id, reason = "Exclusive open unexpectedly succeeded." });
            return 1;
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
        {
            Record("PASS", "live-profile-lock", new { pid = candidate.Process.Id, interpretation = "Exclusive open was refused while the application was running." });
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Record("INCONCLUSIVE", "live-profile-lock", new { pid = candidate.Process.Id, reason = ex.GetType().Name });
            return 2;
        }
    }

    private static async Task<int> RunStorage(string exe)
    {
        var a = await StartCandidate(exe, storageQualification: true);
        var b = await StartCandidate(exe, storageQualification: true);
        var initialLeaseA = ObserveLeaseHeld(a);
        var initialLeaseB = ObserveLeaseHeld(b);
        var markerA = Guid.NewGuid();
        var markerB = Guid.NewGuid();
        if (markerA == markerB || markerA == Guid.Empty || markerB == Guid.Empty)
            throw new InvalidOperationException("Could not create distinct synthetic markers.");
        Select(a);
        var aWrite = await ProbeStorage(markerA, true, "profile-a-positive");
        Select(b);
        var bReadsA = await ProbeStorage(markerA, false, "profile-b-inspects-a");
        var bWrite = await ProbeStorage(markerB, true, "profile-b-positive");
        Select(a);
        var aReadsB = await ProbeStorage(markerB, false, "profile-a-inspects-b");
        var failed = false;
        var incomplete = false;
        foreach (var mechanism in Mechanisms)
        {
            var samples = new[] { aWrite[mechanism], bReadsA[mechanism], bWrite[mechanism], aReadsB[mechanism] };
            var error = samples.Any(x => x.Status is "ERROR" or "UNSUPPORTED");
            var mismatch = aWrite[mechanism].Status == "POSITIVE_CONTROL_FAIL" || bWrite[mechanism].Status == "POSITIVE_CONTROL_FAIL"
                || bReadsA[mechanism].Matches == true || aReadsB[mechanism].Matches == true;
            var passed = !error && !mismatch && aWrite[mechanism].Status == "POSITIVE_CONTROL_PASS"
                && bWrite[mechanism].Status == "POSITIVE_CONTROL_PASS" && bReadsA[mechanism].Matches == false
                && aReadsB[mechanism].Matches == false;
            var verdict = mismatch ? "FAILED" : passed ? "PASS" : "INCONCLUSIVE";
            Record(verdict, "storage-isolation", new { mechanism });
            failed |= mismatch;
            incomplete |= !passed && !mismatch;
        }
        var closedA = await CloseCandidate(a);
        var closedB = await CloseCandidate(b);
        if (closedA != 0 || closedB != 0) return failed || closedA == 1 || closedB == 1 ? 1 : 2;
        var reopenedA = await StartCandidate(exe, a.ProfileId, storageQualification: true);
        var reopenedB = await StartCandidate(exe, b.ProfileId, storageQualification: true);
        var reopenLeaseA = ObserveLeaseHeld(reopenedA);
        var reopenLeaseB = ObserveLeaseHeld(reopenedB);
        Select(reopenedA);
        var persistedA = await ProbeStorage(markerA, false, "reopened-profile-a");
        Select(reopenedB);
        var persistedB = await ProbeStorage(markerB, false, "reopened-profile-b");
        foreach (var mechanism in Mechanisms)
        {
            var expected = mechanism != "sessionStorage";
            var aResult = persistedA[mechanism];
            var bResult = persistedB[mechanism];
            var error = aResult.Status is "ERROR" or "UNSUPPORTED" || bResult.Status is "ERROR" or "UNSUPPORTED";
            // A persistence result depends on both original positive controls.
            var hasPositive = aWrite[mechanism].Status == "POSITIVE_CONTROL_PASS" && bWrite[mechanism].Status == "POSITIVE_CONTROL_PASS";
            var mismatch = hasPositive && !error && (aResult.Matches != expected || bResult.Matches != expected);
            var passed = hasPositive && !error && !mismatch && aResult.Matches == expected && bResult.Matches == expected;
            var verdict = mismatch ? "FAILED" : passed ? "PASS" : "INCONCLUSIVE";
            Record(verdict, "storage-after-process-reopen", new { mechanism, expectedMatch = expected,
                interpretation = "Browser process reopening only; this is not an operating-system restart." });
            failed |= mismatch;
            incomplete |= !passed && !mismatch;
        }
        var reopenClosedA = await CloseCandidate(reopenedA);
        var reopenClosedB = await CloseCandidate(reopenedB);
        return failed || reopenClosedA == 1 || reopenClosedB == 1 || initialLeaseA == 1 || initialLeaseB == 1
            || reopenLeaseA == 1 || reopenLeaseB == 1 ? 1 : incomplete || initialLeaseA == 2 || initialLeaseB == 2
            || reopenLeaseA == 2 || reopenLeaseB == 2 || reopenClosedA == 2 || reopenClosedB == 2 ? 2 : 0;
    }

    private static async Task<int> RunInPrivateStorage(string exe)
    {
        var initial = await StartCandidate(exe, storageQualification: true, storageInPrivate: true);
        var liveLease = ObserveLeaseHeld(initial);
        var marker = Guid.NewGuid();
        Select(initial);
        var positive = await ProbeStorage(marker, true, "inprivate-positive");
        var firstClose = await CloseCandidate(initial);
        if (firstClose != 0 || liveLease != 0) return firstClose == 1 || liveLease == 1 ? 1 : 2;
        var reopened = await StartCandidate(exe, initial.ProfileId, storageQualification: true, storageInPrivate: true);
        var reopenLease = ObserveLeaseHeld(reopened);
        Select(reopened);
        var inspection = await ProbeStorage(marker, false, "inprivate-reopened");
        var failed = false;
        var incomplete = false;
        foreach (var mechanism in Mechanisms)
        {
            var before = positive[mechanism];
            var after = inspection[mechanism];
            var supported = before.Status == "POSITIVE_CONTROL_PASS" && after.Status == "OBSERVED" && after.Matches is not null;
            var leaked = supported && after.Matches == true;
            var passed = supported && after.Matches == false;
            Record(leaked ? "FAILED" : passed ? "PASS" : "INCONCLUSIVE", "inprivate-marker-after-process-reopen",
                new { mechanism, interpretation = "Marker observation after a new InPrivate browser process, not proof of disk erasure or OS isolation." });
            failed |= leaked;
            incomplete |= !passed && !leaked;
        }
        var secondClose = await CloseCandidate(reopened);
        return failed || secondClose == 1 || reopenLease == 1 ? 1 : incomplete || secondClose == 2 || reopenLease == 2 ? 2 : 0;
    }

    private static async Task WaitForStatus(string status, int tabCount, string stage)
    {
        Snapshot? found = null;
        await WaitFor(async () =>
        {
            found = await Ui(Observe);
            if (!found.Complete) return false;
            Record("OBSERVED", "held-resource-snapshot", new { stage, containers = found.TabContainers,
                tabCount = found.TabCount, expectedStatusVisible = found.Names.Contains(status, StringComparer.Ordinal) });
            return found.TabContainers == 1 && found.TabCount == tabCount && found.Names.Contains(status, StringComparer.Ordinal);
        }, stage);
        Record("PASS", stage, new { nativeTabCount = found!.TabCount });
    }

    private static int CheckHeldOrdering(Candidate candidate)
    {
        if (!FinishedCaptures.TryGetValue(candidate.Process, out var capture) || capture.Truncated || capture.InvalidEvents != 0)
        {
            Record("INCONCLUSIVE", "held-resource-journal", new { reason = "Output missing, truncated or invalid." });
            return 2;
        }
        var events = capture.Events.OrderBy(x => x.Sequence).ToArray();
        // Numeric values are the qualification-only WebView2Diagnostics.Event enum.
        // Require one host identity through Held, CloseRequested, DrainStarted,
        // ReleaseRequested, Resumed, DeferralCompleted and Disposed, in order.
        var held = events.FirstOrDefault(x => x.Kind == 25 && x.HostId is not null);
        if (held is null)
        {
            Record("INCONCLUSIVE", "held-resource-journal", new { reason = "ResourceHeld event absent." });
            return 2;
        }
        var current = held;
        var ordered = new List<QualificationEvent> { held };
        foreach (var kind in new[] { 10, 11, 26, 27, 7, 16 })
        {
            var next = events.FirstOrDefault(x => x.HostId == held.HostId && x.Kind == kind && x.Sequence > current.Sequence);
            if (next is null)
            {
                Record("INCONCLUSIVE", "held-resource-journal", new { reason = "Required ordered event absent.", missingKind = kind });
                return 2;
            }
            ordered.Add(next);
            current = next;
        }
        var failures = events.Any(x => x.HostId == held.HostId && x.Sequence >= held.Sequence && x.Sequence <= current.Sequence
            && x.Kind is 5 or 8 or 13 or 14 or 17);
        if (failures)
        {
            Record("FAILED", "held-resource-journal", new { reason = "A deferral, drain or disposal failure was observed." });
            return 1;
        }
        if (held.Deferrals is not > 0 || ordered[2].Deferrals is not > 0 || current.Deferrals != 0 || current.Operations != 0)
        {
            Record("INCONCLUSIVE", "held-resource-journal", new { reason = "Expected tracked work counts were not observed." });
            return 2;
        }
        Record("PASS", "held-resource-journal", new { hostId = held.HostId, orderedKinds = ordered.Select(x => x.Kind).ToArray(),
            heldDeferrals = held.Deferrals, drainDeferrals = ordered[2].Deferrals, disposedDeferrals = current.Deferrals });
        return 0;
    }

    private static async Task<int> RunHeldResource(string exe)
    {
        var candidate = await StartCandidate(exe);
        var lease = ObserveLeaseHeld(candidate);
        await Invoke("Hold next resource");
        await WaitForStatus("Next synthetic resource will be held. | Synthetic pages only; no network containment claim.", 1, "resource-hold-armed");
        await Invoke("Page 2");
        await WaitForStatus("Synthetic resource held; release to continue. | Synthetic pages only; no network containment claim.", 1, "resource-held");
        await Invoke("Close tab");
        await WaitForStatus("Shutdown waiting for synthetic resource release. | Synthetic pages only; no network containment claim.", 1, "close-waits-for-resource");
        await Invoke("Release held resource");
        await WaitForStatus("No tab", 0, "released-tab-closed");
        var close = await CloseCandidate(candidate);
        var ordering = CheckHeldOrdering(candidate);
        return close == 1 || ordering == 1 || lease == 1 ? 1 : close == 2 || ordering == 2 || lease == 2 ? 2 : 0;
    }

    private static async Task<int> RunHeldResourceWindowClose(string exe)
    {
        var candidate = await StartCandidate(exe);
        var lease = ObserveLeaseHeld(candidate);
        await Invoke("Hold next resource");
        await WaitForStatus("Next synthetic resource will be held. | Synthetic pages only; no network containment claim.", 1, "resource-hold-armed");
        await Invoke("Page 2");
        await WaitForStatus("Synthetic resource held; release to continue. | Synthetic pages only; no network containment claim.", 1, "resource-held");
        await Ui(() => { ((WindowPattern)window!.GetCurrentPattern(WindowPattern.Pattern)).Close(); return true; });
        await WaitForStatus("Shutdown waiting for synthetic resource release. | Synthetic pages only; no network containment claim.", 1, "window-close-waits-for-resource");
        if (candidate.Process.HasExited) throw new InvalidOperationException("Application exited before resource release.");
        Record("PASS", "window-retained-while-resource-held", new { pid = candidate.Process.Id });
        await Invoke("Release held resource");
        // The original close request completes after draining. Do not issue a
        // second close or destroy the process if shutdown remains incomplete.
        var close = await FinishCandidate(candidate);
        var ordering = CheckHeldOrdering(candidate);
        return close == 1 || ordering == 1 || lease == 1 ? 1 : close == 2 || ordering == 2 || lease == 2 ? 2 : 0;
    }

    private static LoopbackObservation? ParseLoopbackLabel(string label)
    {
        const string pattern = @"^HTTP=(not_run|success|failed),http_requests=(\d+),http_unexpected=(\d+); HTTPS=(not_run|certificate_invalid|failed),https_accepts=(\d+),tls_completed=(\d+),tls_failed=(\d+),https_requests=(\d+),https_unexpected=(\d+),https_error=([A-Za-z][A-Za-z0-9_]{0,63}),https_error_code=(-?\d+),https_nav_success=(true|false|unknown),https_http_status=(-?\d+),https_nav_started_utc=([^,]+),https_nav_completed_utc=([^,]+)$";
        var match = Regex.Match(label, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        if (!match.Success) return null;
        int Number(int index) => int.TryParse(match.Groups[index].Value, out var value) ? value : throw new InvalidDataException("Fixture counter is outside bounds.");
        DateTimeOffset? Time(int index) => match.Groups[index].Value == "none" ? null :
            DateTimeOffset.TryParse(match.Groups[index].Value, out var time) ? time : throw new InvalidDataException("Invalid fixture timestamp.");
        bool? success = match.Groups[12].Value switch { "true" => true, "false" => false, _ => null };
        return new(0, match.Groups[1].Value, match.Groups[4].Value, Number(2), Number(3), Number(5),
            Number(6), Number(7), Number(8), Number(9), match.Groups[10].Value, Number(11), success, Number(13), Time(14), Time(15), null, null);
    }

    private static async Task<int> RunLoopback(string exe)
    {
        var candidate = await StartCandidate(exe);
        var lease = ObserveLeaseHeld(candidate);
        await Invoke("Loopback HTTP");
        LoopbackObservation? http = null;
        await WaitFor(async () =>
        {
            http = ParseLoopbackLabel(await Ui(() => ControlLabel("Loopback fixture result")));
            if (http is null || http.HttpResult == "not_run") return false;
            if (http.HttpResult == "failed") return true;
            var snapshot = await Ui(Observe);
            return snapshot.Complete && snapshot.Documents.Contains("Aegis loopback fixture", StringComparer.Ordinal)
                && http.HttpRequests > 0;
        }, "loopback-http");
        Record("OBSERVED", "loopback-http-live", new { http!.HttpResult, http.HttpRequests, http.HttpUnexpected });
        await Invoke("Loopback HTTPS invalid cert");
        LoopbackObservation? https = null;
        await WaitFor(async () =>
        {
            https = ParseLoopbackLabel(await Ui(() => ControlLabel("Loopback fixture result")));
            if (https is null || https.HttpsResult == "not_run") return false;
            if (https.HttpsResult == "failed") return true;
            return https.HttpsAccepted > 0 && https.TlsCompleted + https.TlsFailed > 0;
        }, "loopback-https");
        Record("OBSERVED", "loopback-https-live", new { https!.HttpsResult, https.HttpsAccepted,
            https.TlsCompleted, https.TlsFailed, https.HttpsRequests, https.HttpsUnexpected, https.HttpsWebError,
            https.HttpsWebErrorCode, https.HttpsNavigationSucceeded, https.HttpsHttpStatus,
            https.HttpsNavigationStartedUtc, https.HttpsNavigationCompletedUtc });
        var close = await CloseCandidate(candidate);
        if (!FinishedCaptures.TryGetValue(candidate.Process, out var output) || output.Truncated || output.InvalidEvents != 0 || output.Loopback.Count != 1)
        {
            Record("INCONCLUSIVE", "loopback-final-listener", new { reason = "Final listener record missing, ambiguous or invalid." });
            return close == 1 || lease == 1 ? 1 : 2;
        }
        var final = output.Loopback[0];
        var failed = final.HttpResult == "failed" || final.HttpsResult == "failed" || final.HttpUnexpected != 0
            || final.HttpsRequests != 0 || final.HttpsUnexpected != 0;
        var passed = !failed && final.HttpResult == "success" && final.HttpRequests > 0
            && final.HttpsResult == "certificate_invalid" && final.HttpsAccepted > 0
            && final.TlsCompleted + final.TlsFailed > 0 && http.HttpResult == "success"
            && https.HttpsResult == "certificate_invalid" && final.HttpsWebError == "CertificateIsInvalid"
            && final.HttpsNavigationSucceeded == false && final.HttpsNavigationStartedUtc is not null
            && final.HttpsNavigationCompletedUtc >= final.HttpsNavigationStartedUtc && final.TlsEventsTruncated == false
            && final.TlsEvents is not null && final.TlsEvents.Any(x => x.Kind == "Accepted")
            && final.TlsEvents.Any(x => x.Kind is "HandshakeSucceeded" or "HandshakeFailed");
        Record(failed ? "FAILED" : passed ? "PASS" : "INCONCLUSIVE", "loopback-final-listener", final);
        return failed || close == 1 || lease == 1 ? 1 : !passed || close == 2 || lease == 2 ? 2 : 0;
    }

    private static async Task<int> ObserveProcess(string[] args)
    {
        if (args.Length is < 2 or > 4 || !int.TryParse(args[1], out var pid) || pid <= 0)
        {
            Console.Error.WriteLine("Usage: RuntimeAcceptance.exe observe <PID> [expected executable path] [expected UTC creation time]");
            return 2;
        }
        try
        {
            using var target = Process.GetProcessById(pid);
            _ = target.Handle; // Retain an OS process handle against PID reuse.
            var created = target.StartTime.ToUniversalTime();
            var path = target.MainModule?.FileName ?? throw new InvalidOperationException("Executable path unavailable.");
            if (!string.Equals(Path.GetFileName(path), "AegisBrowser.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("PID does not identify AegisBrowser.exe.");
            var pathVerified = args.Length >= 3 && string.Equals(Path.GetFullPath(args[2]), path, StringComparison.OrdinalIgnoreCase);
            if (args.Length >= 3 && !pathVerified) throw new InvalidOperationException("Executable path mismatch.");
            var timeVerified = false;
            if (args.Length == 4)
            {
                if (!DateTimeOffset.TryParse(args[3], out var expected) || expected.UtcDateTime != created)
                    throw new InvalidOperationException("Process creation time mismatch.");
                timeVerified = true;
            }
            Record("OBSERVED", "process-identity", new { pid, executablePath = path, creationUtc = created, pathVerified, timeVerified });
            var handles = await Ui(() =>
            {
                var list = new List<IntPtr>();
                EnumWindowsCallback callback = (handle, _) =>
                {
                    GetWindowThreadProcessId(handle, out var owner);
                    if (owner == pid) list.Add(handle);
                    return true;
                };
                if (!EnumWindows(callback, IntPtr.Zero))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                GC.KeepAlive(callback);
                return list;
            });
            foreach (var handle in handles)
            {
                var info = await Ui(() =>
                {
                    var element = AutomationElement.FromHandle(handle);
                    if (element.Current.ProcessId != pid) throw new InvalidOperationException("Window ownership changed.");
                    var names = new List<string>();
                    var hierarchy = new List<object>();
                    var children = element.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                    if (children.Count > 2048) throw new InvalidOperationException("UI tree exceeds observation limit.");
                    var allowed = new HashSet<string>(StringComparer.Ordinal) {
                        "Back", "Forward", "Reload", "Stop", "Page 1", "Page 2", "New tab", "Close tab", "Diagnostics",
                        "Qualification one", "Qualification two", "Synthetic storage marker", "Write synthetic storage",
                        "Inspect synthetic storage", "Synthetic storage probe result",
                        "Ready | Synthetic pages only; no network containment claim.",
                        "Initializing | Synthetic pages only; no network containment claim.",
                        "WebView2 initialization failed. Check the installed runtime and qualification profile. | Synthetic pages only; no network containment claim."
                    };
                    foreach (AutomationElement child in children)
                    {
                        try
                        {
                            var current = child.Current;
                            var name = current.Name;
                            if (name is not null && allowed.Contains(name)) names.Add(name);
                            if (current.ControlType == ControlType.Tab || current.ControlType == ControlType.TabItem ||
                                name is "Qualification one" or "Qualification two" or "Ready | Synthetic pages only; no network containment claim.")
                            {
                                var parent = TreeWalker.RawViewWalker.GetParent(child);
                                var parentType = parent?.Current.ControlType.ProgrammaticName;
                                var parentId = parent?.Current.AutomationId;
                                string? nativeClass = null;
                                if (current.NativeWindowHandle != 0)
                                {
                                    var handleClass = new StringBuilder(256);
                                    if (GetClassName(new IntPtr(current.NativeWindowHandle), handleClass, handleClass.Capacity) != 0)
                                        nativeClass = handleClass.ToString();
                                }
                                hierarchy.Add(new { name = name is not null && allowed.Contains(name) ? name : "[redacted]",
                                    controlType = current.ControlType.ProgrammaticName, automationId = current.AutomationId,
                                    runtimeId = child.GetRuntimeId(), nativeHandle = current.NativeWindowHandle,
                                    nativeClass, current.IsOffscreen, current.IsEnabled, parentControlType = parentType, parentAutomationId = parentId });
                            }
                        }
                        catch (ElementNotAvailableException) { names.Add("[transient UIA element unavailable]"); }
                    }
                    return new { handle = handle.ToInt64(), visible = IsWindowVisible(handle),
                        windowName = element.Current.Name, names, hierarchy };
                });
                Record("OBSERVED", "top-level-window", info);
            }
            if (handles.Count == 0) Record("INCONCLUSIVE", "top-level-window", new { reason = "No window observable on this desktop." });
            Record("OBSERVED", "process-state", new { pid, target.HasExited, target.Responding, windowCount = handles.Count });
            return handles.Count == 0 ? 2 : 0;
        }
        catch (Exception ex)
        {
            Record("INCONCLUSIVE", "read-only-process-observation", new { pid, reason = ex.GetType().Name,
                win32Error = ex is System.ComponentModel.Win32Exception win32 ? win32.NativeErrorCode : (int?)null });
            return 2;
        }
    }

    private static async Task<int> Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "observe") return await ObserveProcess(args);
        if ((args.Length != 2 && (args.Length != 3 || args[2] is not ("storage" or "storage-inprivate" or "held-resource" or "held-resource-close" or "loopback"))) || !Path.IsPathFullyQualified(args[0]) ||
            !string.Equals(Path.GetFileName(args[0]), "AegisBrowser.exe", StringComparison.OrdinalIgnoreCase) ||
            args[1].Length != 64 || !args[1].All(Uri.IsHexDigit))
        {
            Console.Error.WriteLine("Usage: RuntimeAcceptance.exe <absolute AegisBrowser.exe path> <expected SHA-256> [storage|storage-inprivate|held-resource|held-resource-close|loopback]");
            return 2;
        }

        var exe = Path.GetFullPath(args[0]);
        try
        {
            using (var stream = File.OpenRead(exe))
            {
                var actual = Convert.ToHexString(SHA256.HashData(stream));
                if (!string.Equals(actual, args[1], StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Application executable hash mismatch.");
                Record("OBSERVED", "executable", new { sha256 = actual });
            }
            await Ui(() => { Automation.AddAutomationEventHandler(WindowPattern.WindowOpenedEvent,
                AutomationElement.RootElement, TreeScope.Children, WindowOpened); return true; });
            if (args.Length == 3) return args[2] switch
            {
                "storage" => await RunStorage(exe),
                "storage-inprivate" => await RunInPrivateStorage(exe),
                "held-resource" => await RunHeldResource(exe),
                "loopback" => await RunLoopback(exe),
                _ => await RunHeldResourceWindowClose(exe)
            };
            var candidate = await StartCandidate(exe);
            await Invoke("Page 2");
            await WaitForTabs("Qualification two", 1, "page-two");
            await Invoke("Back");
            await WaitForTabs("Qualification one", 1, "back");
            await Invoke("Forward");
            await WaitForTabs("Qualification two", 1, "forward");
            await Invoke("New tab");
            await WaitForTabs("Qualification one", 2, "new-tab");
            await Invoke("Close tab");
            await WaitForTabs("Qualification two", 1, "close-tab");
            return await CloseCandidate(candidate);
        }
        catch (Exception ex)
        {
            // UIA absence, a missed event, timeout, or an unexpected app exit is
            // incomplete evidence; do not kill the app or fabricate an exit code.
            int? exitCode = null;
            try { if (browser?.HasExited == true) exitCode = browser.ExitCode; } catch { }
            Record("INCONCLUSIVE", "runtime-observation", new { reason = ex.GetType().Name,
                applicationPid = browser?.Id, exitCode, uiUnresponsive });
            return 2;
        }
        finally
        {
            if (!uiUnresponsive)
            {
                try { await Ui(() => { Automation.RemoveAllEventHandlers(); return true; }); }
                catch { /* A stuck provider cannot authorize termination of the application. */ }
            }
            foreach (var process in Browsers) process.Dispose();
            // Do not dispose Changed: a provider callback can still be executing.
        }
    }
}
