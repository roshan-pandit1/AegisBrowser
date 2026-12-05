using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AegisBrowser.Core;

/// <summary>
/// Qualification-profile reservation for Windows. Existing directory
/// ancestors are opened without following a leaf reparse point and are held
/// without delete sharing until the reservation is disposed. The normal
/// exclusive profile lease still arbitrates concurrent applications.
/// This reduces namespace replacement opportunities; it is not an atomic
/// filesystem containment boundary against a same-user or privileged actor.
/// </summary>
public sealed class WebView2ProfileReservation : IDisposable
{
    private readonly List<SafeFileHandle> directories;
    private readonly FileStream reservationLock;
    private readonly object disposeGate = new();
    private bool disposed;
    private bool releaseFailed;

    private WebView2ProfileReservation(string folder, ProfileLease lease, FileStream reservationLock, List<SafeFileHandle> directories)
    { Folder = folder; Lease = lease; this.reservationLock = reservationLock; this.directories = directories; }

    public string Folder { get; }
    public ProfileLease Lease { get; }

    public static WebView2ProfileReservation Acquire(string root, Guid profileId)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows directory reservations are required.");
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        if (!Path.IsPathFullyQualified(root)) throw new ArgumentException("An absolute qualification root is required.", nameof(root));
        var canonicalRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var driveRoot = Path.GetPathRoot(canonicalRoot);
        if (string.IsNullOrEmpty(driveRoot) || new DriveInfo(driveRoot).DriveType != DriveType.Fixed)
            throw new IOException("A local fixed drive is required for qualification profiles.");
        var parent = Directory.GetParent(canonicalRoot) ?? throw new IOException("A qualification root parent is required.");
        var folder = WebView2ProfilePaths.FolderFor(canonicalRoot, profileId);
        var handles = new List<SafeFileHandle>();
        ProfileLease? lease = null;
        FileStream? reservationLock = null;
        try
        {
            var ancestors = new Stack<DirectoryInfo>();
            for (DirectoryInfo? item = parent; item is not null; item = item.Parent) ancestors.Push(item);
            while (ancestors.Count > 0) handles.Add(OpenDirectory(ancestors.Pop().FullName));
            Directory.CreateDirectory(canonicalRoot);
            handles.Add(OpenDirectory(canonicalRoot));
            Directory.CreateDirectory(folder);
            handles.Add(OpenDirectory(folder));
            reservationLock = OpenReservationLock(Path.Combine(folder, ".qualification-reservation.lock"));
            // Keep the existing exclusive lock contract and hold directory
            // handles until after the lock has been released.
            lease = new ProfileLease(folder);
            WebView2ProfilePaths.CheckExistingDirectoryChain(folder);
            RejectExistingReparsePoints(folder);
            return new WebView2ProfileReservation(folder, lease, reservationLock, handles);
        }
        catch
        {
            try { lease?.Dispose(); }
            finally { try { reservationLock?.Dispose(); } finally { for (var i = handles.Count - 1; i >= 0; i--) handles[i].Dispose(); } }
            throw;
        }
    }

    public void Dispose()
    {
        lock (disposeGate)
        {
            if (disposed) return;
            if (releaseFailed) throw new IOException("Qualification reservation release previously failed; it remains retained for this process.");
            try { Lease.Dispose(); }
            catch { releaseFailed = true; throw; }
            // Do not release the independent lock or directory handles if the
            // profile lease reports a failed shutdown. Windows releases them
            // on process exit; this is not a cross-process crash guarantee.
            try { reservationLock.Dispose(); }
            catch { releaseFailed = true; throw; }
            for (var i = directories.Count - 1; i >= 0; i--) directories[i].Dispose();
            disposed = true;
        }
    }

    private static SafeFileHandle OpenDirectory(string path)
    {
        // FILE_LIST_DIRECTORY participates in Windows share checks; opening
        // with FILE_READ_ATTRIBUTES alone may not prevent a DELETE open.
        const uint listAndReadAttributes = 0x81, shareReadWrite = 0x3, openExisting = 3;
        const uint backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
        const uint directory = 0x10, reparse = 0x400;
        var handle = CreateFile(path, listAndReadAttributes, shareReadWrite, IntPtr.Zero, openExisting,
            backupSemantics | openReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid) { var error = Marshal.GetLastWin32Error(); handle.Dispose(); throw new IOException("A qualification directory could not be reserved.", new Win32Exception(error)); }
        if (!GetFileInformationByHandle(handle, out var info))
        { var error = Marshal.GetLastWin32Error(); handle.Dispose(); throw new IOException("A qualification directory could not be inspected.", new Win32Exception(error)); }
        if ((info.FileAttributes & directory) == 0 || (info.FileAttributes & reparse) != 0)
        { handle.Dispose(); throw new IOException("Linked or non-directory qualification paths are not supported."); }
        return handle;
    }

    private static FileStream OpenReservationLock(string path)
    {
        const uint genericReadWrite = 0xC0000000, openAlways = 4, openReparsePoint = 0x00200080;
        const uint directory = 0x10, reparse = 0x400;
        var handle = CreateFile(path, genericReadWrite, 0, IntPtr.Zero, openAlways, openReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid) { var error = Marshal.GetLastWin32Error(); handle.Dispose(); throw new IOException("The qualification profile is already reserved or unavailable.", new Win32Exception(error)); }
        if (!GetFileInformationByHandle(handle, out var info))
        { var error = Marshal.GetLastWin32Error(); handle.Dispose(); throw new IOException("The qualification reservation could not be inspected.", new Win32Exception(error)); }
        if ((info.FileAttributes & (directory | reparse)) != 0)
        { handle.Dispose(); throw new IOException("Linked qualification reservation files are not supported."); }
        try { return new FileStream(handle, FileAccess.ReadWrite); }
        catch { handle.Dispose(); throw; }
    }

    // Existing synthetic user-data trees can themselves contain linked
    // subdirectories. Inspect without following known reparse points and fail
    // closed on inaccessible or unexpectedly large trees. This scan is not
    // atomic and does not prevent replacement after inspection.
    private static void RejectExistingReparsePoints(string folder)
    {
        const int maxEntries = 100000, maxDepth = 64;
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((folder, 0));
        var entries = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = false,
            AttributesToSkip = 0, ReturnSpecialDirectories = false };
        while (pending.TryPop(out var current))
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(current.Path, "*", options))
            {
                if (++entries > maxEntries) throw new IOException("Qualification profile is too large to inspect.");
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked qualification profile contents are not supported.");
                if ((attributes & FileAttributes.Directory) == 0) continue;
                if (current.Depth >= maxDepth) throw new IOException("Qualification profile nesting is too deep to inspect.");
                pending.Push((path, current.Depth + 1));
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);
}
