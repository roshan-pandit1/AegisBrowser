using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

// Observes process identities only. It never opens profile files, reads command
// lines, or terminates a process. A snapshot is not proof of full quiescence.
internal sealed class ProcessTree : IDisposable
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Entry
    {
        internal uint Size, Usage, Pid;
        internal IntPtr Heap;
        internal uint Module, Threads, Parent;
        internal int Priority;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Image;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref Entry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr snapshot, ref Entry entry);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private readonly List<Process> retained = [];
    internal int Skipped { get; private set; }
    internal sealed record Observation(int Pid, DateTime CreationUtc, string Image, string? Version);

    internal Observation[] Capture(Process root)
    {
        var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
        var entries = new List<(uint Pid, uint Parent)>();
        try
        {
            var entry = new Entry { Size = (uint)Marshal.SizeOf<Entry>(), Image = "" };
            if (!Process32FirstW(snapshot, ref entry)) throw new Win32Exception(Marshal.GetLastWin32Error());
            do { entries.Add((entry.Pid, entry.Parent)); } while (Process32NextW(snapshot, ref entry));
        }
        finally { CloseHandle(snapshot); }
        var known = new Dictionary<uint, DateTime> { [(uint)root.Id] = root.StartTime.ToUniversalTime() };
        var result = new List<Observation>();
        var added = true;
        while (added)
        {
            added = false;
            foreach (var (pid, parent) in entries)
            {
                if (!known.TryGetValue(parent, out var parentStart) || known.ContainsKey(pid)) continue;
                Process? process = null;
                try
                {
                    process = Process.GetProcessById((int)pid);
                    _ = process.Handle;
                    var started = process.StartTime.ToUniversalTime();
                    if (started < parentStart) { process.Dispose(); continue; }
                    var module = process.MainModule;
                    result.Add(new(process.Id, started,
                        Path.GetFileName(module?.FileName ?? process.ProcessName), module?.FileVersionInfo.ProductVersion));
                    retained.Add(process);
                    known.Add(pid, started); added = true;
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
                { process?.Dispose(); Skipped++; }
            }
        }
        return result.ToArray();
    }

    internal (int Exited, int StillRunning, int Unknown) AfterRootExit()
    {
        var exited = 0; var running = 0; var unknown = 0;
        foreach (var process in retained)
        {
            try { if (process.HasExited) exited++; else running++; }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { unknown++; }
        }
        return (exited, running, unknown);
    }

    public void Dispose() { foreach (var process in retained) process.Dispose(); }
}
