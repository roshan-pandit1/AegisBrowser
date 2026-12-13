using System.Globalization;
using Microsoft.Data.Sqlite;

namespace AegisBrowser.Core;

/// <summary>Versioned manager metadata; never opens or moves Chromium's data files.</summary>
public sealed class ProfileRepository : IProfileRepository
{
    public const int CurrentVersion = 1;
    public const int CurrentSchemaVersion = 3;
    public const string DatabaseFileName = "profile-metadata.sqlite3";
    public const string BackupDirectoryName = "metadata-backups";
    private readonly string root;
    private string DatabasePath => Path.Combine(root, DatabaseFileName);

    public ProfileRepository(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("A profile root is required.", nameof(root));
        this.root = Path.GetFullPath(root);
    }

    public ProfileDefinition? GetBySlug(string slug)
    {
        slug = NormalizeSlug(slug);
        if (!Directory.Exists(root)) return null;
        CheckNotLink(root);
        if (!Exists(DatabasePath)) return null;
        return WithStore(db => ReadBySlug(db, slug));
    }

    public IReadOnlyList<ProfileDefinition> List()
    {
        if (!Directory.Exists(root)) return Array.Empty<ProfileDefinition>();
        CheckNotLink(root);
        if (!Exists(DatabasePath)) return Array.Empty<ProfileDefinition>();
        return WithStore(db =>
        {
            using var command = Command(db, null, "SELECT slug FROM profiles ORDER BY slug COLLATE NOCASE, slug");
            using var reader = command.ExecuteReader();
            var slugs = new List<string>();
            while (reader.Read()) slugs.Add(reader.GetString(0));
            reader.Close();
            return (IReadOnlyList<ProfileDefinition>)slugs.Select(slug => ReadBySlug(db, slug)!).ToArray();
        });
    }

    public ProfileDefinition Create(string slug) => Create(new ProfileDraft(slug, NormalizeSlug(slug), "", [], []));

    public ProfileDefinition Create(ProfileDraft draft) => CreateConfigured(draft, new ProfileSettingsSnapshot(null, null), null);

    public ProfileDefinition CreateConfigured(
        ProfileDraft draft,
        ProfileSettingsSnapshot settings,
        ProfileDefinition? source,
        bool enableDeviceFingerprint = true,
        FingerprintIsolationMode? fingerprintMode = null)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(settings);
        ProfileSettings.Validate(settings);
        var effectiveFpMode = fingerprintMode ?? (enableDeviceFingerprint ? FingerprintIsolationMode.FullDeterministic : FingerprintIsolationMode.Off);
        if (!Enum.IsDefined(effectiveFpMode))
            throw new ArgumentException("Unsupported fingerprint isolation mode.", nameof(fingerprintMode));
        var slug = NormalizeSlug(draft.Slug);
        var definition = NewDefinition(slug) with { DisplayName = draft.DisplayName, Notes = draft.Notes, Tags = draft.Tags, Folders = draft.Folders };
        // Validate before creating the database or profile directory.
        Validate(definition);
        return WithStore(db =>
        {
            if (source is not null)
            {
                var current = ReadBySlug(db, source.Slug);
                if (current is null || !MatchesSnapshot(current, source))
                    throw new IOException("The source profile changed; reload it before duplicating.");
                new ProxyRepository(root).EnsurePortableSafeLocked(source);
            }
            CheckProfilePath(slug, mustExist: false);
            if (ReadBySlug(db, slug) is not null) throw new IOException("That browser profile already has metadata.");
            using var transaction = db.BeginTransaction();
            Insert(db, transaction, definition);
            var existingFingerprints = ReadAllDeviceFingerprints(db, transaction);
            var generatedFingerprint = DeviceFingerprintGenerator.CreateUnique(
                existingFingerprints,
                enabled: effectiveFpMode != FingerprintIsolationMode.Off,
                mode: effectiveFpMode);
            UpsertDeviceFingerprintCore(db, transaction, definition.Id, generatedFingerprint, FormatTime(definition.UpdatedUtc));
            var directoryCreated = false;
            try
            {
                new ProfileCatalog(root).Create(slug, staging => ProfileSettings.Write(staging, settings));
                directoryCreated = true;
                transaction.Commit();
                return definition;
            }
            catch (Exception ex) when (directoryCreated)
            {
                // Another process may already have opened it. Never remove it as rollback.
                throw new IOException("The profile folder was created but metadata could not be committed. " +
                    "The folder was retained; opening it later can retry migration.", ex);
            }
        });
    }

    internal static bool MatchesSnapshot(ProfileDefinition current, ProfileDefinition snapshot) =>
        current.Id == snapshot.Id && current.Revision == snapshot.Revision && current.Slug == snapshot.Slug &&
        current.MetadataVersion == snapshot.MetadataVersion && current.DisplayName == snapshot.DisplayName && current.Notes == snapshot.Notes &&
        current.MetadataCreatedUtc == snapshot.MetadataCreatedUtc && current.UpdatedUtc == snapshot.UpdatedUtc &&
        current.Tags.ToHashSet(StringComparer.Ordinal).SetEquals(snapshot.Tags) && current.Folders.ToHashSet(StringComparer.Ordinal).SetEquals(snapshot.Folders);

    internal T WithExpectedProfile<T>(ProfileDefinition expected, Func<T> action) => WithStore(db =>
    {
        var current = ReadBySlug(db, expected.Slug);
        if (current is null || !MatchesSnapshot(current, expected)) throw new IOException("Profile changed; refresh before applying settings.");
        return action();
    });

    public ProfileDefinition GetOrMigrate(string slug, ProfileLease lease)
    {
        slug = NormalizeSlug(slug);
        ArgumentNullException.ThrowIfNull(lease);
        if (!lease.IsHeldFor(BrowserPolicy.ProfilePath(root, slug)))
            throw new IOException("The matching profile lease must be held before opening or migrating metadata.");
        return WithStore(db =>
        {
            CheckProfilePath(slug, mustExist: true);
            var existing = ReadBySlug(db, slug);
            if (existing is not null)
            {
                if (ReadDeviceFingerprintCore(db, null, existing.Id) is null)
                {
                    using var ensureTx = db.BeginTransaction();
                    var siblings = ReadAllDeviceFingerprints(db, ensureTx);
                    var migratedFp = DeviceFingerprintGenerator.CreateUnique(siblings, enabled: false);
                    UpsertDeviceFingerprintCore(db, ensureTx, existing.Id, migratedFp, FormatTime(DateTimeOffset.UtcNow));
                    ensureTx.Commit();
                }
                return existing;
            }

            // A consistent, validated snapshot is required before importing a legacy directory.
            BackupBeforeMigration(db);
            var definition = NewDefinition(slug);
            using var transaction = db.BeginTransaction();
            Insert(db, transaction, definition);
            var existingFingerprints = ReadAllDeviceFingerprints(db, transaction);
            var legacyFingerprint = DeviceFingerprintGenerator.CreateUnique(existingFingerprints, enabled: false);
            UpsertDeviceFingerprintCore(db, transaction, definition.Id, legacyFingerprint, FormatTime(definition.UpdatedUtc));
            transaction.Commit();
            return definition;
        });
    }

    public ProfileDefinition Update(ProfileDefinition candidate, long expectedRevision)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        Validate(candidate);
        if (expectedRevision < 1 || expectedRevision != candidate.Revision)
            throw new ArgumentException("An exact current revision is required.", nameof(expectedRevision));
        return WithStore(db => UpdateCore(db, candidate, expectedRevision));
    }

    private static ProfileDefinition UpdateCore(SqliteConnection db, ProfileDefinition candidate, long expectedRevision)
    {
        var current = ReadBySlug(db, candidate.Slug) ?? throw new IOException("Profile metadata was not found.");
        if (current.Id != candidate.Id || current.MetadataCreatedUtc != candidate.MetadataCreatedUtc || current.Revision != expectedRevision)
            throw new IOException("Profile metadata changed; reload it before saving.");
        var now = DateTimeOffset.UtcNow;
        if (now < current.UpdatedUtc) now = current.UpdatedUtc;
        var updated = candidate with { Revision = checked(expectedRevision + 1), UpdatedUtc = now };
        using var transaction = db.BeginTransaction();
        using (var command = Command(db, transaction, "UPDATE profiles SET display_name=$display, notes=$notes, updated_utc=$updated, revision=$next WHERE id=$id AND revision=$expected"))
        {
            command.Parameters.AddWithValue("$display", updated.DisplayName); command.Parameters.AddWithValue("$notes", updated.Notes);
            command.Parameters.AddWithValue("$updated", FormatTime(updated.UpdatedUtc)); command.Parameters.AddWithValue("$next", updated.Revision);
            command.Parameters.AddWithValue("$id", updated.Id.ToString("D")); command.Parameters.AddWithValue("$expected", expectedRevision);
            if (command.ExecuteNonQuery() != 1) throw new IOException("Profile metadata changed; reload it before saving.");
        }
        ReplaceLabels(db, transaction, updated);
        transaction.Commit();
        return updated;
    }

    internal void CreateConsistentSnapshot(string destination)
    {
        WithStore(db =>
        {
            using (new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            using var backup = Open(destination, SqliteOpenMode.ReadWrite);
            db.BackupDatabase(backup);
            Execute(backup, null, "PRAGMA journal_mode=DELETE");
            ValidateDatabase(backup);
            return 0;
        });
    }

    internal static ProfileDefinition ReadSnapshotProfile(string path, string slug)
    {
        try
        {
            CheckNotLink(path);
            foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
                if (Exists(path + suffix)) throw new IOException("Backup database has unexpected sidecar files.");
            using var db = Open(path, SqliteOpenMode.ReadOnly);
            ValidateDatabase(db);
            return ReadBySlug(db, NormalizeSlug(slug)) ?? throw new IOException("The backup does not contain that profile.");
        }
        catch (SqliteException ex) { throw new IOException("Backup metadata is corrupt or incompatible.", ex); }
    }

    internal ProfileDefinition RestoreMetadata(ProfileDefinition snapshot, ProfileDefinition expected, ProfileLease lease)
    {
        if (!lease.IsHeldFor(BrowserPolicy.ProfilePath(root, expected.Slug))) throw new IOException("Close the profile before restoring metadata.");
        if (snapshot.Id != expected.Id || snapshot.Slug != expected.Slug || snapshot.MetadataCreatedUtc != expected.MetadataCreatedUtc)
            throw new IOException("Backup identity does not match this profile; restore it as a new profile instead.");
        var candidate = expected with { DisplayName = snapshot.DisplayName, Notes = snapshot.Notes, Tags = snapshot.Tags, Folders = snapshot.Folders };
        Validate(candidate);
        return WithStore(db =>
        {
            var current = ReadBySlug(db, expected.Slug);
            if (current is null || !MatchesSnapshot(current, expected)) throw new IOException("Profile metadata changed after the restore preview; refresh and retry.");
            // A consistent validated copy of the current database is required first.
            BackupBeforeMigration(db);
            var updated = UpdateCore(db, candidate, expected.Revision);
            var verified = ReadBySlug(db, expected.Slug);
            if (verified is null || !MatchesSnapshot(verified, updated)) throw new IOException("Restore verification failed; retain the safety backup for recovery.");
            return updated;
        });
    }

    public DeviceFingerprintProfile? GetDeviceFingerprint(Guid profileId)
    {
        if (profileId == Guid.Empty) throw new ArgumentException("A profile ID is required.", nameof(profileId));
        if (!Directory.Exists(root)) return null;
        CheckNotLink(root);
        if (!Exists(DatabasePath)) return null;
        return WithStore(db => ReadDeviceFingerprintCore(db, null, profileId));
    }

    public DeviceFingerprintProfile? GetDeviceFingerprintBySlug(string slug)
    {
        slug = NormalizeSlug(slug);
        if (!Directory.Exists(root)) return null;
        CheckNotLink(root);
        if (!Exists(DatabasePath)) return null;
        return WithStore(db =>
        {
            var profile = ReadBySlug(db, slug);
            return profile is null ? null : ReadDeviceFingerprintCore(db, null, profile.Id);
        });
    }

    public DeviceFingerprintProfile SaveDeviceFingerprint(ProfileDefinition expected, DeviceFingerprintProfile fingerprint)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(fingerprint);
        fingerprint.Validate();
        return WithStore(db =>
        {
            var current = ReadBySlug(db, expected.Slug);
            if (current is null || !MatchesSnapshot(current, expected))
                throw new IOException("Profile metadata changed; reload it before saving device profile settings.");
            using var tx = db.BeginTransaction();
            UpsertDeviceFingerprintCore(db, tx, current.Id, fingerprint, FormatTime(DateTimeOffset.UtcNow));
            tx.Commit();
            return fingerprint;
        });
    }

    public DeviceFingerprintProfile SetDeviceFingerprintEnabled(ProfileDefinition expected, bool enabled) =>
        SetDeviceFingerprintMode(expected, enabled ? FingerprintIsolationMode.FullDeterministic : FingerprintIsolationMode.Off);

    public DeviceFingerprintProfile SetDeviceFingerprintMode(ProfileDefinition expected, FingerprintIsolationMode mode)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (!Enum.IsDefined(mode))
            throw new ArgumentException("Unsupported fingerprint isolation mode.", nameof(mode));
        return WithStore(db =>
        {
            var current = ReadBySlug(db, expected.Slug);
            if (current is null || !MatchesSnapshot(current, expected))
                throw new IOException("Profile metadata changed; reload it before saving device profile settings.");
            using var tx = db.BeginTransaction();
            var existing = ReadDeviceFingerprintCore(db, tx, current.Id);
            var updated = existing is not null
                ? existing with { Mode = mode }
                : DeviceFingerprintGenerator.CreateUnique(
                    ReadAllDeviceFingerprints(db, tx),
                    enabled: mode != FingerprintIsolationMode.Off,
                    mode: mode);
            UpsertDeviceFingerprintCore(db, tx, current.Id, updated, FormatTime(DateTimeOffset.UtcNow));
            tx.Commit();
            return updated;
        });
    }

    public DeviceFingerprintProfile RegenerateDeviceFingerprint(ProfileDefinition expected, bool enabled = true)
    {
        ArgumentNullException.ThrowIfNull(expected);
        return WithStore(db =>
        {
            var current = ReadBySlug(db, expected.Slug);
            if (current is null || !MatchesSnapshot(current, expected))
                throw new IOException("Profile metadata changed; reload it before regenerating the device profile.");
            using var tx = db.BeginTransaction();
            var previous = ReadDeviceFingerprintCore(db, tx, current.Id);
            var targetMode = !enabled
                ? FingerprintIsolationMode.Off
                : (previous is { Mode: FingerprintIsolationMode.CdpOnlyClean }
                    ? FingerprintIsolationMode.CdpOnlyClean
                    : FingerprintIsolationMode.FullDeterministic);
            var siblings = ReadAllDeviceFingerprints(db, tx, excludeProfileId: current.Id);
            var regenerated = DeviceFingerprintGenerator.CreateUnique(
                siblings,
                enabled: enabled,
                avoidPrevious: previous,
                mode: targetMode);
            UpsertDeviceFingerprintCore(db, tx, current.Id, regenerated, FormatTime(DateTimeOffset.UtcNow));
            tx.Commit();
            return regenerated;
        });
    }

    private T WithStore<T>(Func<SqliteConnection, T> action)
    {
        if (Exists(root)) CheckNotLink(root);
        Directory.CreateDirectory(root);
        CheckNotLink(root);
        var lockPath = Path.Combine(root, ".profile-metadata.lock");
        CheckNotLink(lockPath);
        using var metadataLock = AcquireLock(lockPath);
        try
        {
            CheckDatabasePaths();
            if (!Exists(DatabasePath)) InitializeDatabase();
            using var db = Open(DatabasePath, SqliteOpenMode.ReadWrite);
            ValidateDatabase(db);
            // Enable WAL only after checking the version, so a newer database is never changed.
            Execute(db, null, "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;");
            MigrateSchemaIfNeeded(db);
            return action(db);
        }
        catch (SqliteException ex)
        {
            throw new IOException("Profile metadata could not be read or saved. Existing files were preserved. " +
                "Close Aegis Browser and follow the profile metadata recovery instructions before retrying.", ex);
        }
    }

    private void InitializeDatabase()
    {
        var temporary = Path.Combine(root, ".profile-metadata-" + Guid.NewGuid().ToString("N") + ".tmp");
        var ownsTemporary = false;
        try
        {
            using (new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { ownsTemporary = true; }
            using (var db = Open(temporary, SqliteOpenMode.ReadWrite))
            {
                using var tx = db.BeginTransaction();
                Execute(db, tx, """
                    CREATE TABLE profiles (
                        id TEXT PRIMARY KEY NOT NULL, slug TEXT NOT NULL COLLATE NOCASE UNIQUE,
                        display_name TEXT NOT NULL, notes TEXT NOT NULL,
                        metadata_version INTEGER NOT NULL, revision INTEGER NOT NULL,
                        created_utc TEXT NOT NULL, updated_utc TEXT NOT NULL
                    );
                    CREATE TABLE tags (id TEXT PRIMARY KEY NOT NULL, name TEXT NOT NULL COLLATE NOCASE UNIQUE);
                    CREATE TABLE folders (id TEXT PRIMARY KEY NOT NULL, name TEXT NOT NULL COLLATE NOCASE UNIQUE);
                    CREATE TABLE profile_tags (profile_id TEXT NOT NULL REFERENCES profiles(id), tag_id TEXT NOT NULL REFERENCES tags(id), PRIMARY KEY(profile_id, tag_id));
                    CREATE TABLE profile_folders (profile_id TEXT NOT NULL REFERENCES profiles(id), folder_id TEXT NOT NULL REFERENCES folders(id), PRIMARY KEY(profile_id, folder_id));
                    CREATE TABLE profile_device_fingerprints (
                        profile_id TEXT PRIMARY KEY NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
                        enabled INTEGER NOT NULL,
                        isolation_mode INTEGER NOT NULL DEFAULT 0,
                        profile_seed TEXT NOT NULL,
                        payload_json TEXT NOT NULL,
                        updated_utc TEXT NOT NULL
                    );
                    PRAGMA user_version=3;
                    """);
                tx.Commit();
                ValidateDatabase(db);
            }
            File.Move(temporary, DatabasePath); // Never overwrite an existing database.
        }
        finally { if (ownsTemporary && File.Exists(temporary)) File.Delete(temporary); }
    }

    private void MigrateSchemaIfNeeded(SqliteConnection db)
    {
        var version = Convert.ToInt64(Scalar(db, "PRAGMA user_version"), CultureInfo.InvariantCulture);
        if (version >= CurrentSchemaVersion) return;
        if (version == 1)
        {
            BackupBeforeMigration(db);
            using var tx = db.BeginTransaction();
            Execute(db, tx, """
                CREATE TABLE IF NOT EXISTS profile_device_fingerprints (
                    profile_id TEXT PRIMARY KEY NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
                    enabled INTEGER NOT NULL,
                    isolation_mode INTEGER NOT NULL DEFAULT 0,
                    profile_seed TEXT NOT NULL,
                    payload_json TEXT NOT NULL,
                    updated_utc TEXT NOT NULL
                );
                """);
            var existingIds = new List<Guid>();
            using (var listCmd = Command(db, tx, "SELECT id FROM profiles ORDER BY created_utc, slug COLLATE NOCASE"))
            using (var reader = listCmd.ExecuteReader())
            {
                while (reader.Read())
                    existingIds.Add(Guid.Parse(reader.GetString(0)));
            }
            var assigned = new List<DeviceFingerprintProfile>(existingIds.Count);
            var now = FormatTime(DateTimeOffset.UtcNow);
            foreach (var id in existingIds)
            {
                var fp = DeviceFingerprintGenerator.CreateUnique(assigned, enabled: false, mode: FingerprintIsolationMode.Off);
                assigned.Add(fp);
                UpsertDeviceFingerprintCore(db, tx, id, fp, now);
            }
            Execute(db, tx, "PRAGMA user_version=3;");
            tx.Commit();
            ValidateDatabase(db);
            return;
        }
        if (version == 2)
        {
            BackupBeforeMigration(db);
            using var tx = db.BeginTransaction();
            Execute(db, tx, """
                ALTER TABLE profile_device_fingerprints ADD COLUMN isolation_mode INTEGER NOT NULL DEFAULT 0;
                UPDATE profile_device_fingerprints
                SET isolation_mode = CASE WHEN enabled != 0 THEN 2 ELSE 0 END;
                PRAGMA user_version=3;
                """);
            tx.Commit();
            ValidateDatabase(db);
        }
    }

    private void BackupBeforeMigration(SqliteConnection db)
    {
        var directory = Path.Combine(root, BackupDirectoryName);
        CheckNotLink(directory);
        Directory.CreateDirectory(directory);
        CheckNotLink(directory);
        var name = "metadata-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfffffff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N");
        var temporary = Path.Combine(directory, "." + name + ".tmp");
        var destination = Path.Combine(directory, name + ".sqlite3");
        var ownsTemporary = false;
        try
        {
            using (new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { ownsTemporary = true; }
            using (var backup = Open(temporary, SqliteOpenMode.ReadWrite))
            {
                db.BackupDatabase(backup);
                ValidateDatabase(backup);
                if (Convert.ToInt64(Scalar(db, "SELECT COUNT(*) FROM profiles"), CultureInfo.InvariantCulture) !=
                    Convert.ToInt64(Scalar(backup, "SELECT COUNT(*) FROM profiles"), CultureInfo.InvariantCulture))
                    throw new IOException("The profile metadata backup did not match the source.");
            }
            File.Move(temporary, destination);
        }
        finally { if (ownsTemporary && File.Exists(temporary)) File.Delete(temporary); }
    }

    private static void ValidateDatabase(SqliteConnection db)
    {
        var version = Convert.ToInt64(Scalar(db, "PRAGMA user_version"), CultureInfo.InvariantCulture);
        if (version is < 1 or > CurrentSchemaVersion)
            throw new IOException($"Unsupported profile metadata version {version}; the database was not modified. Restore a compatible version or update Aegis Browser.");
        if (!string.Equals(Convert.ToString(Scalar(db, "PRAGMA quick_check"), CultureInfo.InvariantCulture), "ok", StringComparison.Ordinal))
            throw new IOException("Profile metadata failed its integrity check; the database was not modified.");
        if (Scalar(db, "PRAGMA foreign_key_check") is not null)
            throw new IOException("Profile metadata failed its relationship check; the database was not modified.");
        // A version number alone is not enough to identify an intact schema.
        _ = Scalar(db, "SELECT COUNT(*) FROM profiles");
        _ = Scalar(db, "SELECT COUNT(*) FROM tags");
        _ = Scalar(db, "SELECT COUNT(*) FROM folders");
        _ = Scalar(db, "SELECT COUNT(*) FROM profile_tags");
        _ = Scalar(db, "SELECT COUNT(*) FROM profile_folders");
        if (version >= 2)
            _ = Scalar(db, "SELECT COUNT(*) FROM profile_device_fingerprints");
        if (version >= 3)
        {
            var invalidModes = Convert.ToInt64(
                Scalar(db, "SELECT COUNT(*) FROM profile_device_fingerprints WHERE isolation_mode NOT IN (0, 1, 2)"),
                CultureInfo.InvariantCulture);
            if (invalidModes != 0)
                throw new IOException("Profile device fingerprint metadata contains an unsupported isolation mode.");
        }
    }

    private static DeviceFingerprintProfile? ReadDeviceFingerprintCore(SqliteConnection db, SqliteTransaction? tx, Guid profileId)
    {
        using var cmd = Command(db, tx, "SELECT enabled, isolation_mode, profile_seed, payload_json FROM profile_device_fingerprints WHERE profile_id=$id");
        cmd.Parameters.AddWithValue("$id", profileId.ToString("D"));
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        try
        {
            var enabled = reader.GetInt64(0) != 0;
            var rawMode = reader.GetInt64(1);
            if (rawMode is < 0 or > 2)
                throw new InvalidDataException("Unsupported fingerprint isolation mode.");
            var mode = (FingerprintIsolationMode)rawMode;
            if (!enabled)
                mode = FingerprintIsolationMode.Off;
            else if (mode == FingerprintIsolationMode.Off)
                mode = FingerprintIsolationMode.FullDeterministic;

            var seed = reader.GetString(2);
            var json = reader.GetString(3);
            var parsed = DeviceFingerprintGenerator.Deserialize(json);
            if (!string.Equals(parsed.ProfileSeed, seed, StringComparison.Ordinal))
                throw new InvalidDataException("Device fingerprint seed mismatch.");
            return parsed with { Mode = mode };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or System.Text.Json.JsonException or FormatException or InvalidCastException)
        {
            throw new IOException("Device fingerprint metadata is malformed; the database was preserved.", ex);
        }
    }

    private static IReadOnlyList<DeviceFingerprintProfile> ReadAllDeviceFingerprints(
        SqliteConnection db,
        SqliteTransaction? tx,
        Guid? excludeProfileId = null)
    {
        using var cmd = Command(db, tx, "SELECT profile_id, enabled, isolation_mode, profile_seed, payload_json FROM profile_device_fingerprints");
        using var reader = cmd.ExecuteReader();
        var list = new List<DeviceFingerprintProfile>();
        while (reader.Read())
        {
            var id = Guid.Parse(reader.GetString(0));
            if (excludeProfileId == id) continue;
            var enabled = reader.GetInt64(1) != 0;
            var rawMode = reader.GetInt64(2);
            var mode = rawMode is >= 0 and <= 2 ? (FingerprintIsolationMode)rawMode : FingerprintIsolationMode.Off;
            if (!enabled)
                mode = FingerprintIsolationMode.Off;
            else if (mode == FingerprintIsolationMode.Off)
                mode = FingerprintIsolationMode.FullDeterministic;
            var json = reader.GetString(4);
            var parsed = DeviceFingerprintGenerator.Deserialize(json) with { Mode = mode };
            list.Add(parsed);
        }
        return list;
    }

    private static void UpsertDeviceFingerprintCore(
        SqliteConnection db,
        SqliteTransaction tx,
        Guid profileId,
        DeviceFingerprintProfile fingerprint,
        string updatedUtc)
    {
        var json = DeviceFingerprintGenerator.Serialize(fingerprint);
        using var cmd = Command(db, tx, """
            INSERT INTO profile_device_fingerprints (profile_id, enabled, isolation_mode, profile_seed, payload_json, updated_utc)
            VALUES ($id, $enabled, $mode, $seed, $json, $updated)
            ON CONFLICT(profile_id) DO UPDATE SET
                enabled=$enabled,
                isolation_mode=$mode,
                profile_seed=$seed,
                payload_json=$json,
                updated_utc=$updated;
            """);
        cmd.Parameters.AddWithValue("$id", profileId.ToString("D"));
        cmd.Parameters.AddWithValue("$enabled", fingerprint.Enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$mode", (int)fingerprint.Mode);
        cmd.Parameters.AddWithValue("$seed", fingerprint.ProfileSeed);
        cmd.Parameters.AddWithValue("$json", json);
        cmd.Parameters.AddWithValue("$updated", updatedUtc);
        cmd.ExecuteNonQuery();
    }

    private static ProfileDefinition? ReadBySlug(SqliteConnection db, string slug)
    {
        using var command = Command(db, null, "SELECT id, slug, display_name, notes, metadata_version, revision, created_utc, updated_utc FROM profiles WHERE slug=$slug COLLATE NOCASE");
        command.Parameters.AddWithValue("$slug", slug);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        ProfileDefinition profile;
        try
        {
            profile = new ProfileDefinition(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                Array.Empty<string>(), Array.Empty<string>(), reader.GetInt32(4), reader.GetInt64(5),
                DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture), DateTimeOffset.Parse(reader.GetString(7), CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        { throw new IOException("Profile metadata is malformed; the database was preserved.", ex); }
        reader.Close();
        profile = profile with { Tags = ReadLabels(db, "tags", "profile_tags", "tag_id", profile.Id), Folders = ReadLabels(db, "folders", "profile_folders", "folder_id", profile.Id) };
        try { Validate(profile); }
        catch (ArgumentException ex) { throw new IOException("Profile metadata is invalid or unsupported; the database was preserved.", ex); }
        return profile;
    }

    private static IReadOnlyList<string> ReadLabels(SqliteConnection db, string table, string joinTable, string column, Guid id)
    {
        using var command = Command(db, null, $"SELECT item.name FROM {table} item JOIN {joinTable} link ON item.id=link.{column} WHERE link.profile_id=$id ORDER BY item.name COLLATE NOCASE, item.name");
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        using var reader = command.ExecuteReader();
        var labels = new List<string>();
        while (reader.Read()) labels.Add(reader.GetString(0));
        return labels;
    }

    private static void Insert(SqliteConnection db, SqliteTransaction tx, ProfileDefinition p)
    {
        Validate(p);
        using var command = Command(db, tx, "INSERT INTO profiles (id, slug, display_name, notes, metadata_version, revision, created_utc, updated_utc) VALUES ($id, $slug, $display, $notes, $version, $revision, $created, $updated)");
        command.Parameters.AddWithValue("$id", p.Id.ToString("D"));
        command.Parameters.AddWithValue("$slug", p.Slug);
        command.Parameters.AddWithValue("$display", p.DisplayName);
        command.Parameters.AddWithValue("$notes", p.Notes);
        command.Parameters.AddWithValue("$version", p.MetadataVersion);
        command.Parameters.AddWithValue("$revision", p.Revision);
        command.Parameters.AddWithValue("$created", FormatTime(p.MetadataCreatedUtc));
        command.Parameters.AddWithValue("$updated", FormatTime(p.UpdatedUtc));
        command.ExecuteNonQuery();
        ReplaceLabels(db, tx, p);
    }

    private static void ReplaceLabels(SqliteConnection db, SqliteTransaction tx, ProfileDefinition p)
    {
        Replace(db, tx, p.Id, p.Tags, "tags", "profile_tags", "tag_id");
        Replace(db, tx, p.Id, p.Folders, "folders", "profile_folders", "folder_id");
    }

    private static void Replace(SqliteConnection db, SqliteTransaction tx, Guid id, IReadOnlyList<string> labels, string table, string joinTable, string column)
    {
        using (var clear = Command(db, tx, $"DELETE FROM {joinTable} WHERE profile_id=$id"))
        { clear.Parameters.AddWithValue("$id", id.ToString("D")); clear.ExecuteNonQuery(); }
        foreach (var label in labels)
        {
            using (var add = Command(db, tx, $"INSERT INTO {table} (id, name) VALUES ($id, $name) ON CONFLICT(name) DO NOTHING"))
            { add.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D")); add.Parameters.AddWithValue("$name", label); add.ExecuteNonQuery(); }
            using var link = Command(db, tx, $"INSERT INTO {joinTable} (profile_id, {column}) SELECT $profile, id FROM {table} WHERE name=$name COLLATE NOCASE");
            link.Parameters.AddWithValue("$profile", id.ToString("D"));
            link.Parameters.AddWithValue("$name", label);
            if (link.ExecuteNonQuery() != 1) throw new IOException("Could not save profile labels.");
        }
    }

    private static ProfileDefinition NewDefinition(string slug)
    {
        var now = DateTimeOffset.UtcNow;
        return new(Guid.NewGuid(), slug, slug, "", Array.Empty<string>(), Array.Empty<string>(), CurrentVersion, 1, now, now);
    }

    internal static void ValidateDraft(ProfileDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var normalized = NormalizeSlug(draft.Slug);
        if (!string.Equals(normalized, draft.Slug, StringComparison.Ordinal)) throw new ArgumentException("Profile slug must be canonical.");
        Validate(NewDefinition(normalized) with { DisplayName = draft.DisplayName, Notes = draft.Notes, Tags = draft.Tags, Folders = draft.Folders });
    }

    private static void Validate(ProfileDefinition p)
    {
        if (p.Id == Guid.Empty || p.Slug != NormalizeSlug(p.Slug) || p.MetadataVersion != CurrentVersion || p.Revision is < 1 or long.MaxValue ||
            p.MetadataCreatedUtc == default || p.MetadataCreatedUtc.Offset != TimeSpan.Zero || p.UpdatedUtc.Offset != TimeSpan.Zero || p.UpdatedUtc < p.MetadataCreatedUtc)
            throw new ArgumentException("Invalid profile identity, version or timestamps.");
        if (string.IsNullOrWhiteSpace(p.DisplayName) || p.DisplayName.Length > 120 || p.DisplayName != p.DisplayName.Trim() || p.DisplayName.Any(char.IsControl))
            throw new ArgumentException("Display names require 1–120 non-control characters without surrounding whitespace.");
        if (p.Notes is null || p.Notes.Length > 16_000 || p.Notes.Contains('\0')) throw new ArgumentException("Invalid profile notes.");
        ValidateLabels(p.Tags); ValidateLabels(p.Folders);
    }

    private static void ValidateLabels(IReadOnlyList<string> labels)
    {
        if (labels is null || labels.Count > 100 || labels.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 80 || s != s.Trim() || s.Any(char.IsControl)) ||
            labels.Distinct(StringComparer.OrdinalIgnoreCase).Count() != labels.Count)
            throw new ArgumentException("Tags and folders must be unique, nonempty names of at most 80 characters (100 maximum).");
    }

    private static string NormalizeSlug(string slug) => BrowserPolicy.ReadProfile(["--profile=" + slug]);
    private static string FormatTime(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);

    private void CheckProfilePath(string slug, bool mustExist)
    {
        var path = BrowserPolicy.ProfilePath(root, slug);
        if (Exists(path))
        {
            CheckNotLink(path);
            if (!Directory.Exists(path)) throw new IOException("The profile path is not a directory.");
        }
        else if (mustExist) throw new IOException("The profile directory does not exist.");
    }

    private void CheckDatabasePaths()
    {
        foreach (var path in new[] { DatabasePath, DatabasePath + "-wal", DatabasePath + "-shm", DatabasePath + "-journal" })
            CheckNotLink(path);
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static void CheckNotLink(string path)
    {
        if (Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Linked profile and metadata paths are not supported: " + path);
    }

    public static void CheckSafeProfilePath(string root, string slug)
    {
        var repository = new ProfileRepository(root);
        if (Exists(repository.root)) CheckNotLink(repository.root);
        repository.CheckProfilePath(NormalizeSlug(slug), mustExist: false);
    }

    private static FileStream AcquireLock(string path)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (DateTime.UtcNow < deadline) { Thread.Sleep(50); }
        }
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var builder = new SqliteConnectionStringBuilder { DataSource = path, Mode = mode, Pooling = false, ForeignKeys = true, DefaultTimeout = 10 };
        var connection = new SqliteConnection(builder.ToString());
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql)
    {
        var command = db.CreateCommand(); command.Transaction = tx; command.CommandText = sql; return command;
    }
    private static void Execute(SqliteConnection db, SqliteTransaction? tx, string sql)
    { using var command = Command(db, tx, sql); command.ExecuteNonQuery(); }
    private static object? Scalar(SqliteConnection db, string sql)
    { using var command = Command(db, null, sql); return command.ExecuteScalar(); }
}
