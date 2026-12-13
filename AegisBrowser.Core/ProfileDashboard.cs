namespace AegisBrowser.Core;

public sealed record DashboardProfile(string Slug, ProfileDefinition? Metadata, ProfileStatus Status, SavedProxyState ProxyState = SavedProxyState.NotInspected)
{
    public string DisplayName => Metadata?.DisplayName ?? Slug;
    public bool CanLaunch => ProxyState is not (SavedProxyState.RequiredDraft or SavedProxyState.NeedsRepair) &&
        !Status.IsActive && Status.Activity != ProfileActivity.Unknown &&
        (Status.Activity != ProfileActivity.Missing || (Metadata is null && Slug == "default"));
}

public enum DashboardStatusFilter { All, Running, Stopped }
public enum DashboardSort { Name, Updated }

/// <summary>Combines directory discovery and metadata without modifying either during listing.</summary>
public sealed class ProfileDashboard(string root, IProfileRepository repository, ProfileProcessSupervisor processes, IProxyStatusProvider? proxyStatus = null)
{
    private readonly ProfileCatalog catalog = new(root);

    public IReadOnlyList<DashboardProfile> Load()
    {
        var metadata = repository.List().ToDictionary(p => p.Slug, StringComparer.OrdinalIgnoreCase);
        var proxyStates = proxyStatus?.Inspect(metadata.Values.ToArray());
        var slugs = catalog.List().Concat(metadata.Keys).Append("default").Distinct(StringComparer.OrdinalIgnoreCase);
        return slugs.Select(slug =>
        {
            var profile = metadata.GetValueOrDefault(slug);
            var state = profile is not null && proxyStates is not null ? proxyStates.GetValueOrDefault(profile.Id, SavedProxyState.NeedsRepair) : SavedProxyState.NotInspected;
            return new DashboardProfile(slug, profile, processes.GetStatus(slug), state);
        }).ToArray();
    }

    public ProfileDefinition Create(ProfileDraft draft) => repository.Create(draft);
    public ProfileDefinition CreateWebCompatibility(ProfileDraft draft) => repository is ProfileRepository profiles
        ? profiles.CreateConfigured(draft, new ProfileSettingsSnapshot(new PrivacyConfiguration { Mode = PrivacyMode.WebCompatibility }.Effective(), null), null)
        : throw new InvalidOperationException("This profile repository cannot create profiles with initial privacy settings.");
    public ProfileDefinition Save(ProfileDefinition profile) => repository.Update(profile, profile.Revision);

    public QaRegionalSettings ReadRegionalSettings(string slug)
    {
        slug = BrowserPolicy.ReadProfile(["--profile=" + slug]);
        ProfileRepository.CheckSafeProfilePath(root, slug);
        return new QaRegionalSettingsStore(BrowserPolicy.ProfilePath(root, slug)).Load();
    }

    public DeviceFingerprintProfile? ReadDeviceFingerprint(string slug)
    {
        slug = BrowserPolicy.ReadProfile(["--profile=" + slug]);
        return repository is ProfileRepository profiles ? profiles.GetDeviceFingerprintBySlug(slug) : null;
    }

    public DeviceFingerprintProfile PreviewNewDeviceFingerprint(bool enabled = true, FingerprintIsolationMode? mode = null)
    {
        var effectiveMode = mode ?? (enabled ? FingerprintIsolationMode.FullDeterministic : FingerprintIsolationMode.Off);
        if (repository is ProfileRepository profiles)
        {
            var existing = profiles.List()
                .Select(p => profiles.GetDeviceFingerprint(p.Id))
                .Where(fp => fp is not null)
                .Select(fp => fp!)
                .ToArray();
            return DeviceFingerprintGenerator.CreateUnique(existing, enabled: effectiveMode != FingerprintIsolationMode.Off, mode: effectiveMode);
        }
        return DeviceFingerprintGenerator.CreateUnique([], enabled: effectiveMode != FingerprintIsolationMode.Off, mode: effectiveMode);
    }

    public ProfileDefinition CreateWithRegionalSettings(
        ProfileDraft draft,
        QaRegionalSettings settings,
        bool compatibility,
        bool enableDeviceFingerprint = true,
        DeviceFingerprintProfile? explicitDeviceFingerprint = null)
    {
        settings.Validate();
        explicitDeviceFingerprint?.Validate();
        if (repository is not ProfileRepository profiles)
            throw new InvalidOperationException("This profile repository cannot create profiles with regional settings.");
        var privacy = compatibility ? new PrivacyConfiguration { Mode = PrivacyMode.WebCompatibility }.Effective() : null;
        var targetMode = explicitDeviceFingerprint?.Mode
            ?? (enableDeviceFingerprint ? FingerprintIsolationMode.FullDeterministic : FingerprintIsolationMode.Off);
        if (!enableDeviceFingerprint && explicitDeviceFingerprint is null)
            targetMode = FingerprintIsolationMode.Off;
        var created = profiles.CreateConfigured(
            draft,
            new ProfileSettingsSnapshot(privacy, null, settings),
            null,
            enableDeviceFingerprint: targetMode != FingerprintIsolationMode.Off,
            fingerprintMode: targetMode);
        if (explicitDeviceFingerprint is not null)
            _ = profiles.SaveDeviceFingerprint(created, explicitDeviceFingerprint with { Mode = targetMode });
        return created;
    }

    public ProfileDefinition SaveWithRegionalSettings(
        ProfileDefinition profile,
        QaRegionalSettings previous,
        QaRegionalSettings settings,
        DeviceFingerprintProfile? updatedDeviceFingerprint = null)
    {
        settings.Validate();
        updatedDeviceFingerprint?.Validate();
        if (previous == settings && updatedDeviceFingerprint is null)
            return Save(profile);

        if (previous == settings && updatedDeviceFingerprint is not null)
        {
            var savedMetaOnly = Save(profile);
            if (repository is ProfileRepository repoMeta)
                _ = repoMeta.SaveDeviceFingerprint(savedMetaOnly, updatedDeviceFingerprint);
            return savedMetaOnly;
        }

        ProfileRepository.CheckSafeProfilePath(root, profile.Slug);
        var path = BrowserPolicy.ProfilePath(root, profile.Slug);
        using var lease = new ProfileLease(path);
        var store = new QaRegionalSettingsStore(path);
        if (store.Load() != previous) throw new IOException("Regional settings changed; reload the profile before saving.");
        store.Save(settings);
        try
        {
            var saved = Save(profile);
            if (updatedDeviceFingerprint is not null && repository is ProfileRepository repoWithQa)
                _ = repoWithQa.SaveDeviceFingerprint(saved, updatedDeviceFingerprint);
            return saved;
        }
        catch
        {
            store.Save(previous);
            throw;
        }
    }

    public ProfileDefinition PrepareEdit(string slug)
    {
        slug = BrowserPolicy.ReadProfile(["--profile=" + slug]);
        var existing = repository.GetBySlug(slug);
        if (existing is not null) return existing;
        ProfileRepository.CheckSafeProfilePath(root, slug);
        var path = BrowserPolicy.ProfilePath(root, slug);
        if (!Directory.Exists(path)) throw new IOException("Open this profile first to create its directory, then edit its metadata.");
        using var lease = new ProfileLease(path);
        return repository.GetOrMigrate(slug, lease);
    }

    public void Launch(DashboardProfile profile)
    {
        ProfileSettingsTransactions.EnsureNoPending(root, profile.Slug);
        // Recheck the actual filesystem and lease; the displayed row may be stale.
        var state = profile.Metadata is not null && proxyStatus is not null
            ? proxyStatus.Inspect([profile.Metadata]).GetValueOrDefault(profile.Metadata.Id, SavedProxyState.NeedsRepair)
            : SavedProxyState.NotInspected;
        if (state is SavedProxyState.RequiredDraft or SavedProxyState.NeedsRepair)
            throw new IOException("This profile has a damaged or unsupported proxy configuration. Repair the proxy settings before launching.");
        var current = new DashboardProfile(profile.Slug, profile.Metadata, processes.GetStatus(profile.Slug), state);
        if (current.Status.Activity == ProfileActivity.Missing && repository.GetBySlug(profile.Slug) is not null)
            throw new IOException("The registered profile directory is missing. Restore it before launching.");
        if (!current.CanLaunch) throw new IOException(current.Status.Detail.Length > 0 ? current.Status.Detail : "This profile cannot be launched.");
        processes.Launch(profile.Slug);
    }

    public static IReadOnlyList<DashboardProfile> Filter(IEnumerable<DashboardProfile> profiles, string search,
        DashboardStatusFilter status, string? folder, DashboardSort sort)
    {
        search = search.Trim();
        var query = profiles.Where(p =>
            (search.Length == 0 || p.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
             p.Slug.Contains(search, StringComparison.OrdinalIgnoreCase) ||
             (p.Metadata?.Tags.Any(t => t.Contains(search, StringComparison.OrdinalIgnoreCase)) ?? false) ||
             (p.Metadata?.Folders.Any(f => f.Contains(search, StringComparison.OrdinalIgnoreCase)) ?? false)) &&
            (status == DashboardStatusFilter.All || (status == DashboardStatusFilter.Running && p.Status.IsActive) ||
             (status == DashboardStatusFilter.Stopped && p.Status.Activity is ProfileActivity.Stopped or ProfileActivity.Failed)) &&
            (string.IsNullOrEmpty(folder) || (p.Metadata?.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase) ?? false)));
        return (sort == DashboardSort.Updated
            ? query.OrderByDescending(p => p.Metadata?.UpdatedUtc).ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
            : query.OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase))
            .ThenBy(p => p.Slug, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
