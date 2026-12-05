using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Automation;

// Controlled, functional lease observation only. The application is never
// terminated by this tool, and no profile is removed or reused between runs.
internal static class Program
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan UiDeadline = TimeSpan.FromSeconds(10);
    private static readonly AutoResetEvent Changed = new(false);
    private static readonly AutomationEventHandler WindowOpened = (_, _) => Changed.Set();
    private static readonly StructureChangedEventHandler StructureChanged = (_, _) => Changed.Set();
    private static readonly AutomationPropertyChangedEventHandler PropertyChanged = (_, _) => Changed.Set();
    private static bool uiUnavailable;

    private static void Log(string status, string stage, object? detail = null) =>
        Console.WriteLine(JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, status, stage, detail }));

    private static async Task<T> Ui<T>(Func<T> action)
    {
        if (uiUnavailable) throw new InvalidOperationException("UI Automation is unavailable.");
        try { return await Task.Run(action).WaitAsync(UiDeadline); }
        catch (TimeoutException) { uiUnavailable = true; throw; }
    }

    private static async Task<T> AwaitObservation<T>(Process process, Func<Task<T?>> probe, string stage) where T : class
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            if (process.HasExited) throw new InvalidOperationException("Process exited before " + stage);
            var value = await probe();
            if (value is not null) return value;
            var remaining = Deadline - stopwatch.Elapsed;
            if (remaining <= TimeSpan.Zero || !await Task.Run(() => Changed.WaitOne(remaining)))
                throw new TimeoutException("Expected UI event not observed at " + stage);
        }
    }

    private static Process Start(string exe, Guid profileId)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        start.ArgumentList.Add("--engine=webview2");
        start.ArgumentList.Add("--qualification-profile=" + profileId.ToString("D"));
        var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start application.");
        _ = process.Handle; // Retain identity across waits, rather than trusting a PID alone.
        Log("OBSERVED", "process-start", new { pid = process.Id, creationUtc = process.StartTime.ToUniversalTime() });
        return process;
    }

    private static AutomationElement? FindWindow(Process process, string expectedName)
    {
        process.Refresh();
        var handle = process.MainWindowHandle;
        if (handle == IntPtr.Zero) return null;
        try
        {
            var element = AutomationElement.FromHandle(handle);
            return element is not null && element.Current.ProcessId == process.Id && element.Current.Name == expectedName ? element : null;
        }
        catch (ElementNotAvailableException) { return null; }
    }

    private static bool HasText(AutomationElement window, string exact)
    {
        try
        {
            var condition = new PropertyCondition(AutomationElement.NameProperty, exact);
            return window.FindFirst(TreeScope.Descendants, condition) is not null;
        }
        catch (ElementNotAvailableException) { return false; }
    }

    private static bool IsSharingViolation(string path)
    {
        try { using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None); return false; }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33) { return true; }
    }

    private static async Task<int> Main(string[] args)
    {
        if (args.Length != 2 || !Path.IsPathFullyQualified(args[0]) ||
            !string.Equals(Path.GetFileName(args[0]), "AegisBrowser.exe", StringComparison.OrdinalIgnoreCase) ||
            args[1].Length != 64 || !args[1].All(Uri.IsHexDigit))
        { Console.Error.WriteLine("Usage: LeaseAcceptance.exe <absolute AegisBrowser.exe path> <expected SHA-256>"); return 2; }
        Process? first = null, second = null;
        try
        {
            var exe = Path.GetFullPath(args[0]);
            using (var stream = File.OpenRead(exe))
            {
                var actual = Convert.ToHexString(SHA256.HashData(stream));
                if (!string.Equals(actual, args[1], StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Application hash mismatch.");
                Log("OBSERVED", "executable", new { sha256 = actual });
            }
            var profile = Guid.NewGuid();
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AegisBrowser-WebView2-Qualification", profile.ToString("N"));
            if (profile == Guid.Empty || Directory.Exists(root) || File.Exists(root)) throw new InvalidOperationException("Synthetic profile collision.");
            var lockFile = Path.Combine(root, ".profile.lock");
            await Ui(() => { Automation.AddAutomationEventHandler(WindowPattern.WindowOpenedEvent, AutomationElement.RootElement,
                TreeScope.Children, WindowOpened); return true; });
            first = Start(exe, profile);
            var firstWindow = await AwaitObservation(first, () => Ui(() => FindWindow(first, "Aegis Browser — WebView2 synthetic qualification only")), "first-window");
            await Ui(() =>
            {
                Automation.AddStructureChangedEventHandler(firstWindow, TreeScope.Descendants, StructureChanged);
                Automation.AddAutomationPropertyChangedEventHandler(firstWindow, TreeScope.Descendants, PropertyChanged, AutomationElement.NameProperty);
                return true;
            });
            await AwaitObservation(first, async () => await Ui(() => HasText(firstWindow,
                "Ready | Synthetic pages only; no network containment claim.")) ? firstWindow : null, "first-ready");
            if (!IsSharingViolation(lockFile)) { Log("FAILED", "first-profile-lock", new { reason = "Exclusive open succeeded while application was running." }); return 1; }
            Log("PASS", "first-profile-lock", new { sharingViolation = true });
            second = Start(exe, profile);
            var errorWindow = await AwaitObservation(second, () => Ui(() => FindWindow(second, "Aegis Browser")), "second-error-dialog");
            var observation = await Ui(() =>
            {
                var elements = errorWindow.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                if (elements.Count > 256) throw new InvalidOperationException("Error dialog exceeded UI observation bound.");
                var expectedPrefix = false;
                var lockIdentity = false;
                var conflict = false;
                AutomationElement? ok = null;
                foreach (AutomationElement element in elements)
                {
                    var current = element.Current;
                    var name = current.Name ?? "";
                    expectedPrefix |= name.Contains("Aegis Browser could not start. The profile may already be open.", StringComparison.Ordinal);
                    lockIdentity |= name.Contains(".profile.lock", StringComparison.OrdinalIgnoreCase);
                    conflict |= name.Contains("used by another process", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("sharing violation", StringComparison.OrdinalIgnoreCase);
                    if (current.ControlType == ControlType.Button && name == "OK") ok = element;
                }
                if (ok is null || !expectedPrefix) throw new InvalidOperationException("Expected PID-owned error dialog not confirmed.");
                return (expectedPrefix, lockIdentity, conflict, ok);
            });
            Log(observation.lockIdentity && observation.conflict ? "PASS" : "INCONCLUSIVE", "duplicate-profile-dialog",
                new { observation.expectedPrefix, lockFileReferenced = observation.lockIdentity, sharingConflictText = observation.conflict });
            await Ui(() => { ((InvokePattern)observation.ok.GetCurrentPattern(InvokePattern.Pattern)).Invoke(); return true; });
            await second.WaitForExitAsync().WaitAsync(Deadline);
            var secondExit = second.ExitCode;
            Log(secondExit == 1 ? "PASS" : "FAILED", "duplicate-process-exit", new { exitCode = secondExit });
            var firstHealthy = !first.HasExited && await Ui(() => HasText(firstWindow,
                "Ready | Synthetic pages only; no network containment claim."));
            Log(firstHealthy ? "PASS" : "INCONCLUSIVE", "first-instance-still-ready");
            if (!firstHealthy) return 2;
            await Ui(() => { ((WindowPattern)firstWindow.GetCurrentPattern(WindowPattern.Pattern)).Close(); return true; });
            await first.WaitForExitAsync().WaitAsync(Deadline);
            var firstExit = first.ExitCode;
            Log(firstExit == 0 ? "PASS" : "FAILED", "first-process-exit", new { exitCode = firstExit });
            using (var probe = new FileStream(lockFile, FileMode.Open, FileAccess.Read, FileShare.None))
                Log("PASS", "post-exit-profile-lock", new { exclusiveOpen = true });
            return secondExit != 1 || firstExit != 0 ? 1 : observation.lockIdentity && observation.conflict ? 0 : 2;
        }
        catch (Exception ex)
        {
            // Never print exception text: an error may contain the synthetic path.
            Log("INCONCLUSIVE", "lease-acceptance", new { reason = ex.GetType().Name,
                firstPid = first?.Id, secondPid = second?.Id, uiUnavailable });
            return 2;
        }
        finally
        {
            if (!uiUnavailable) { try { await Ui(() => { Automation.RemoveAllEventHandlers(); return true; }); } catch { } }
            first?.Dispose(); second?.Dispose();
            // A UIA callback may still be in flight; do not dispose Changed here.
        }
    }
}
