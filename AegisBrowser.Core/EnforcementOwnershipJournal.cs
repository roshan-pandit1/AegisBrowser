using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace AegisBrowser.Core;

// Journal inputs are claims supplied by a future privileged supervisor, not
// OS-verified process or filter identity. This journal never calls WFP and
// cannot authorize browser startup or remove a filter. A same-user attacker
// who can access the MAC key can forge records; an independent trusted key,
// anti-rollback anchor and protected storage owner remain prerequisites.
public enum OwnershipPhase : byte
{
    Prepared = 1, InstallIntent = 2, InstallUncertain = 3, Installed = 4,
    RemovalIntent = 5, RemovalUncertain = 6, Removed = 7
}

public sealed record EnforcementOwnershipIdentity(
    Guid ProfileId, Guid SessionId, Guid Generation, Guid OwnerId, Guid OwnerInstanceId,
    Guid BrowserInstanceId, int BrowserPid, long BrowserCreationUtcTicks, string BrowserExecutablePath, string PackageSid,
    EnforcementProcessClaim GatewayProcess, EnforcementEndpoint GatewayEndpoint, EnforcementEndpoint UpstreamEndpoint,
    Guid ProviderKey, Guid SublayerKey, Guid FilterV4Tcp, Guid FilterV4Udp, Guid FilterV6Tcp, Guid FilterV6Udp)
{
    public void Validate()
    {
        Guid[] identifiers = [ProfileId, SessionId, Generation, OwnerId, OwnerInstanceId,
            BrowserInstanceId, ProviderKey, SublayerKey, FilterV4Tcp, FilterV4Udp, FilterV6Tcp, FilterV6Udp];
        if (identifiers.Any(id => id == Guid.Empty) || BrowserPid <= 0 || BrowserCreationUtcTicks <= 0 ||
            string.IsNullOrWhiteSpace(BrowserExecutablePath) || BrowserExecutablePath.Length > 1024 || !Path.IsPathFullyQualified(BrowserExecutablePath) ||
            string.IsNullOrWhiteSpace(PackageSid) || PackageSid.Length > 184 ||
            !System.Text.RegularExpressions.Regex.IsMatch(PackageSid, @"^S-1-15-2(?:-[0-9]{1,10}){1,15}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            throw new ArgumentException("Invalid ownership identity.");
        ArgumentNullException.ThrowIfNull(GatewayProcess);
        ArgumentNullException.ThrowIfNull(GatewayEndpoint);
        ArgumentNullException.ThrowIfNull(UpstreamEndpoint);
        GatewayProcess.Validate();
        if (GatewayProcess.ExecutablePath.Length > 1024 || GatewayProcess.Pid == BrowserPid ||
            GatewayProcess.InstanceId == BrowserInstanceId ||
            string.Equals(GatewayProcess.IsolationScope, PackageSid, StringComparison.OrdinalIgnoreCase) ||
            !GatewayEndpoint.IsLoopback || GatewayEndpoint.Transport != EnforcementTransport.Tcp ||
            UpstreamEndpoint.Transport != EnforcementTransport.Tcp || GatewayEndpoint == UpstreamEndpoint)
            throw new ArgumentException("Invalid gateway identity or endpoint claim.");
        Guid[] keys = [ProviderKey, SublayerKey, FilterV4Tcp, FilterV4Udp, FilterV6Tcp, FilterV6Udp];
        if (keys.Distinct().Count() != keys.Length) throw new ArgumentException("WFP object keys must be distinct.");
    }
}

// An anchor must be acquired from independently protected, durable storage.
// Reading it from this journal does not establish rollback protection.
public readonly record struct EnforcementJournalAnchor(long Sequence, string HeadSha256);
public sealed record EnforcementJournalSnapshot(EnforcementOwnershipIdentity Identity, OwnershipPhase Phase,
    long Sequence, string HeadSha256, ulong V4TcpId, ulong V4UdpId, ulong V6TcpId, ulong V6UdpId);

public sealed class EnforcementOwnershipJournal : IDisposable
{
    private const int MaxRecord = 2048, MaxRecords = 4096;
    // V2 binds gateway process and exact endpoint claims. V1 is not migrated:
    // a future trusted recovery procedure must inspect it separately.
    private static readonly byte[] Magic = "AEGIS-WFP-OWNERSHIP-2\n"u8.ToArray();
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly FileStream file;
    private readonly EnforcementJournalPathGuard? pathGuard;
    private readonly byte[] key;
    private readonly object gate = new();
    private bool disposed;
    private bool poisoned;
    private EnforcementJournalSnapshot snapshot;

    private EnforcementOwnershipJournal(FileStream file, byte[] key, EnforcementJournalSnapshot snapshot,
        EnforcementJournalPathGuard? pathGuard = null)
    { this.file = file; this.key = key; this.snapshot = snapshot; this.pathGuard = pathGuard; }

    // Opt-in Windows path strengthening only; not a substitute for a trusted
    // service-owned ACL, independent anchor, authentication or WFP scope.
    public static EnforcementOwnershipJournal CreateGuarded(string root, EnforcementOwnershipIdentity identity, byte[] authenticationKey)
    {
        ArgumentNullException.ThrowIfNull(identity); identity.Validate();
        byte[] key = CopyKey(authenticationKey);
        EnforcementJournalPathGuard? guard = null;
        try
        {
            guard = EnforcementJournalPathGuard.Open(root, identity.OwnerId, true);
            var file = guard.File;
            file.Write(Magic); file.Flush(true);
            var initial = new EnforcementJournalSnapshot(identity, OwnershipPhase.Prepared, 0, new string('0', 64), 0, 0, 0, 0);
            var journal = new EnforcementOwnershipJournal(file, key, initial, guard);
            journal.Append(OwnershipPhase.Prepared);
            return journal;
        }
        catch { guard?.Dispose(); CryptographicOperations.ZeroMemory(key); throw; }
    }

    public static EnforcementOwnershipJournal OpenGuarded(string root, EnforcementOwnershipIdentity expected,
        byte[] authenticationKey, EnforcementJournalAnchor trustedAnchor)
    {
        ArgumentNullException.ThrowIfNull(expected); expected.Validate();
        if (trustedAnchor.Sequence < 1 || !TryDigest(trustedAnchor.HeadSha256, out _))
            throw new ArgumentException("An independent durable journal anchor is required.");
        byte[] key = CopyKey(authenticationKey);
        EnforcementJournalPathGuard? guard = null;
        try
        {
            guard = EnforcementJournalPathGuard.Open(root, expected.OwnerId, false);
            var current = ReadAll(guard.File, key, expected);
            if (current.Sequence != trustedAnchor.Sequence || !FixedHexEquals(current.HeadSha256, trustedAnchor.HeadSha256))
                throw new IOException("Ownership journal does not match the independent anchor.");
            return new(guard.File, key, current, guard);
        }
        catch { guard?.Dispose(); CryptographicOperations.ZeroMemory(key); throw; }
    }

    public EnforcementJournalSnapshot Snapshot
    {
        get { lock (gate) { EnsureUsable(); return snapshot; } }
    }

    public static EnforcementOwnershipJournal Create(string root, EnforcementOwnershipIdentity identity, byte[] authenticationKey)
    {
        ArgumentNullException.ThrowIfNull(identity); identity.Validate();
        byte[] key = CopyKey(authenticationKey);
        FileStream? file = null;
        try
        {
            var path = JournalPath(root, identity.OwnerId);
            RejectReparseAncestors(path);
            file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.WriteThrough);
            file.Write(Magic); file.Flush(true);
            var initial = new EnforcementJournalSnapshot(identity, OwnershipPhase.Prepared, 0, new string('0', 64), 0, 0, 0, 0);
            var journal = new EnforcementOwnershipJournal(file, key, initial);
            journal.Append(OwnershipPhase.Prepared);
            return journal;
        }
        catch { file?.Dispose(); CryptographicOperations.ZeroMemory(key); throw; }
    }

    // Exact trusted anchor required. A completed write followed by a crash
    // before independent anchor persistence fails closed as a mismatch.
    public static EnforcementOwnershipJournal Open(string root, EnforcementOwnershipIdentity expected,
        byte[] authenticationKey, EnforcementJournalAnchor trustedAnchor)
    {
        ArgumentNullException.ThrowIfNull(expected); expected.Validate();
        if (trustedAnchor.Sequence < 1 || !TryDigest(trustedAnchor.HeadSha256, out _))
            throw new ArgumentException("An independent durable journal anchor is required.");
        byte[] key = CopyKey(authenticationKey);
        FileStream? file = null;
        try
        {
            var path = JournalPath(root, expected.OwnerId);
            RejectReparseAncestors(path);
            file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.WriteThrough);
            var current = ReadAll(file, key, expected);
            if (current.Sequence != trustedAnchor.Sequence || !FixedHexEquals(current.HeadSha256, trustedAnchor.HeadSha256))
                throw new IOException("Ownership journal does not match the independent anchor.");
            return new(file, key, current);
        }
        catch { file?.Dispose(); CryptographicOperations.ZeroMemory(key); throw; }
    }

    public EnforcementJournalSnapshot Append(OwnershipPhase phase, ulong v4Tcp = 0, ulong v4Udp = 0, ulong v6Tcp = 0, ulong v6Udp = 0)
    {
        lock (gate)
        {
        EnsureUsable();
        if (!Allowed(snapshot.Sequence, snapshot.Phase, phase) || snapshot.Sequence >= MaxRecords)
            throw new InvalidOperationException("Invalid or exhausted ownership journal transition.");
        var priorHasIds = snapshot.V4TcpId != 0 && snapshot.V4UdpId != 0 && snapshot.V6TcpId != 0 && snapshot.V6UdpId != 0;
        bool any = (v4Tcp | v4Udp | v6Tcp | v6Udp) != 0;
        bool all = v4Tcp != 0 && v4Udp != 0 && v6Tcp != 0 && v6Udp != 0;
        if (any && (!all || new[] { v4Tcp, v4Udp, v6Tcp, v6Udp }.Distinct().Count() != 4))
            throw new ArgumentException("Runtime filter IDs must be nonzero and distinct if supplied.");
        if (priorHasIds && (!all || v4Tcp != snapshot.V4TcpId || v4Udp != snapshot.V4UdpId ||
            v6Tcp != snapshot.V6TcpId || v6Udp != snapshot.V6UdpId))
            throw new ArgumentException("Runtime filter IDs cannot change in a journal.");
        if (phase == OwnershipPhase.Installed && !all) throw new ArgumentException("Installed requires four observed runtime IDs.");
        var next = snapshot with { Sequence = snapshot.Sequence + 1, Phase = phase,
            V4TcpId = v4Tcp, V4UdpId = v4Udp, V6TcpId = v6Tcp, V6UdpId = v6Udp };
        byte[] body = Encode(next, snapshot.HeadSha256);
        if (body.Length > MaxRecord) throw new ArgumentException("Ownership record exceeds its size bound.");
        byte[] tag = HMACSHA256.HashData(key, body);
        string nextHead = Convert.ToHexString(SHA256.HashData(Combine(body, tag)));
        var committed = next with { HeadSha256 = nextHead };
        Span<byte> length = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(length, body.Length);
        try { file.Write(length); file.Write(body); file.Write(tag); file.Flush(true); }
        catch { poisoned = true; throw; }
        snapshot = committed;
        return snapshot;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            try { if (pathGuard is null) file.Dispose(); else pathGuard.Dispose(); }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
    }

    private void EnsureUsable()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (poisoned) throw new IOException("Ownership journal write outcome is uncertain; close and investigate.");
    }

    private static bool Allowed(long sequence, OwnershipPhase from, OwnershipPhase to) => sequence == 0
        ? to == OwnershipPhase.Prepared
        : (from, to) switch {
            (OwnershipPhase.Prepared, OwnershipPhase.InstallIntent) => true,
            (OwnershipPhase.InstallIntent, OwnershipPhase.InstallUncertain or OwnershipPhase.Installed) => true,
            (OwnershipPhase.Installed, OwnershipPhase.RemovalIntent) => true,
            (OwnershipPhase.RemovalIntent, OwnershipPhase.RemovalUncertain or OwnershipPhase.Removed) => true,
            _ => false };

    private static byte[] Encode(EnforcementJournalSnapshot s, string previous)
    {
        using var buffer = new MemoryStream();
        using var w = new BinaryWriter(buffer, Utf8, true);
        w.Write((byte)2); w.Write(s.Sequence); w.Write((byte)s.Phase); w.Write(Convert.FromHexString(previous));
        var i = s.Identity;
        foreach (var id in new[] { i.ProfileId, i.SessionId, i.Generation, i.OwnerId, i.OwnerInstanceId,
            i.BrowserInstanceId, i.ProviderKey, i.SublayerKey, i.FilterV4Tcp, i.FilterV4Udp, i.FilterV6Tcp, i.FilterV6Udp }) w.Write(id.ToByteArray());
        w.Write(i.BrowserPid); w.Write(i.BrowserCreationUtcTicks); w.Write(i.BrowserExecutablePath); w.Write(i.PackageSid);
        w.Write(i.GatewayProcess.Pid); w.Write(i.GatewayProcess.CreationTimeUtcTicks); w.Write(i.GatewayProcess.InstanceId.ToByteArray());
        w.Write(i.GatewayProcess.ExecutablePath); w.Write(i.GatewayProcess.IsolationScope);
        w.Write(i.GatewayEndpoint.Address); w.Write(i.GatewayEndpoint.Port); w.Write((byte)i.GatewayEndpoint.Transport);
        w.Write(i.UpstreamEndpoint.Address); w.Write(i.UpstreamEndpoint.Port); w.Write((byte)i.UpstreamEndpoint.Transport);
        w.Write(s.V4TcpId); w.Write(s.V4UdpId); w.Write(s.V6TcpId); w.Write(s.V6UdpId);
        w.Flush(); return buffer.ToArray();
    }

    private static EnforcementJournalSnapshot ReadAll(FileStream file, byte[] key, EnforcementOwnershipIdentity expected)
    {
        file.Position = 0;
        byte[] magic = new byte[Magic.Length]; file.ReadExactly(magic);
        if (!magic.AsSpan().SequenceEqual(Magic)) throw new IOException("Unsupported ownership journal header or schema version.");
        var current = new EnforcementJournalSnapshot(expected, OwnershipPhase.Prepared, 0, new string('0', 64), 0, 0, 0, 0);
        Span<byte> prefix = stackalloc byte[4];
        while (file.Position < file.Length)
        {
            if (current.Sequence >= MaxRecords) throw new IOException("Ownership journal exceeds its record bound.");
            file.ReadExactly(prefix);
            int size = BinaryPrimitives.ReadInt32LittleEndian(prefix);
            if (size is < 1 or > MaxRecord) throw new IOException("Invalid ownership record length.");
            byte[] body = new byte[size], tag = new byte[32]; file.ReadExactly(body); file.ReadExactly(tag);
            if (!CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(key, body), tag)) throw new IOException("Ownership record authentication failed.");
            using var r = new BinaryReader(new MemoryStream(body, false), Utf8, false);
            if (r.ReadByte() != 2) throw new IOException("Unsupported ownership record version.");
            long seq = r.ReadInt64(); var phase = (OwnershipPhase)r.ReadByte(); var previous = r.ReadBytes(32);
            if (previous.Length != 32 || seq != current.Sequence + 1 || !Allowed(current.Sequence, current.Phase, phase) ||
                !CryptographicOperations.FixedTimeEquals(previous, Convert.FromHexString(current.HeadSha256)))
                throw new IOException("Invalid ownership journal sequence or chain.");
            Guid[] ids = new Guid[12]; for (int n = 0; n < ids.Length; n++) ids[n] = new Guid(r.ReadBytes(16));
            int browserPid = r.ReadInt32(); long browserCreated = r.ReadInt64(); string browserPath = r.ReadString(), sid = r.ReadString();
            int gatewayPid = r.ReadInt32(); long gatewayCreated = r.ReadInt64(); Guid gatewayId = new(r.ReadBytes(16));
            string gatewayPath = r.ReadString(), gatewayScope = r.ReadString();
            var gateway = new EnforcementProcessClaim(gatewayPid, gatewayCreated, gatewayId, gatewayPath, gatewayScope);
            var gatewayEndpoint = new EnforcementEndpoint(r.ReadString(), r.ReadInt32(), (EnforcementTransport)r.ReadByte());
            var upstreamEndpoint = new EnforcementEndpoint(r.ReadString(), r.ReadInt32(), (EnforcementTransport)r.ReadByte());
            var identity = new EnforcementOwnershipIdentity(ids[0], ids[1], ids[2], ids[3], ids[4], ids[5], browserPid, browserCreated, browserPath, sid,
                gateway, gatewayEndpoint, upstreamEndpoint, ids[6], ids[7], ids[8], ids[9], ids[10], ids[11]);
            identity.Validate();
            if (identity != expected) throw new IOException("Foreign or stale ownership identity.");
            ulong a = r.ReadUInt64(), b = r.ReadUInt64(), c = r.ReadUInt64(), d = r.ReadUInt64();
            if (r.BaseStream.Position != r.BaseStream.Length ||
                ((a | b | c | d) != 0 && (a == 0 || b == 0 || c == 0 || d == 0 || new[] { a, b, c, d }.Distinct().Count() != 4)) ||
                (phase == OwnershipPhase.Installed && (a == 0 || b == 0 || c == 0 || d == 0)) ||
                (current.V4TcpId != 0 && (a != current.V4TcpId || b != current.V4UdpId || c != current.V6TcpId || d != current.V6UdpId)))
                throw new IOException("Invalid ownership record contents.");
            current = new(identity, phase, seq, Convert.ToHexString(SHA256.HashData(Combine(body, tag))), a, b, c, d);
        }
        if (current.Sequence == 0) throw new IOException("Ownership journal contains no records.");
        return current;
    }

    private static byte[] Combine(byte[] body, byte[] tag)
    { byte[] result = new byte[body.Length + tag.Length]; body.CopyTo(result, 0); tag.CopyTo(result, body.Length); return result; }
    private static byte[] CopyKey(byte[] authenticationKey)
    { if (authenticationKey is null || authenticationKey.Length != 32) throw new ArgumentException("A 256-bit journal authentication key is required."); return (byte[])authenticationKey.Clone(); }
    private static bool TryDigest(string? text, out byte[] bytes)
    { try { bytes = text is null ? [] : Convert.FromHexString(text); return bytes.Length == 32; } catch (FormatException) { bytes = []; return false; } }
    private static bool FixedHexEquals(string a, string b) => TryDigest(a, out var left) && TryDigest(b, out var right) && CryptographicOperations.FixedTimeEquals(left, right);

    private static string JournalPath(string root, Guid ownerId)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root)) throw new ArgumentException("An absolute existing journal root is required.");
        var canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!Directory.Exists(canonical)) throw new DirectoryNotFoundException("Journal root does not exist.");
        return Path.Combine(canonical, ownerId.ToString("N") + ".ownership");
    }
    private static void RejectReparseAncestors(string path)
    {
        // Non-atomic checks only. Trusted directory ACLs and a handle-relative,
        // race-resistant implementation are required for a security boundary.
        for (string? p = path; p is not null; p = Path.GetDirectoryName(p))
            if ((File.Exists(p) || Directory.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Reparse points are not supported in ownership journal paths.");
    }
}

public enum RecoveryAssessment { RetainAndInvestigate, ExactOwnedObjectsObservedButRemovalNotAuthorized, OwnedObjectsObservedAbsent }
public enum RecoveryObjectObservation { Unknown, ExactMatch, Absent, ForeignOrMismatched }
public enum RecoveryProcessObservation { Unknown, AliveOrReused, IndependentlyConfirmedExited }

public static class EnforcementRecoveryAssessment
{
    // Inputs are evidence claims, not authentication. This method never
    // removes anything and a positive result is not permission to do so.
    public static RecoveryAssessment Assess(EnforcementJournalSnapshot journal,
        RecoveryProcessObservation process, RecoveryObjectObservation objects)
    {
        ArgumentNullException.ThrowIfNull(journal);
        if (process != RecoveryProcessObservation.IndependentlyConfirmedExited ||
            objects is RecoveryObjectObservation.Unknown or RecoveryObjectObservation.ForeignOrMismatched)
            return RecoveryAssessment.RetainAndInvestigate;
        if (objects == RecoveryObjectObservation.Absent) return RecoveryAssessment.OwnedObjectsObservedAbsent;
        if (objects == RecoveryObjectObservation.ExactMatch && journal.Phase == OwnershipPhase.Installed)
            return RecoveryAssessment.ExactOwnedObjectsObservedButRemovalNotAuthorized;
        return RecoveryAssessment.RetainAndInvestigate;
    }
}
