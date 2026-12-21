namespace AegisBrowser.Core;

public interface IProfileDuplicationService
{
    ProfileDefinition DuplicateClean(ProfileDefinition source, string destinationSlug, string displayName,
        bool copyNotes, bool copyPrivacy, bool copySearch);
}

/// <summary>Creates a fresh browser profile from metadata and explicitly selected app settings.</summary>
public sealed class ProfileDuplicationService(string root, ProfileRepository repository) : IProfileDuplicationService
{
    public ProfileDefinition DuplicateClean(ProfileDefinition source, string destinationSlug, string displayName,
        bool copyNotes, bool copyPrivacy, bool copySearch)
    {
        ArgumentNullException.ThrowIfNull(source);
        var settings = ProfileSettings.ReadClosed(root, source.Slug, copyPrivacy, copySearch);
        var draft = new ProfileDraft(destinationSlug, displayName, copyNotes ? source.Notes : "",
            source.Tags.ToArray(), source.Folders.ToArray());
        return repository.CreateConfigured(draft, settings, source);
    }
}

/// <summary>
/// Clones a profile's proxy configuration (+ re-encrypted DPAPI credentials), Regional QA,
/// Privacy, Search, and Device Fingerprint settings into a brand-new profile with a clean
/// user-data directory (zero old cookies, DOM storage, cache, or browsing history).
/// </summary>
public sealed class ProfileFreshCloner
{
    private readonly string root;
    private readonly ProfileRepository repository;
    private readonly IProxyRepository proxyRepository;
    private readonly IProxyCredentialVault proxyVault;
    private readonly string? activeProfileSlug;
    private readonly IProxyConfigurationEditor? activeProfileProxyEditor;

    public ProfileFreshCloner(
        string root,
        ProfileRepository repository,
        IProxyRepository proxyRepository,
        IProxyCredentialVault proxyVault,
        string? activeProfileSlug = null,
        IProxyConfigurationEditor? activeProfileProxyEditor = null)
    {
        if (string.IsNullOrWhiteSpace(root))
            throw new ArgumentException("A profiles root directory is required.", nameof(root));
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(proxyRepository);
        ArgumentNullException.ThrowIfNull(proxyVault);

        this.root = Path.GetFullPath(root);
        this.repository = repository;
        this.proxyRepository = proxyRepository;
        this.proxyVault = proxyVault;
        this.activeProfileSlug = activeProfileSlug;
        this.activeProfileProxyEditor = activeProfileProxyEditor;
    }

    public string SuggestFreshSlug(string sourceSlug)
    {
        var cleanBase = BrowserPolicy.ReadProfile(["--profile=" + sourceSlug]);
        const string suffix = "-fresh";
        var trimmedBase = cleanBase.Length + suffix.Length <= 40
            ? cleanBase
            : cleanBase[..(40 - suffix.Length)].TrimEnd('-', '_');
        if (trimmedBase.Length == 0)
            trimmedBase = "profile";

        var firstCandidate = trimmedBase + suffix;
        if (IsSlugAvailable(firstCandidate))
            return firstCandidate;

        for (var n = 2; n <= 999; n++)
        {
            var numSuffix = $"-fresh-{n}";
            var maxBaseLen = 40 - numSuffix.Length;
            var basePart = cleanBase.Length <= maxBaseLen
                ? cleanBase
                : cleanBase[..maxBaseLen].TrimEnd('-', '_');
            if (basePart.Length == 0)
                basePart = "profile";
            var candidate = basePart + numSuffix;
            if (IsSlugAvailable(candidate))
                return candidate;
        }

        return "fresh-" + Guid.NewGuid().ToString("N")[..12];
    }

    public ProfileDefinition CloneAsFreshProfile(
        ProfileDefinition source,
        string destinationSlug,
        string displayName)
    {
        ArgumentNullException.ThrowIfNull(source);
        var normalizedDestSlug = BrowserPolicy.ReadProfile(["--profile=" + destinationSlug]);
        if (string.Equals(source.Slug, normalizedDestSlug, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a new storage slug different from the source profile.", nameof(destinationSlug));
        if (string.IsNullOrWhiteSpace(displayName))
            throw new ArgumentException("Enter a display name for the cloned profile.", nameof(displayName));

        ProfileRepository.CheckSafeProfilePath(root, source.Slug);
        var sourcePath = BrowserPolicy.ProfilePath(root, source.Slug);
        if (!Directory.Exists(sourcePath))
            throw new IOException("The source profile directory does not exist.");

        var isActiveInThisWindow = activeProfileSlug is not null &&
            activeProfileProxyEditor is not null &&
            string.Equals(source.Slug, activeProfileSlug, StringComparison.OrdinalIgnoreCase);

        PrivacyConfiguration? sourcePrivacy;
        SearchSettings? sourceSearch;
        QaRegionalSettings sourceQa;
        ProxyConfiguration? sourceProxy;

        if (isActiveInThisWindow)
        {
            sourcePrivacy = ReadPrivacyIfPresent(sourcePath);
            sourceSearch = ReadSearchIfPresent(sourcePath);
            sourceQa = new QaRegionalSettingsStore(sourcePath).Load();
            sourceProxy = activeProfileProxyEditor!.Load(source);
        }
        else
        {
            ProfileLease sourceLease;
            try
            {
                sourceLease = new ProfileLease(sourcePath);
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
            {
                throw new IOException("Close the other browser window using this profile (or open Profiles from within that window) before cloning it.", ex);
            }
            using (sourceLease)
            {
                sourcePrivacy = ReadPrivacyIfPresent(sourcePath);
                sourceSearch = ReadSearchIfPresent(sourcePath);
                sourceQa = new QaRegionalSettingsStore(sourcePath).Load();
                sourceProxy = proxyRepository.Get(source, sourceLease);
            }
        }

        sourceQa.Validate();
        var sourceFingerprint = repository.GetDeviceFingerprint(source.Id);
        sourceFingerprint?.Validate();

        ProxyCredentials? sourceCredentials = null;
        if (sourceProxy is not null &&
            sourceProxy.Settings.Protocol != ProxyProtocol.Direct &&
            sourceProxy.Settings.AuthenticationRequired)
        {
            if (sourceProxy.Settings.CredentialId is not Guid credId || credId == Guid.Empty)
                throw new IOException("The source profile proxy requires credentials that are missing.");
            sourceCredentials = proxyVault.Read(source.Id, credId);
            ProxyValidation.ValidateCredentialsForProtocol(sourceProxy.Settings.Protocol, sourceCredentials);
        }

        var targetFpMode = sourceFingerprint?.Mode ?? FingerprintIsolationMode.Off;
        var draft = new ProfileDraft(
            normalizedDestSlug,
            displayName.Trim(),
            source.Notes,
            source.Tags.ToArray(),
            source.Folders.ToArray());

        var created = repository.CreateConfigured(
            draft,
            new ProfileSettingsSnapshot(sourcePrivacy, sourceSearch, sourceQa),
            source: null,
            enableDeviceFingerprint: targetFpMode != FingerprintIsolationMode.Off,
            fingerprintMode: targetFpMode);

        if (sourceFingerprint is not null)
            _ = repository.SaveDeviceFingerprint(created, sourceFingerprint);

        if (sourceProxy is not null)
        {
            var destProxyEditor = new ProxyConfigurationEditor(root, proxyRepository, proxyVault);
            var s = sourceProxy.Settings;
            var destProxyDraft = s.Protocol == ProxyProtocol.Direct
                ? new ProxyDraft(ProxyProtocol.Direct, "", 0, false, null, "", false)
                : new ProxyDraft(s.Protocol, s.Host, s.Port, s.AuthenticationRequired, null, s.Label, true);
            _ = destProxyEditor.Save(created, destProxyDraft, expectedRevision: 0, replacement: sourceCredentials);
        }

        return created;
    }

    private bool IsSlugAvailable(string candidateSlug) =>
        repository.GetBySlug(candidateSlug) is null &&
        !Directory.Exists(BrowserPolicy.ProfilePath(root, candidateSlug)) &&
        !File.Exists(BrowserPolicy.ProfilePath(root, candidateSlug));

    private static PrivacyConfiguration? ReadPrivacyIfPresent(string profilePath)
    {
        var file = Path.Combine(profilePath, "privacy.json");
        if (!File.Exists(file)) return null;
        if ((File.GetAttributes(file) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("Linked or non-file settings paths are not supported.");
        return new PrivacySettingsStore(profilePath).Load();
    }

    private static SearchSettings? ReadSearchIfPresent(string profilePath)
    {
        var file = Path.Combine(profilePath, "search.json");
        if (!File.Exists(file)) return null;
        if ((File.GetAttributes(file) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("Linked or non-file settings paths are not supported.");
        return new SearchSettingsStore(profilePath).Load();
    }
}
