using System.Net;
using System.Text;
using System.Security.Cryptography;

namespace AegisBrowser.Core;

/// <summary>Explicit, development-only choice between literal loopback families.</summary>
public static class ExperimentalProxyLoopbackOptions
{
    // No caller-supplied address is parsed; any unrecognized value is an
    // error. This chooses a fixture family and does not provide containment.
    public static IPAddress Address(string? ipv6OptIn) => ipv6OptIn switch
    {
        null => IPAddress.Loopback,
        "1" => IPAddress.IPv6Loopback,
        _ => throw new ArgumentException("The experimental IPv6 option must be omitted or set to 1.")
    };

    /// <summary>Read transient user:password material without including its value in errors.</summary>
    public static Socks5FixtureCredentials? DeveloperCredentials(string? variableName)
    {
        if (variableName is null) return null;
        BrowserEngineSelection.ValidateDeveloperCredentialVariableName(variableName);
        var value = Environment.GetEnvironmentVariable(variableName);
        var separator = value?.IndexOf(':') ?? -1;
        if (separator <= 0 || separator == value!.Length - 1)
            throw new ArgumentException("Developer proxy credentials are missing or invalid; expected user:password.");
        byte[]? user = null, password = null;
        try
        {
            var encoding = new UTF8Encoding(false, true);
            user = encoding.GetBytes(value[..separator]);
            password = encoding.GetBytes(value[(separator + 1)..]);
            if (user.Length is < 1 or > 255 || password.Length is < 1 or > 255 ||
                user.Any(b => b < 32 || b == 127 || b == (byte)':') || password.Any(b => b < 32 || b == 127))
                throw new ArgumentException("Developer proxy credentials are invalid.");
            return new Socks5FixtureCredentials(user, password);
        }
        catch (EncoderFallbackException) { throw new ArgumentException("Developer proxy credentials are invalid."); }
        finally
        {
            if (user is not null) CryptographicOperations.ZeroMemory(user);
            if (password is not null) CryptographicOperations.ZeroMemory(password);
        }
    }
}
