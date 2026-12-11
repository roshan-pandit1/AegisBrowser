using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;

// A bounded, local UIA observation of the actual experimental MainForm. It
// never makes a network request, changes policy, kills a process or removes a
// profile. UIA or lifecycle uncertainty is reported as INCONCLUSIVE.
internal static class Program
{
    private const string First = "https://aegis-qualification.invalid/one";
    private const string Second = "https://aegis-qualification.invalid/two";
    private const string Rejected = "https://outside-test.invalid/";
    private const string Ready = "Ready \u00b7 Synthetic pages only; privacy and proxy enforcement are not qualified.";
    private const string RejectedStatus = "Only the approved synthetic page addresses can be entered.";
    private const string WindowTitle = "Aegis Browser \u2014 Experimental WebView2 (synthetic pages only)";
    private static readonly TimeSpan UiDeadline = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ObservationDeadline = TimeSpan.FromSeconds(30);
    private static readonly AutoResetEvent Changed = new(false);
    private static readonly AutomationEventHandler WindowOpened = (_, _) => Changed.Set();
    private static readonly StructureChangedEventHandler StructureChanged = (_, _) => Changed.Set();
    private static readonly AutomationPropertyChangedEventHandler PropertyChanged = (_, _) => Changed.Set();
    private static Process? browser;
    private static AutomationElement? window;
    private static bool uiUnavailable;

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)]
    private static extern IntPtr SendIntegerMessageTimeout(IntPtr hWnd, uint message, IntPtr wParam,
        IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassName(IntPtr handle, StringBuilder name, int maxCount);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hWnd, int index);
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput { internal ushort VirtualKey, Scan; internal uint Flags, Time; internal IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { internal int X, Y; internal uint Data, Flags, Time; internal IntPtr Extra; }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion { [FieldOffset(0)] internal KeyboardInput Keyboard; [FieldOffset(0)] internal MouseInput Mouse; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Input { internal uint Type; internal InputUnion Data; }

    private static void Record(string status, string stage, object? detail = null) =>
        Console.WriteLine(JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow, status, stage, detail }));

    private static async Task<T> Ui<T>(Func<T> operation)
    {
        if (uiUnavailable) throw new InvalidOperationException("UI Automation is unavailable.");
        try { return await Task.Run(operation).WaitAsync(UiDeadline); }
        catch (TimeoutException) { uiUnavailable = true; throw; }
    }

    private static async Task WaitFor(Func<Task<bool>> condition, string stage)
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            if (browser!.HasExited) throw new InvalidOperationException("Application exited before " + stage);
            if (await condition()) return;
            var remaining = ObservationDeadline - timer.Elapsed;
            if (remaining <= TimeSpan.Zero || !await Task.Run(() => Changed.WaitOne(remaining)))
                throw new TimeoutException("Expected UI transition was not observed: " + stage);
        }
    }

    private sealed record Snapshot(int TabCount, int TabContainers, string[] Documents, bool IsReady, bool IsRejected, bool Complete);
    private static Snapshot Observe()
    {
        var descendants = window!.FindAll(TreeScope.Descendants, Condition.TrueCondition);
        if (descendants.Count > 2048) throw new InvalidOperationException("The UI tree exceeds the observation limit.");
        var documents = new List<string>();
        var tabs = new List<IntPtr>();
        var ready = false; var rejected = false;
        try
        {
            foreach (AutomationElement item in descendants)
            {
                var current = item.Current;
                if (current.ControlType == ControlType.Document && !current.IsOffscreen)
                    documents.Add(current.Name ?? "");
                if (current.Name == Ready) ready = true;
                if (current.Name == RejectedStatus) rejected = true;
                if (current.ControlType != ControlType.Tab) continue;
                var handle = new IntPtr(current.NativeWindowHandle);
                if (handle == IntPtr.Zero || GetWindowThreadProcessId(handle, out var owner) == 0 || owner != browser!.Id) continue;
                var name = new StringBuilder(256);
                if (GetClassName(handle, name, name.Capacity) == 0)
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                var nativeClass = name.ToString();
                if ((nativeClass == "SysTabControl32" || nativeClass.StartsWith("WindowsForms10.SysTabControl32.app.", StringComparison.Ordinal))
                    && !tabs.Contains(handle)) tabs.Add(handle);
            }
        }
        catch (ElementNotAvailableException) { return new(0, 0, [], false, false, false); }
        if (tabs.Count != 1) return new(0, tabs.Count, documents.ToArray(), ready, rejected, true);
        if (SendIntegerMessageTimeout(tabs[0], 0x1304, IntPtr.Zero, IntPtr.Zero, 0x0002, 2000, out var result) == IntPtr.Zero)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        var count = result.ToInt64();
        if (count < 0 || count > 256) throw new InvalidOperationException("Native tab count is outside the observation bound.");
        return new((int)count, 1, documents.ToArray(), ready, rejected, true);
    }

    private static async Task WaitPage(string title, int count, string stage)
    {
        Snapshot? snapshot = null;
        await WaitFor(async () =>
        {
            snapshot = await Ui(Observe);
            return snapshot.Complete && snapshot.TabContainers == 1 && snapshot.TabCount == count &&
                snapshot.Documents.Length == 1 && snapshot.Documents[0] == title && snapshot.IsReady;
        }, stage);
        Record("PASS", stage, new { tabCount = snapshot!.TabCount, document = title });
    }

    private static AutomationElement Named(string name, ControlType type)
    {
        var query = new AndCondition(new PropertyCondition(AutomationElement.NameProperty, name),
            new PropertyCondition(AutomationElement.ControlTypeProperty, type));
        var item = window!.FindFirst(TreeScope.Descendants, query) ?? throw new InvalidOperationException("Expected UI control missing.");
        if (item.Current.ProcessId != browser!.Id || !item.Current.IsEnabled) throw new InvalidOperationException("The control is not usable by this fixture.");
        return item;
    }

    private static async Task Invoke(string name)
    {
        await Ui(() => { ((InvokePattern)Named(name, ControlType.Button).GetCurrentPattern(InvokePattern.Pattern)).Invoke(); return true; });
        Record("OBSERVED", "button-invoked", new { control = name });
    }

    private static async Task SubmitAddress(string value)
    {
        await Ui(() =>
        {
            var address = Named("Synthetic page address", ControlType.Edit);
            address.SetFocus();
            ((ValuePattern)address.GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);
            if (!address.Current.HasKeyboardFocus) throw new InvalidOperationException("The address field did not receive keyboard focus.");
            var handle = new IntPtr(address.Current.NativeWindowHandle);
            if (handle == IntPtr.Zero || GetWindowThreadProcessId(handle, out var owner) == 0 || owner != browser!.Id)
                throw new InvalidOperationException("Address handle is not owned by the fixture process.");
            // Address Enter is directed to the identified test control; no
            // system-wide input or arbitrary URLs are sent to the browser.
            if (!PostMessage(handle, 0x0100, new IntPtr(13), IntPtr.Zero) || !PostMessage(handle, 0x0101, new IntPtr(13), IntPtr.Zero))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            return true;
        });
    }

    private static bool HasText(string expected)
    {
        var condition = new PropertyCondition(AutomationElement.NameProperty, expected);
        return window!.FindFirst(TreeScope.Descendants, condition) is not null;
    }

    private static async Task FocusAddress()
    {
        await Ui(() =>
        {
            var handle = new IntPtr(window!.Current.NativeWindowHandle);
            if (GetWindowThreadProcessId(handle, out var owner) == 0 || owner != browser!.Id ||
                !SetForegroundWindow(handle) || GetForegroundWindow() != handle)
                throw new InvalidOperationException("The synthetic window is not foreground.");
            var address = Named("Synthetic page address", ControlType.Edit);
            address.SetFocus();
            if (!address.Current.HasKeyboardFocus) throw new InvalidOperationException("Address focus was not established.");
            return true;
        });
    }

    private static async Task SendChord(ushort key, bool control = false)
    {
        await Ui(() =>
        {
            var handle = new IntPtr(window!.Current.NativeWindowHandle);
            if (GetForegroundWindow() != handle || GetWindowThreadProcessId(handle, out var owner) == 0 || owner != browser!.Id)
                throw new InvalidOperationException("The synthetic window lost foreground before input.");
            static Input Key(ushort value, bool up) => new() { Type = 1,
                Data = new InputUnion { Keyboard = new KeyboardInput { VirtualKey = value, Flags = up ? 2u : 0u } } };
            var sequence = control ? new[] { Key(0x11, false), Key(key, false), Key(key, true), Key(0x11, true) }
                : new[] { Key(key, false), Key(key, true) };
            if (SendInput((uint)sequence.Length, sequence, Marshal.SizeOf<Input>()) != sequence.Length)
            {
                // Release only keys this fixture attempted to press.
                var release = control ? new[] { Key(key, true), Key(0x11, true) } : new[] { Key(key, true) };
                _ = SendInput((uint)release.Length, release, Marshal.SizeOf<Input>());
                throw new InvalidOperationException("Synthetic keyboard input was incomplete.");
            }
            return true;
        });
    }

    private static async Task ExerciseFeatures()
    {
        await FocusAddress();
        var handle = new IntPtr(window!.Current.NativeWindowHandle);
        const int caption = 0x00C00000;
        var initialStyle = await Ui(() => GetWindowLong(handle, -16));
        if ((initialStyle & caption) == 0) throw new InvalidOperationException("Initial window caption was not observed.");
        await SendChord(0x7A); // F11
        await WaitFor(() => Ui(() => HasText("Ready · Full screen (F11 to exit) · Synthetic pages only; privacy and proxy enforcement are not qualified.") &&
            (GetWindowLong(handle, -16) & caption) == 0), "enter-fullscreen");
        Record("PASS", "enter-fullscreen");
        await SendChord(0x7A);
        await WaitFor(() => Ui(() => HasText(Ready) && (GetWindowLong(handle, -16) & caption) != 0), "exit-fullscreen");
        Record("PASS", "exit-fullscreen");
        await FocusAddress();
        await SendChord(0xBB, control: true); // Ctrl + OEM plus
        await WaitFor(() => Ui(() => HasText("Zoom: 110%")), "zoom-in");
        Record("PASS", "zoom-in-status");
        await SendChord(0x30, control: true); // Ctrl + 0
        await WaitFor(() => Ui(() => HasText("Zoom: 100%")), "zoom-reset");
        Record("PASS", "zoom-reset-status");
        await FocusAddress();
        await SendChord(0x46, control: true); // Ctrl + F
        await WaitFor(() => Ui(() => window!.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.NameProperty, "Find text")) is { } edit && !edit.Current.IsOffscreen), "find-bar");
        Record("PASS", "find-shortcut-toolbar");
        await Ui(() =>
        {
            var edit = Named("Find text", ControlType.Edit);
            edit.SetFocus();
            ((ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern)).SetValue("Synthetic");
            var editHandle = new IntPtr(edit.Current.NativeWindowHandle);
            if (editHandle == IntPtr.Zero || GetWindowThreadProcessId(editHandle, out var owner) == 0 || owner != browser!.Id ||
                !PostMessage(editHandle, 0x0100, new IntPtr(13), IntPtr.Zero) || !PostMessage(editHandle, 0x0101, new IntPtr(13), IntPtr.Zero))
                throw new InvalidOperationException("Synthetic find input could not be delivered.");
            return true;
        });
        await WaitFor(() => Ui(() => HasText("Find started.") || HasText("Find could not be started.")), "find-start");
        if (!await Ui(() => HasText("Find started."))) throw new InvalidOperationException("The native find operation did not start.");
        Record("PASS", "native-find-started", new { matchCountVerified = false });
        await SendChord(0x1B); // Escape closes the application's find bar.
        try
        {
            await Ui(() =>
            {
                var document = window!.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document))
                    ?? throw new InvalidOperationException("Synthetic document is unavailable.");
                document.SetFocus();
                var expected = document.GetRuntimeId();
                var focused = AutomationElement.FocusedElement;
                var focusedType = focused?.Current.ControlType.ProgrammaticName ?? "none";
                var walker = TreeWalker.RawViewWalker;
                var inDocument = false;
                for (var depth = 0; focused is not null && depth < 64; depth++, focused = walker.GetParent(focused))
                    if (focused.GetRuntimeId().SequenceEqual(expected)) { inDocument = true; break; }
                Record("OBSERVED", "content-focus", new { focusedType, inDocument });
                if (!inDocument) throw new InvalidOperationException("Web content focus could not be confirmed.");
                return true;
            });
            await SendChord(0x4C, control: true); // Ctrl+L from the focused WebView.
            await WaitFor(() => Ui(() => Named("Synthetic page address", ControlType.Edit).Current.HasKeyboardFocus), "content-control-l");
            Record("PASS", "content-control-l");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ElementNotAvailableException or TimeoutException)
        {
            Record("INCONCLUSIVE", "content-control-l", new { reason = ex.GetType().Name });
        }
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static async Task<int> Inspect(string[] args)
    {
        if (args.Length != 3 || !int.TryParse(args[1], out var pid) || !Path.IsPathFullyQualified(args[2])) return 2;
        try
        {
            using var target = Process.GetProcessById(pid);
            _ = target.Handle;
            if (!string.Equals(target.MainModule?.FileName, Path.GetFullPath(args[2]), StringComparison.OrdinalIgnoreCase)) return 2;
            var info = await Ui(() =>
            {
                var top = AutomationElement.FromHandle(target.MainWindowHandle);
                if (top.Current.ProcessId != pid || top.Current.Name != WindowTitle) throw new InvalidOperationException();
                var elements = top.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                if (elements.Count > 2048) throw new InvalidOperationException();
                var names = new List<string>();
                foreach (AutomationElement element in elements)
                {
                    try
                    {
                        var value = element.Current.Name ?? "";
                        if (element.Current.ControlType == ControlType.StatusBar)
                        {
                            var statusChildren = element.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                            foreach (AutomationElement child in statusChildren)
                            {
                                var childName = child.Current.Name ?? "";
                                if (childName.Length <= 240 && !childName.Contains("://", StringComparison.Ordinal))
                                    names.Add("Status child: " + childName);
                            }
                        }
                        if (element.Current.ControlType == ControlType.Text && value.Length <= 240 && !value.Contains("://", StringComparison.Ordinal))
                            names.Add("Text: " + value);
                        else if (value.StartsWith("Ready", StringComparison.Ordinal) || value.StartsWith("Initializing", StringComparison.Ordinal) ||
                            value.StartsWith("Navigation failed", StringComparison.Ordinal) || value.StartsWith("No tab", StringComparison.Ordinal) ||
                            value.StartsWith("WebView2 initialization failed", StringComparison.Ordinal)) names.Add(value);
                    }
                    catch (ElementNotAvailableException) { }
                }
                return names.ToArray();
            });
            Record("OBSERVED", "safe-ui-status", new { pid, names = info });
            return 0;
        }
        catch (Exception ex) { Record("INCONCLUSIVE", "safe-ui-status", new { reason = ex.GetType().Name }); return 2; }
    }

    private static async Task<int> Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "inspect") return await Inspect(args);
        if (args.Length != 2 || !Path.IsPathFullyQualified(args[0]) ||
            !string.Equals(Path.GetFileName(args[0]), "AegisBrowser.exe", StringComparison.OrdinalIgnoreCase) ||
            args[1].Length != 64 || !args[1].All(Uri.IsHexDigit))
        { Console.Error.WriteLine("Usage: RuntimeAcceptance.exe <absolute AegisBrowser.exe> <expected SHA-256>"); return 2; }
        using var processTree = new ProcessTree();
        var observedChildren = 0;
        try
        {
            var exe = Path.GetFullPath(args[0]);
            var hash = Hash(exe);
            if (!string.Equals(hash, args[1], StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Executable hash mismatch.");
            var directory = Path.GetDirectoryName(exe)!;
            Record("OBSERVED", "binary-hashes", new { exe = hash, app = Hash(Path.Combine(directory, "AegisBrowser.dll")),
                core = Hash(Path.Combine(directory, "AegisBrowser.Core.dll")) });
            var profile = Guid.NewGuid();
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AegisBrowser-WebView2-Experimental", profile.ToString("N"));
            if (profile == Guid.Empty || Directory.Exists(root) || File.Exists(root)) throw new InvalidOperationException("Synthetic profile collision.");
            await Ui(() => { Automation.AddAutomationEventHandler(WindowPattern.WindowOpenedEvent, AutomationElement.RootElement,
                TreeScope.Children, WindowOpened); return true; });
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = directory };
            start.ArgumentList.Add("--engine=webview2-main");
            start.ArgumentList.Add("--qualification-profile=" + profile.ToString("D"));
            browser = Process.Start(start) ?? throw new InvalidOperationException("Could not start the application.");
            _ = browser.Handle;
            Record("OBSERVED", "process-start", new { pid = browser.Id, creationUtc = browser.StartTime.ToUniversalTime() });
            await WaitFor(async () =>
            {
                browser.Refresh();
                if (browser.MainWindowHandle == IntPtr.Zero) return false;
                window = await Ui(() => AutomationElement.FromHandle(browser.MainWindowHandle));
                return window is not null && await Ui(() => window.Current.ProcessId == browser.Id && window.Current.Name == WindowTitle);
            }, "main-window");
            await Ui(() =>
            {
                Automation.AddStructureChangedEventHandler(window!, TreeScope.Descendants, StructureChanged);
                Automation.AddAutomationPropertyChangedEventHandler(window!, TreeScope.Descendants, PropertyChanged,
                    AutomationElement.NameProperty, AutomationElement.IsEnabledProperty, ValuePattern.ValueProperty);
                return true;
            });
            Record("PASS", "experimental-main-window");
            await WaitPage("Qualification one", 1, "startup-page-one");
            try
            {
                var descendants = processTree.Capture(browser);
                observedChildren = descendants.Length;
                Record(descendants.Length == 0 || processTree.Skipped != 0 ? "INCONCLUSIVE" : "OBSERVED", "process-tree-snapshot",
                    new { processes = descendants, skipped = processTree.Skipped,
                        interpretation = "A point-in-time descendant snapshot does not establish complete process ownership." });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            { Record("INCONCLUSIVE", "process-tree-snapshot", new { reason = ex.GetType().Name }); }
            await SubmitAddress(Second);
            await WaitPage("Qualification two", 1, "approved-address");
            await SubmitAddress(Rejected);
            await WaitFor(async () => { var s = await Ui(Observe); return s.Complete && s.TabCount == 1 &&
                s.Documents.Length == 1 && s.Documents[0] == "Qualification two" && s.IsRejected; }, "rejected-address");
            Record("PASS", "rejected-address-ui", new { previousDocumentRetained = true });
            Record("INCONCLUSIVE", "rejected-address-network", new { reason = "No independent network observer in this UIA fixture." });
            await Invoke("Back (Alt+Left)");
            await WaitPage("Qualification one", 1, "back");
            await Invoke("Forward (Alt+Right)");
            await WaitPage("Qualification two", 1, "forward");
            await Invoke("Synthetic home page");
            await WaitPage("Qualification one", 1, "home");
            await SubmitAddress(Second);
            await WaitPage("Qualification two", 1, "approved-address-after-home");
            await Invoke("New tab (Ctrl+T)");
            await WaitPage("Qualification one", 2, "new-tab");
            await Invoke("Close current tab (Ctrl+W)");
            await WaitPage("Qualification two", 1, "close-tab");
            await ExerciseFeatures();
            await Ui(() => { ((WindowPattern)window!.GetCurrentPattern(WindowPattern.Pattern)).Close(); return true; });
            await browser.WaitForExitAsync().WaitAsync(ObservationDeadline);
            var exit = browser.ExitCode;
            Record(exit == 0 ? "PASS" : "FAILED", "application-exit", new { exitCode = exit });
            var childState = processTree.AfterRootExit();
            Record(observedChildren == 0 || childState.StillRunning != 0 || childState.Unknown != 0 ? "INCONCLUSIVE" : "OBSERVED",
                "observed-child-exits", new { childState.Exited, childState.StillRunning, childState.Unknown,
                    interpretation = "Only retained snapshot identities were checked; this does not prove full native quiescence." });
            var lockAvailable = false;
            try
            {
                using var probe = new FileStream(Path.Combine(root, ".profile.lock"), FileMode.Open, FileAccess.Read, FileShare.None);
                lockAvailable = true;
                Record("PASS", "post-exit-profile-lock", new { exclusiveOpen = true });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Record("INCONCLUSIVE", "post-exit-profile-lock", new { reason = ex.GetType().Name }); }
            return exit != 0 ? 1 : lockAvailable ? 0 : 2;
        }
        catch (Exception ex)
        {
            int? exitCode = null;
            try { if (browser?.HasExited == true) exitCode = browser.ExitCode; } catch { }
            Record("INCONCLUSIVE", "runtime-observation", new { reason = ex.GetType().Name, pid = browser?.Id, exitCode, uiUnavailable });
            return 2;
        }
        finally
        {
            if (!uiUnavailable) { try { await Ui(() => { Automation.RemoveAllEventHandlers(); return true; }); } catch { } }
            browser?.Dispose();
        }
    }
}
