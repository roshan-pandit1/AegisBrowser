using AegisBrowser.Core;
using System.Reflection;
using System.Security.Cryptography;

// Fresh, test-owned files are intentionally retained for inspection. No WFP,
// native process launch, network calls, production profile, or cleanup occurs.
var root = Path.GetFullPath(Path.Combine("artifacts", "enforcement-journal-tests", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
var checks = 0;
void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException("FAIL: " + label);
    checks++;
}
void Reject(Action operation, string label)
{
    try { operation(); }
    catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or CryptographicException)
    { checks++; return; }
    throw new InvalidOperationException("FAIL: expected rejection: " + label);
}
string NewRoot(string name)
{
    var folder = Path.Combine(root, name);
    Directory.CreateDirectory(folder);
    return folder;
}
EnforcementOwnershipIdentity NewIdentity() => new(
    Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
    Guid.NewGuid(), 1234, DateTime.UtcNow.Ticks, Path.GetFullPath("browser.exe"), "S-1-15-2-123456-987654",
    new(2345, DateTime.UtcNow.Ticks, Guid.NewGuid(), Path.GetFullPath("gateway.exe"), "gateway-scope"),
    new("127.0.0.1", 32001, EnforcementTransport.Tcp), new("127.0.0.1", 32002, EnforcementTransport.Tcp),
    Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
static EnforcementJournalAnchor Anchor(EnforcementJournalSnapshot s) => new(s.Sequence, s.HeadSha256);
static string FilePath(string folder, EnforcementOwnershipIdentity identity) => Path.Combine(folder, identity.OwnerId.ToString("N") + ".ownership");

var identity = NewIdentity();
var key = RandomNumberGenerator.GetBytes(32);
var primary = NewRoot("primary");
EnforcementJournalSnapshot prepared, intentSnapshot;
using (var journal = EnforcementOwnershipJournal.Create(primary, identity, key))
{
    prepared = journal.Snapshot;
    Check(prepared.Sequence == 1 && prepared.Phase == OwnershipPhase.Prepared && prepared.Identity == identity, "prepared record");
    Reject(() => EnforcementOwnershipJournal.Create(primary, identity, key), "exclusive duplicate");
    Reject(() => journal.Append(OwnershipPhase.Installed, 1, 2, 3, 4), "skip install intent");
    var intent = journal.Append(OwnershipPhase.InstallIntent);
    intentSnapshot = intent;
    Check(intent.Sequence == 2 && intent.Phase == OwnershipPhase.InstallIntent, "install intent");
    Reject(() => journal.Append(OwnershipPhase.Installed, 1, 1, 3, 4), "duplicate filter IDs");
    Reject(() => journal.Append(OwnershipPhase.Installed, 1, 2, 0, 4), "partial filter IDs");
    Check(journal.Snapshot.Sequence == 2, "validation failures do not append");
}
var firstBytes = File.ReadAllBytes(FilePath(primary, identity));
EnforcementJournalSnapshot installed;
Reject(() => EnforcementOwnershipJournal.Open(primary, identity, key, new(2, prepared.HeadSha256)).Dispose(), "wrong anchor head");
Reject(() => EnforcementOwnershipJournal.Open(primary, identity, key, Anchor(prepared)).Dispose(), "stale anchor sequence");
Reject(() => EnforcementOwnershipJournal.Open(primary, identity, RandomNumberGenerator.GetBytes(32), Anchor(intentSnapshot)).Dispose(), "wrong authentication key");
Reject(() => EnforcementOwnershipJournal.Open(primary, identity with { SessionId = Guid.NewGuid() }, key, Anchor(intentSnapshot)).Dispose(), "foreign session");
Reject(() => EnforcementOwnershipJournal.Open(primary, identity with { BrowserExecutablePath = Path.GetFullPath("other.exe") }, key, Anchor(intentSnapshot)).Dispose(), "browser executable claim mismatch");
Reject(() => EnforcementOwnershipJournal.Open(primary, identity with { GatewayProcess = identity.GatewayProcess with { Pid = 9876 } }, key, Anchor(intentSnapshot)).Dispose(), "gateway process mismatch");
Reject(() => EnforcementOwnershipJournal.Open(primary, identity with { UpstreamEndpoint = new("127.0.0.1", 32003, EnforcementTransport.Tcp) }, key, Anchor(intentSnapshot)).Dispose(), "upstream endpoint mismatch");
using (var journal = EnforcementOwnershipJournal.Open(primary, identity, key, Anchor(intentSnapshot)))
{
    installed = journal.Append(OwnershipPhase.Installed, 11, 12, 13, 14);
    Check(installed.Sequence == 3 && installed.Phase == OwnershipPhase.Installed, "installed record");
    Reject(() => journal.Append(OwnershipPhase.RemovalIntent, 11, 12, 13, 15), "changed runtime ID");
    Reject(() => journal.Append(OwnershipPhase.RemovalIntent), "missing recorded runtime IDs");
    Check(journal.Append(OwnershipPhase.RemovalIntent, 11, 12, 13, 14).Sequence == 4, "removal intent");
    var removed = journal.Append(OwnershipPhase.Removed, 11, 12, 13, 14);
    Check(removed.Sequence == 5 && removed.Phase == OwnershipPhase.Removed, "removed phase");
    Reject(() => journal.Append(OwnershipPhase.InstallIntent), "cannot reactivate removed owner");
}

// Replay and truncation use separate newly created test files; source evidence
// remains untouched and the independently supplied expected anchor is newer.
var replay = NewRoot("replay");
File.WriteAllBytes(FilePath(replay, identity), firstBytes);
Reject(() => EnforcementOwnershipJournal.Open(replay, identity, key, Anchor(installed)).Dispose(), "replayed old journal");
var truncated = NewRoot("truncated");
File.WriteAllBytes(FilePath(truncated, identity), firstBytes[..^1]);
Reject(() => EnforcementOwnershipJournal.Open(truncated, identity, key, Anchor(intentSnapshot)).Dispose(), "truncated tag");
var tampered = NewRoot("tampered");
var changed = (byte[])firstBytes.Clone(); changed[changed.Length - 1] ^= 0x40;
File.WriteAllBytes(FilePath(tampered, identity), changed);
Reject(() => EnforcementOwnershipJournal.Open(tampered, identity, key, Anchor(intentSnapshot)).Dispose(), "modified authentication tag");
var badHeader = NewRoot("bad-header");
var invalid = (byte[])firstBytes.Clone(); invalid[0] ^= 0x01;
File.WriteAllBytes(FilePath(badHeader, identity), invalid);
Reject(() => EnforcementOwnershipJournal.Open(badHeader, identity, key, Anchor(intentSnapshot)).Dispose(), "modified header");
var priorSchema = NewRoot("prior-schema");
var v1Header = (byte[])firstBytes.Clone(); v1Header["AEGIS-WFP-OWNERSHIP-".Length] = (byte)'1';
File.WriteAllBytes(FilePath(priorSchema, identity), v1Header);
Reject(() => EnforcementOwnershipJournal.Open(priorSchema, identity, key, Anchor(intentSnapshot)).Dispose(), "v1 schema rejected without migration");
Reject(() => EnforcementOwnershipJournal.Open(primary, identity, key, new(0, new string('0', 64))).Dispose(), "missing trusted anchor");
Reject(() => EnforcementOwnershipJournal.Create(NewRoot("short-key"), NewIdentity(), new byte[31]).Dispose(), "short authentication key");
Reject(() => EnforcementOwnershipJournal.Create(NewRoot("duplicate-keys"), identity with { FilterV4Tcp = identity.ProviderKey }, key).Dispose(), "duplicate ownership keys");
var oversizedRoot = NewRoot("oversized");
var oversizedIdentity = identity with { GatewayProcess = identity.GatewayProcess with { ExecutablePath = Path.GetFullPath("gateway-" + new string('\u754c', 800) + ".exe") } };
Reject(() => EnforcementOwnershipJournal.Create(oversizedRoot, oversizedIdentity, key).Dispose(), "oversized encoded record rejected");
Check(File.ReadAllBytes(FilePath(oversizedRoot, oversizedIdentity)).Length == "AEGIS-WFP-OWNERSHIP-2\n"u8.Length, "oversized record writes no record bytes");

// Only one racing transition can commit. A valid journal must still reopen
// against its final snapshot after the other callers are rejected.
var concurrentRoot = NewRoot("concurrent");
var concurrentIdentity = NewIdentity();
var concurrentKey = RandomNumberGenerator.GetBytes(32);
EnforcementJournalSnapshot raceSnapshot;
using (var journal = EnforcementOwnershipJournal.Create(concurrentRoot, concurrentIdentity, concurrentKey))
{
    using var start = new ManualResetEventSlim(false);
    var tasks = Enumerable.Range(0, 12).Select(_ => Task.Run(() =>
    {
        start.Wait();
        try { journal.Append(OwnershipPhase.InstallIntent); return true; }
        catch (InvalidOperationException) { return false; }
    })).ToArray();
    start.Set();
    Task.WaitAll(tasks);
    Check(tasks.Count(t => t.Result) == 1, "one concurrent transition commits");
    raceSnapshot = journal.Snapshot;
    Check(raceSnapshot.Sequence == 2 && raceSnapshot.Phase == OwnershipPhase.InstallIntent, "concurrent journal snapshot");
}
using (var reopened = EnforcementOwnershipJournal.Open(concurrentRoot, concurrentIdentity, concurrentKey, Anchor(raceSnapshot)))
    Check(reopened.Snapshot == raceSnapshot, "concurrent result reopens with exact anchor");

// Inject an I/O failure on a dedicated synthetic instance by closing its
// backing handle. This proves a failed write poisons that instance; it does
// not simulate every possible partial write or storage failure.
var faultRoot = NewRoot("faulted");
var faultIdentity = NewIdentity();
using (var faulted = EnforcementOwnershipJournal.Create(faultRoot, faultIdentity, key))
{
    var field = typeof(EnforcementOwnershipJournal).GetField("file", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("Fault injection handle unavailable.");
    var backing = (FileStream)(field.GetValue(faulted) ?? throw new InvalidOperationException("Fault injection handle missing."));
    backing.SafeFileHandle.Dispose();
    Reject(() => faulted.Append(OwnershipPhase.InstallIntent), "injected I/O failure");
    Reject(() => { _ = faulted.Snapshot; }, "failed I/O poisons snapshot");
    Reject(() => faulted.Append(OwnershipPhase.InstallIntent), "failed I/O poisons further append");
}

Check(EnforcementRecoveryAssessment.Assess(installed, RecoveryProcessObservation.Unknown, RecoveryObjectObservation.ExactMatch) == RecoveryAssessment.RetainAndInvestigate, "unknown process retains");
Check(EnforcementRecoveryAssessment.Assess(installed, RecoveryProcessObservation.AliveOrReused, RecoveryObjectObservation.ExactMatch) == RecoveryAssessment.RetainAndInvestigate, "live or reused process retains");
Check(EnforcementRecoveryAssessment.Assess(installed, RecoveryProcessObservation.IndependentlyConfirmedExited, RecoveryObjectObservation.ForeignOrMismatched) == RecoveryAssessment.RetainAndInvestigate, "foreign objects retained");
Check(EnforcementRecoveryAssessment.Assess(installed, RecoveryProcessObservation.IndependentlyConfirmedExited, RecoveryObjectObservation.Unknown) == RecoveryAssessment.RetainAndInvestigate, "unknown objects retained");
Check(EnforcementRecoveryAssessment.Assess(installed, RecoveryProcessObservation.IndependentlyConfirmedExited, RecoveryObjectObservation.ExactMatch) == RecoveryAssessment.ExactOwnedObjectsObservedButRemovalNotAuthorized, "exact match does not authorize deletion");
Check(EnforcementRecoveryAssessment.Assess(installed, RecoveryProcessObservation.IndependentlyConfirmedExited, RecoveryObjectObservation.Absent) == RecoveryAssessment.OwnedObjectsObservedAbsent, "absence observation only");
Check(EnforcementRecoveryAssessment.Assess(intentSnapshot, RecoveryProcessObservation.IndependentlyConfirmedExited, RecoveryObjectObservation.ExactMatch) == RecoveryAssessment.RetainAndInvestigate, "unverified installation retains");
CryptographicOperations.ZeroMemory(key);
CryptographicOperations.ZeroMemory(concurrentKey);
Console.WriteLine($"ENFORCEMENT_JOURNAL_CHECKS={checks}");
