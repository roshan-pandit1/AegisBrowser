namespace AegisBrowser.Core;

/// <summary>
/// Proxy draft storage for one already leased synthetic WebView2 profile.
/// It is intentionally separate from production profiles and does not authorize
/// networking. The existing proxy repository and Windows credential vault remain
/// responsible for persistence and user-scoped protection.
/// </summary>
public sealed class SyntheticProxySettings : IDisposable
{
    private const string SettingsFolder = "proxy-management";
    private const string SettingsSlug = "experimental";
    private readonly object gate = new();
    private readonly string browserFolder;
    private readonly ProfileLease browserLease;
    private readonly ProfileLease settingsLease;
    private readonly ProfileDefinition settingsProfile;
    private readonly ProxyRepository repository;
    private readonly ProxyCredentialVault vault;
    private readonly ProxyConfigurationService service;
    private bool disposed;

    private SyntheticProxySettings(string browserFolder, ProfileLease browserLease, ProfileLease settingsLease,
        ProfileDefinition settingsProfile, ProxyRepository repository, ProxyCredentialVault vault)
    {
        this.browserFolder = browserFolder;
        this.browserLease = browserLease;
        this.settingsLease = settingsLease;
        this.settingsProfile = settingsProfile;
        this.repository = repository;
        this.vault = vault;
        service = new ProxyConfigurationService(repository, vault);
    }

    public static SyntheticProxySettings Open(string browserFolder, ProfileLease browserLease)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(browserFolder);
        ArgumentNullException.ThrowIfNull(browserLease);
        var fullBrowserFolder = Path.GetFullPath(browserFolder);
        SyntheticProxySettings? result = null;
        if (!browserLease.TryInvokeWhileHeld(() =>
        {
            if (!browserLease.IsHeldFor(fullBrowserFolder)) throw new IOException("The synthetic browser profile lease is required.");
            var root = Path.Combine(fullBrowserFolder, SettingsFolder);
            // Reject a pre-existing link before creating a separate, test-profile catalog.
            ProxyRepository.RejectLink(root);
            Directory.CreateDirectory(root);
            ProxyRepository.RejectLink(root);
            var profiles = new ProfileRepository(root);
            var profile = profiles.GetBySlug(SettingsSlug) ?? profiles.Create(SettingsSlug);
            var path = BrowserPolicy.ProfilePath(root, profile.Slug);
            var lease = new ProfileLease(path);
            try { result = new(fullBrowserFolder, browserLease, lease, profile, new ProxyRepository(root), new ProxyCredentialVault(root)); }
            catch { lease.Dispose(); throw; }
        })) throw new IOException("The synthetic browser profile lease is required.");
        return result!;
    }

    public ProxyConfiguration? Load()
    {
        lock (gate) return WhileLeaseHeld(() => repository.Get(settingsProfile, settingsLease));
    }

    public ProxySaveResult Save(ProxyDraft draft, long expectedRevision, ProxyCredentials? replacement = null)
    {
        lock (gate) return WhileLeaseHeld(() => service.Save(settingsProfile, settingsLease, draft, expectedRevision, replacement));
    }

    /// <summary>
    /// Read only credentials referenced by the exact current revision and proxy
    /// endpoint. Callers must not log the returned strings. This is not a defense
    /// against another process running as the same Windows user.
    /// </summary>
    public ProxyCredentials ReadCredentials(ProxyConfiguration expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        lock (gate)
        {
          return WhileLeaseHeld(() =>
          {
            var current = repository.Get(settingsProfile, settingsLease);
            if (current is null || current.Id != expected.Id || current.ProfileId != expected.ProfileId ||
                current.Revision != expected.Revision || current.Settings.Protocol != expected.Settings.Protocol ||
                current.Settings.Port != expected.Settings.Port ||
                !string.Equals(current.Settings.Host, expected.Settings.Host, StringComparison.OrdinalIgnoreCase) ||
                !current.Settings.AuthenticationRequired || current.Settings.CredentialId is not Guid credential ||
                credential != expected.Settings.CredentialId)
                throw new IOException("The saved proxy configuration changed or has no credentials.");
            var result = vault.Read(settingsProfile.Id, credential);
            return result;
          });
        }
    }

    private T WhileLeaseHeld<T>(Func<T> action)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        T result = default!;
        if (!browserLease.TryInvokeWhileHeld(() =>
        {
            if (!browserLease.IsHeldFor(browserFolder)) throw new IOException("The matching synthetic browser profile lease is required.");
            result = action();
        })) throw new IOException("The synthetic browser profile lease is no longer held.");
        return result;
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            settingsLease.Dispose();
        }
    }
}
