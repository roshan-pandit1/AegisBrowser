using System.Globalization;
using System.Text;

namespace AegisBrowser.Core;

/// <summary>
/// Thread-safe, profile-isolated diagnostics logger for WebView2 process failures,
/// blocked script window.close() attempts, and CDP/subframe isolation diagnostics.
/// </summary>
public sealed class ProfileDiagnosticsLogger
{
    public const string DefaultLogFileName = "webview2-diagnostics.log";
    private const string RotatedLogFileName = "webview2-diagnostics.prev.log";
    private const int MaxFileBytes = 1024 * 1024;
    private const int MaxInMemoryEntries = 256;
    private const int MaxLoggedUrlLength = 512;

    private static readonly HashSet<string> SensitiveQueryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "access_token", "id_token", "refresh_token", "token", "auth_token",
        "code", "password", "passwd", "pwd", "secret", "client_secret",
        "apikey", "api_key", "key", "sig", "signature", "session_key"
    };

    private readonly object gate = new();
    private readonly Queue<string> recentEntries = new();
    private readonly string? directory;
    private readonly string? filePath;

    public ProfileDiagnosticsLogger(string? profileDirectory)
    {
        if (!string.IsNullOrWhiteSpace(profileDirectory))
        {
            directory = Path.GetFullPath(profileDirectory);
            filePath = Path.Combine(directory, DefaultLogFileName);
        }
    }

    public string? FilePath => filePath;

    public string LogProcessFailed(
        string processFailedKind,
        string reason,
        int exitCode,
        string? currentUrl,
        string? processDescription = null,
        string? recoveryAction = null)
    {
        var sb = new StringBuilder(256);
        sb.Append(DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        sb.Append(" [ProcessFailed] kind=").Append(SanitizeToken(processFailedKind, "Unknown"));
        sb.Append(" reason=").Append(SanitizeToken(reason, "Unknown"));
        sb.Append(" exitCode=").Append(exitCode.ToString(CultureInfo.InvariantCulture));
        sb.Append(" url=").Append(SanitizeUrl(currentUrl));
        if (!string.IsNullOrWhiteSpace(processDescription))
            sb.Append(" process=\"").Append(SanitizeInlineText(processDescription, 96)).Append('"');
        if (!string.IsNullOrWhiteSpace(recoveryAction))
            sb.Append(" recovery=").Append(SanitizeToken(recoveryAction, "None"));

        var entry = sb.ToString();
        AppendLine(entry);
        return entry;
    }

    public string LogWindowCloseBlocked(string? currentUrl, string tabContext = "main-tab")
    {
        var entry = string.Create(
            CultureInfo.InvariantCulture,
            $"{DateTimeOffset.UtcNow:O} [WindowCloseBlocked] tab={SanitizeToken(tabContext, "main-tab")} url={SanitizeUrl(currentUrl)}");
        AppendLine(entry);
        return entry;
    }

    public string LogCdpOrIsolationWarning(string category, string detail, string? currentUrl = null)
    {
        var sb = new StringBuilder(256);
        sb.Append(DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        sb.Append(" [IsolationDiagnostic] category=").Append(SanitizeToken(category, "General"));
        sb.Append(" detail=\"").Append(SanitizeInlineText(detail, 160)).Append('"');
        if (!string.IsNullOrWhiteSpace(currentUrl))
            sb.Append(" url=").Append(SanitizeUrl(currentUrl));

        var entry = sb.ToString();
        AppendLine(entry);
        return entry;
    }

    public IReadOnlyList<string> SnapshotEntries()
    {
        lock (gate)
            return recentEntries.ToArray();
    }

    public string ReadLogText()
    {
        lock (gate)
        {
            if (filePath is not null && directory is not null)
            {
                try
                {
                    if (!IsReparsePoint(directory) && File.Exists(filePath) && !IsFileReparsePoint(filePath))
                        return File.ReadAllText(filePath, Encoding.UTF8);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            return recentEntries.Count == 0 ? "" : string.Join(Environment.NewLine, recentEntries) + Environment.NewLine;
        }
    }

    public static string SanitizeUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            return "(none)";

        var trimmed = StripControlCharacters(rawUrl.Trim());
        if (trimmed.Length == 0)
            return "(none)";

        if (string.Equals(trimmed, "about:blank", StringComparison.OrdinalIgnoreCase))
            return "about:blank";

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            return trimmed.Length <= 128 ? trimmed : trimmed[..128];

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return $"{uri.Scheme.ToLowerInvariant()}:(non-http)";
        }

        var authority = uri.IsDefaultPort
            ? uri.IdnHost
            : string.Create(CultureInfo.InvariantCulture, $"{uri.IdnHost}:{uri.Port}");
        var basePart = $"{uri.Scheme.ToLowerInvariant()}://{authority}{uri.AbsolutePath}";

        if (string.IsNullOrEmpty(uri.Query) || uri.Query == "?")
            return basePart.Length <= MaxLoggedUrlLength ? basePart : basePart[..MaxLoggedUrlLength];

        var rawQuery = uri.Query.TrimStart('?');
        var keptPairs = new List<string>();
        foreach (var pair in rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eqIdx = pair.IndexOf('=');
            var rawKey = eqIdx >= 0 ? pair[..eqIdx] : pair;
            string decodedKey;
            try { decodedKey = Uri.UnescapeDataString(rawKey); }
            catch (UriFormatException) { decodedKey = rawKey; }

            if (SensitiveQueryKeys.Contains(decodedKey))
                keptPairs.Add($"{rawKey}=[REDACTED]");
            else
                keptPairs.Add(pair);
        }

        var rebuilt = keptPairs.Count > 0 ? $"{basePart}?{string.Join("&", keptPairs)}" : basePart;
        return rebuilt.Length <= MaxLoggedUrlLength ? rebuilt : rebuilt[..MaxLoggedUrlLength];
    }

    private void AppendLine(string line)
    {
        lock (gate)
        {
            if (recentEntries.Count >= MaxInMemoryEntries)
                recentEntries.Dequeue();
            recentEntries.Enqueue(line);

            if (directory is null || filePath is null)
                return;

            try
            {
                Directory.CreateDirectory(directory);
                if (IsReparsePoint(directory) || IsFileReparsePoint(filePath))
                    return;

                if (File.Exists(filePath))
                {
                    var info = new FileInfo(filePath);
                    if (info.Length >= MaxFileBytes)
                    {
                        var rotatedPath = Path.Combine(directory, RotatedLogFileName);
                        if (!IsFileReparsePoint(rotatedPath))
                            File.Move(filePath, rotatedPath, overwrite: true);
                    }
                }

                using var stream = new FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.Read);
                var bytes = Encoding.UTF8.GetBytes(line + Environment.NewLine);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static bool IsReparsePoint(string dirPath)
    {
        var info = new DirectoryInfo(dirPath);
        return info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0;
    }

    private static bool IsFileReparsePoint(string path)
    {
        var info = new FileInfo(path);
        return info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0;
    }

    private static string SanitizeToken(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value.Trim())
        {
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.')
                sb.Append(ch);
        }
        return sb.Length > 0 ? sb.ToString() : fallback;
    }

    private static string SanitizeInlineText(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "";
        var clean = StripControlCharacters(value.Trim()).Replace('"', '\'');
        return clean.Length <= maxLen ? clean : clean[..maxLen];
    }

    private static string StripControlCharacters(string input)
    {
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (!char.IsControl(ch))
                sb.Append(ch);
        }
        return sb.ToString();
    }
}
