using System.Globalization;

namespace AegisBrowser.Core;

/// <summary>Parsed result of a quick-paste proxy string. Never exposes credentials via ToString.</summary>
public sealed class ProxyQuickPasteResult
{
    public ProxyQuickPasteResult(ProxyProtocol protocol, string host, int port, ProxyCredentials? credentials)
    {
        if (protocol == ProxyProtocol.Direct)
            throw new ArgumentException("Quick-paste proxy protocol cannot be Direct.", nameof(protocol));
        Protocol = protocol;
        Host = host;
        Port = port;
        Credentials = credentials;
    }

    public ProxyProtocol Protocol { get; }
    public string Host { get; }
    public int Port { get; }
    public ProxyCredentials? Credentials { get; }

    public override string ToString() => "[quick-paste proxy redacted]";
}

/// <summary>
/// Parses common proxy strings (host:port, host:port:user:pass, user:pass@host:port,
/// and scheme://[user:pass@]host:port) without logging or persisting plaintext secrets.
/// </summary>
public static class ProxyQuickPaste
{
    public static ProxyProtocol DetectDefaultProtocolForPort(int port) => port switch
    {
        1001 => ProxyProtocol.Https,
        1002 or 1080 => ProxyProtocol.Socks5,
        _ => ProxyProtocol.Http
    };

    public static bool TryParse(string? rawInput, out ProxyQuickPasteResult? result, out string error)
    {
        result = null;
        error = "";

        if (string.IsNullOrWhiteSpace(rawInput))
        {
            error = "Paste host:port, host:port:user:pass, user:pass@host:port, or scheme://host:port.";
            return false;
        }

        var input = rawInput.Trim();
        if (input.Any(char.IsControl) || input.Any(char.IsWhiteSpace))
        {
            error = "Proxy string cannot contain spaces or control characters.";
            return false;
        }

        ProxyProtocol? explicitProtocol = null;
        var remainder = input;

        var schemeSeparator = remainder.IndexOf("://", StringComparison.Ordinal);
        if (schemeSeparator >= 0)
        {
            var scheme = remainder[..schemeSeparator].ToLowerInvariant();
            explicitProtocol = scheme switch
            {
                "http" => ProxyProtocol.Http,
                "https" => ProxyProtocol.Https,
                "socks5" or "socks5h" => ProxyProtocol.Socks5,
                _ => null
            };
            if (explicitProtocol is null)
            {
                error = "Unsupported scheme. Use http://, https://, socks5://, or socks5h://.";
                return false;
            }
            remainder = remainder[(schemeSeparator + 3)..];
            if (remainder.EndsWith('/') && remainder.Count(c => c == '/') == 1)
                remainder = remainder[..^1];
        }

        if (remainder.Length == 0)
        {
            error = "Enter a proxy host and port.";
            return false;
        }

        if (remainder.IndexOfAny(['/', '\\', '?', '#']) >= 0)
        {
            error = "Proxy string cannot include a URL path, query, or fragment.";
            return false;
        }

        string host;
        int port;
        string? rawUser = null;
        string? rawPass = null;

        // Check user:pass@host:port first whenever the segment after the last '@' is a clean host:port.
        // Checking TrySplitStrictHostPort prevents passwords containing '@' in host:port:user:p@ss from misparsing.
        var lastAt = remainder.LastIndexOf('@');
        if (lastAt >= 0 && TrySplitStrictHostPort(remainder[(lastAt + 1)..], out var atHost, out var atPort))
        {
            var userInfo = remainder[..lastAt];
            var colon = userInfo.IndexOf(':');
            if (colon <= 0 || colon == userInfo.Length - 1)
            {
                error = "Credentials before '@' must be formatted as username:password.";
                return false;
            }
            rawUser = userInfo[..colon];
            rawPass = userInfo[(colon + 1)..];
            host = atHost;
            port = atPort;
        }
        else if (explicitProtocol is not null && lastAt >= 0)
        {
            error = "Expected scheme://username:password@host:port.";
            return false;
        }
        else if (!TrySplitHostPortAndOptionalTrailingAuth(remainder, out host, out port, out rawUser, out rawPass, out error))
        {
            return false;
        }

        var protocol = explicitProtocol ?? DetectDefaultProtocolForPort(port);

        try
        {
            ProxyCredentials? credentials = null;
            if (rawUser is not null || rawPass is not null)
            {
                if (string.IsNullOrEmpty(rawUser) || string.IsNullOrEmpty(rawPass))
                {
                    error = "Enter both username and password, or omit both.";
                    return false;
                }
                credentials = new ProxyCredentials(rawUser, rawPass);
                ProxyValidation.ValidateCredentialsForProtocol(protocol, credentials);
            }

            var probeDraft = new ProxyDraft(
                protocol,
                host,
                port,
                credentials is not null,
                credentials is not null ? Guid.NewGuid() : null,
                "",
                true);
            ProxyValidation.Validate(probeDraft);

            result = new ProxyQuickPasteResult(protocol, host, port, credentials);
            error = "";
            return true;
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool TrySplitStrictHostPort(string value, out string host, out int port)
    {
        host = "";
        port = 0;
        if (string.IsNullOrEmpty(value))
            return false;

        if (value.StartsWith('['))
        {
            var closeBracket = value.IndexOf("]:", StringComparison.Ordinal);
            if (closeBracket <= 1)
                return false;
            var portPart = value[(closeBracket + 2)..];
            if (portPart.Contains(':') || !TryParsePort(portPart, out port))
                return false;
            host = value[1..closeBracket];
            return true;
        }

        var firstColon = value.IndexOf(':');
        if (firstColon <= 0 || value.IndexOf(':', firstColon + 1) >= 0)
            return false;

        if (!TryParsePort(value[(firstColon + 1)..], out port))
            return false;

        host = value[..firstColon];
        return true;
    }

    private static bool TrySplitHostPortAndOptionalTrailingAuth(
        string value,
        out string host,
        out int port,
        out string? user,
        out string? pass,
        out string error)
    {
        host = "";
        port = 0;
        user = null;
        pass = null;
        error = "";

        if (value.StartsWith('['))
        {
            var closeBracket = value.IndexOf(']');
            if (closeBracket <= 1)
            {
                error = "Wrap IPv6 addresses in brackets with a port, e.g. [::1]:1080.";
                return false;
            }
            if (closeBracket == value.Length - 1 || value[closeBracket + 1] != ':')
            {
                error = "Include a proxy port after the IPv6 address, e.g. [::1]:1080.";
                return false;
            }
            host = value[1..closeBracket];
            var afterHost = value[(closeBracket + 2)..];
            var ipv6Parts = afterHost.Split(':', 3);
            if (!TryParsePort(ipv6Parts[0], out port))
            {
                error = "Proxy port must be between 1 and 65535.";
                return false;
            }
            if (ipv6Parts.Length == 1)
                return true;
            if (ipv6Parts.Length == 2 || ipv6Parts[1].Length == 0 || ipv6Parts[2].Length == 0)
            {
                error = "Expected [ipv6]:port or [ipv6]:port:username:password.";
                return false;
            }
            user = ipv6Parts[1];
            pass = ipv6Parts[2];
            return true;
        }

        var parts = value.Split(':', 4);
        if (parts.Length < 2)
        {
            error = "Include both host and port (e.g. proxy.example:8080).";
            return false;
        }

        if (!TryParsePort(parts[1], out port))
        {
            error = parts.Length > 2
                ? "Wrap IPv6 addresses in brackets (e.g. [::1]:1080) or enter a valid port (1–65535)."
                : "Proxy port must be between 1 and 65535.";
            return false;
        }

        host = parts[0];
        if (parts.Length == 2)
            return true;

        if (parts.Length == 3 || parts[2].Length == 0 || parts[3].Length == 0)
        {
            error = "Expected host:port or host:port:username:password.";
            return false;
        }

        user = parts[2];
        pass = parts[3];
        return true;
    }

    private static bool TryParsePort(string text, out int port)
    {
        if (text.Length is >= 1 and <= 5 &&
            text.All(char.IsAsciiDigit) &&
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port) &&
            port is >= 1 and <= 65535)
        {
            return true;
        }
        port = 0;
        return false;
    }
}
