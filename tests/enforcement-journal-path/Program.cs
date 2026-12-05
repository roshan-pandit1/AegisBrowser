using AegisBrowser.Core;
using System.Reflection;
using System.Security.Cryptography;

if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
var dir = Path.Combine(Environment.CurrentDirectory, "artifacts", "journal-path-tests", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir); // Test-owned evidence is retained.
int checks = 0;
void Check(bool ok) { if (!ok) throw new Exception("Journal path check failed."); checks++; }
void Reject(Action action) { try { action(); } catch (Exception ex) when (ex is ArgumentException or IOException) { checks++; return; } throw new Exception("Expected rejection."); }
var id = Guid.NewGuid();
Reject(() => EnforcementJournalPathGuard.Open(dir, Guid.Empty, true));
Reject(() => EnforcementJournalPathGuard.Open("relative", id, true));
using (var first = EnforcementJournalPathGuard.Open(dir, id, true))
{
    first.Stream.WriteByte(42); first.Stream.Flush();
    Reject(() => EnforcementJournalPathGuard.Open(dir, id, false));
    Reject(() => EnforcementJournalPathGuard.Open(dir, id, true));
}
using (var second = EnforcementJournalPathGuard.Open(dir, id, false)) Check(second.Stream.ReadByte() == 42);
Reject(() => EnforcementJournalPathGuard.Open(dir, Guid.NewGuid(), false));
var journalId = new EnforcementOwnershipIdentity(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
    Guid.NewGuid(), 111, DateTime.UtcNow.Ticks, Path.GetFullPath("browser.exe"), "S-1-15-2-111-222",
    new(222, DateTime.UtcNow.Ticks, Guid.NewGuid(), Path.GetFullPath("gateway.exe"), "gateway-scope"),
    new("127.0.0.1", 11111, EnforcementTransport.Tcp), new("127.0.0.1", 11112, EnforcementTransport.Tcp),
    Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
byte[] key = RandomNumberGenerator.GetBytes(32);
EnforcementJournalSnapshot snap;
using (var journal = EnforcementOwnershipJournal.CreateGuarded(dir, journalId, key))
{
    var file = typeof(EnforcementOwnershipJournal).GetField("file", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(journal);
    var guard = (EnforcementJournalPathGuard)typeof(EnforcementOwnershipJournal).GetField("pathGuard", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(journal)!;
    Check(ReferenceEquals(file, guard.Stream));
    Reject(() => EnforcementJournalPathGuard.Open(dir, journalId.OwnerId, false));
    snap = journal.Append(OwnershipPhase.InstallIntent);
}
using (var journal = EnforcementOwnershipJournal.OpenGuarded(dir, journalId, key, new(snap.Sequence, snap.HeadSha256)))
    Check(journal.Snapshot == snap);
Reject(() => EnforcementOwnershipJournal.OpenGuarded(dir, journalId, key, new(1, snap.HeadSha256)).Dispose());
CryptographicOperations.ZeroMemory(key);
Console.WriteLine($"ENFORCEMENT_JOURNAL_PATH_CHECKS={checks}");
