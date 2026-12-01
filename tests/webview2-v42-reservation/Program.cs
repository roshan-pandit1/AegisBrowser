using AegisBrowser.Core;

if (!OperatingSystem.IsWindows()) { Console.WriteLine("NOT_RUN: Windows directory handles required."); return; }
var checks = 0;
void Check(bool ok) { checks++; if (!ok) throw new Exception("Reservation check failed: " + checks); }
void Reject(Action action) { try { action(); } catch (Exception e) when (e is IOException or ArgumentException) { checks++; return; } throw new Exception("Reservation refusal missing: " + (checks + 1)); }
var parent = Path.Combine(Environment.CurrentDirectory, "artifacts", "webview2-v42-reservation-tests", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(parent);
var root = Path.Combine(parent, "profiles");
var first = Guid.NewGuid(); var second = Guid.NewGuid();
Reject(() => WebView2ProfileReservation.Acquire("relative", first));
Reject(() => WebView2ProfileReservation.Acquire(root, Guid.Empty));
using (var a = WebView2ProfileReservation.Acquire(root, first))
{
    Check(a.Folder == WebView2ProfilePaths.FolderFor(root, first));
    Check(Directory.Exists(a.Folder));
    Reject(() => { using var duplicate = WebView2ProfileReservation.Acquire(root + Path.DirectorySeparatorChar, first); });
    using var b = WebView2ProfileReservation.Acquire(root, second);
    Check(!string.Equals(a.Folder, b.Folder, StringComparison.OrdinalIgnoreCase));
    Check(Directory.Exists(b.Folder));
    using (var attemptedDeleteHandle = Native.OpenForDelete(a.Folder)) Check(attemptedDeleteHandle.IsInvalid);
    // FileMode.Open for an exclusive lock must fail while the owner is alive.
    Reject(() => { using var conflict = new FileStream(Path.Combine(a.Folder, ".profile.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None); });
    var attempts = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
    {
        try { using var collision = WebView2ProfileReservation.Acquire(root, first); return false; }
        catch (IOException) { return true; }
    })).ToArray();
    Check((await Task.WhenAll(attempts)).All(value => value));
}
using (var positiveDeleteHandle = Native.OpenForDelete(WebView2ProfilePaths.FolderFor(root, first))) Check(!positiveDeleteHandle.IsInvalid);
using (var reopened = WebView2ProfileReservation.Acquire(root, first))
{
    Check(reopened.Folder == WebView2ProfilePaths.FolderFor(root, first));
    reopened.Dispose();
}
// Inject a lease revocation failure after its underlying stream has closed.
// The independent reservation lock must continue to reject a second opener.
var failedId = Guid.NewGuid();
var retained = WebView2ProfileReservation.Acquire(root, failedId);
using var revocation = retained.Lease.RegisterRevocation(() => throw new InvalidOperationException("Synthetic failure"));
try { retained.Dispose(); throw new Exception("Expected injected disposal failure."); }
catch (AggregateException) { Check(true); }
Reject(() => { using var duplicate = WebView2ProfileReservation.Acquire(root, failedId); });
Reject(() => retained.Dispose());
GC.KeepAlive(retained);
var linked = Path.Combine(parent, "linked-profiles");
var linkCreated = false;
try
{
    Directory.CreateSymbolicLink(linked, root);
    linkCreated = true;
}
catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.ComponentModel.Win32Exception)
{ Console.WriteLine("NOT_RUN: synthetic symbolic-link creation is not permitted."); }
if (linkCreated)
{
    Check((File.GetAttributes(linked) & FileAttributes.ReparsePoint) != 0);
    Reject(() => { using var unsafeReservation = WebView2ProfileReservation.Acquire(linked, Guid.NewGuid()); });
}
Console.WriteLine("PROFILE_RESERVATION_CHECKS=" + checks);

static class Native
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    // Opens a test-owned directory requesting DELETE access; never deletes or moves it.
    internal static Microsoft.Win32.SafeHandles.SafeFileHandle OpenForDelete(string path) =>
        CreateFile(path, 0x10000, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
}
