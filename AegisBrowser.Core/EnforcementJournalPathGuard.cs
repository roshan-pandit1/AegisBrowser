using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AegisBrowser.Core;

/// <summary>
/// Windows-only research primitive that opens existing journal ancestors without
/// delete sharing, rejects reparse handles and opens a leaf without following
/// a final reparse point. The caller owns disposal. It does not create or verify
/// directory ACLs, protect against privileged or same-user handle attacks,
/// provide a trusted anchor, or authorize WFP mutation. A separately secured
/// service and independent process/filter verification remain mandatory.
/// </summary>
public sealed class EnforcementJournalPathGuard : IDisposable
{
    private const uint ReadAttributes = 0x80, GenericRead = 0x80000000, GenericWrite = 0x40000000;
    private const uint ShareRead = 1, ShareWrite = 2, OpenExisting = 3, CreateNew = 1;
    private const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000, WriteThrough = 0x80000000;
    private const uint ReparseAttribute = 0x400, DirectoryAttribute = 0x10;
    private readonly List<SafeFileHandle> ancestors;
    private readonly FileStream stream;
    private bool disposed;

    private EnforcementJournalPathGuard(List<SafeFileHandle> ancestors, FileStream stream)
    { this.ancestors = ancestors; this.stream = stream; }

    public Stream Stream => !disposed ? stream : throw new ObjectDisposedException(nameof(EnforcementJournalPathGuard));
    internal FileStream File => !disposed ? stream : throw new ObjectDisposedException(nameof(EnforcementJournalPathGuard));

    public static EnforcementJournalPathGuard Open(string directory, Guid owner, bool create)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory) || owner == Guid.Empty)
            throw new ArgumentException("A local absolute directory and nonempty owner are required.");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        string root = Path.GetPathRoot(full) ?? throw new ArgumentException("Invalid root.");
        if (root.Length != 3 || root[1] != ':' || root[2] != '\\')
            throw new ArgumentException("Only local drive paths are supported.");
        var held = new List<SafeFileHandle>();
        SafeFileHandle? leaf = null;
        try
        {
            string current = root;
            held.Add(OpenChecked(current, ReadAttributes, ShareRead | ShareWrite, OpenExisting,
                BackupSemantics | OpenReparsePoint, true));
            string tail = full.Substring(root.Length);
            foreach (var segment in tail.Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, segment);
                held.Add(OpenChecked(current, ReadAttributes, ShareRead | ShareWrite, OpenExisting,
                    BackupSemantics | OpenReparsePoint, true));
            }
            string path = Path.Combine(full, owner.ToString("N") + ".ownership");
            leaf = OpenChecked(path, GenericRead | GenericWrite, 0, create ? CreateNew : OpenExisting,
                OpenReparsePoint | WriteThrough, false);
            var stream = new FileStream(leaf, FileAccess.ReadWrite, 4096, false);
            leaf = null;
            return new(held, stream);
        }
        catch
        {
            leaf?.Dispose();
            for (int i = held.Count - 1; i >= 0; --i) held[i].Dispose();
            throw;
        }
    }

    private static SafeFileHandle OpenChecked(string path, uint access, uint share, uint creation, uint flags, bool directory)
    {
        var handle = CreateFile(path, access, share, IntPtr.Zero, creation, flags, IntPtr.Zero);
        if (handle.IsInvalid) { handle.Dispose(); throw new IOException("Cannot open the protected journal path.", new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error())); }
        try
        {
            if (!GetFileInformationByHandle(handle, out var information) ||
                (information.Attributes & ReparseAttribute) != 0 ||
                (!directory && information.Links != 1) ||
                ((information.Attributes & DirectoryAttribute) != 0) != directory)
                throw new IOException("Journal path identity or type is not acceptable.");
            var final = new StringBuilder(32768);
            uint length = GetFinalPathNameByHandle(handle, final, (uint)final.Capacity, 0);
            if (length == 0 || length >= final.Capacity) throw new IOException("Cannot resolve opened journal path.");
            string resolved = final.ToString();
            if (!resolved.StartsWith(@"\\?\", StringComparison.Ordinal) ||
                !string.Equals(Path.TrimEndingDirectorySeparator(resolved[4..]),
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Opened journal handle resolved to an unexpected path.");
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { stream.Dispose(); }
        finally { for (int i = ancestors.Count - 1; i >= 0; --i) ancestors[i].Dispose(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        internal uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh,
            WriteLow, WriteHigh, VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleFileInformation information);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFinalPathNameByHandleW")]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint length, uint flags);
}
