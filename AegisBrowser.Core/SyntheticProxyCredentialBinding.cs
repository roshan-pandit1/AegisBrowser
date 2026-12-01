using System.Security.Cryptography;
using System.Text;

namespace AegisBrowser.Core;

/// <summary>
/// Converts an exact, currently saved synthetic-profile proxy revision into
/// credential material bound to that revision and endpoint. This is not an
/// authorization to browse, nor a defense against same-user processes.
/// The browser/profile owner must independently manage gateway lifetime and
/// invalidate it when the profile lease or saved configuration changes.
/// </summary>
public static class SyntheticProxyCredentialBinding
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static ProxyBoundCredentials Create(SyntheticProxySettings settings, ProxyConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(configuration);

        // This checks the active browser and settings leases and rereads the
        // exact profile, proxy ID, revision, endpoint and credential reference.
        var credentials = settings.ReadCredentials(configuration);
        byte[]? username = null;
        byte[]? password = null;
        try
        {
            username = Utf8.GetBytes(credentials.Username);
            password = Utf8.GetBytes(credentials.Password);
            // ProxyBoundCredentials copies and owns its own disposable buffers.
            return new ProxyBoundCredentials(configuration, username, password);
        }
        catch (EncoderFallbackException)
        {
            throw new IOException("Proxy credentials cannot be encoded for the configured protocol.");
        }
        finally
        {
            if (username is not null) CryptographicOperations.ZeroMemory(username);
            if (password is not null) CryptographicOperations.ZeroMemory(password);
            // ProxyCredentials contains immutable managed strings; the runtime
            // cannot guarantee immediate erasure of those string instances.
        }
    }
}
