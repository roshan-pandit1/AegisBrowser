namespace AegisBrowser.Core;

public interface IProxyConfigurationEditor
{
    ProxyConfiguration? Load(ProfileDefinition profile);
    ProxySaveResult Save(ProfileDefinition profile, ProxyDraft draft, long expectedRevision, ProxyCredentials? replacement);
}

/// <summary>Acquires the existing profile lease for each configuration operation.</summary>
public sealed class ProxyConfigurationEditor : IProxyConfigurationEditor
{
    private readonly string root;
    private readonly IProxyRepository repository;
    private readonly ProxyConfigurationService service;

    public ProxyConfigurationEditor(string root, IProxyRepository repository, IProxyCredentialVault vault)
    {
        this.root = Path.GetFullPath(root);
        this.repository = repository;
        service = new ProxyConfigurationService(repository, vault);
    }

    public ProxyConfiguration? Load(ProfileDefinition profile) => WithLease(profile, lease => repository.Get(profile, lease));

    public ProxySaveResult Save(ProfileDefinition profile, ProxyDraft draft, long expectedRevision, ProxyCredentials? replacement) =>
        WithLease(profile, lease => service.Save(profile, lease, draft, expectedRevision, replacement));

    private T WithLease<T>(ProfileDefinition profile, Func<ProfileLease, T> action)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ProfileRepository.CheckSafeProfilePath(root, profile.Slug);
        var path = BrowserPolicy.ProfilePath(root, profile.Slug);
        if (!Directory.Exists(path)) throw new IOException("The profile directory is missing. Restore it before changing proxy settings.");
        ProfileLease lease;
        try { lease = new ProfileLease(path); }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
        { throw new IOException("This profile is open in another window. Use More \u25be \u2192 Proxy settings inside the running profile window to update its proxy in real time.", ex); }
        using (lease)
        return action(lease);
    }
}

/// <summary>Edits proxy configuration using the running profile's already-held exclusive lease.</summary>
public sealed class HeldLeaseProxyConfigurationEditor : IProxyConfigurationEditor
{
    private readonly IProxyRepository repository;
    private readonly ProxyConfigurationService service;
    private readonly ProfileLease lease;

    public HeldLeaseProxyConfigurationEditor(IProxyRepository repository, IProxyCredentialVault vault, ProfileLease lease)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(lease);
        this.repository = repository;
        this.lease = lease;
        service = new ProxyConfigurationService(repository, vault);
    }

    public ProxyConfiguration? Load(ProfileDefinition profile) => repository.Get(profile, lease);

    public ProxySaveResult Save(ProfileDefinition profile, ProxyDraft draft, long expectedRevision, ProxyCredentials? replacement) =>
        service.Save(profile, lease, draft, expectedRevision, replacement);
}
