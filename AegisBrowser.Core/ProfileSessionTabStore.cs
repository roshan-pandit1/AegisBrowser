using System.Text.Json;

namespace AegisBrowser.Core;

public sealed record BrowserUiSessionState(
    bool ShowBookmarksBar = true,
    bool RestorePreviousTabs = false,
    IReadOnlyList<string>? OpenTabUrls = null,
    int ActiveTabIndex = 0);

/// <summary>
/// Profile-isolated UI and optional session-tab restore state.
/// Defaults to RestorePreviousTabs = false and strips credentials, fragments,
/// non-web schemes, internal diagnostics, and sensitive OAuth/auth query tokens.
/// </summary>
public sealed class ProfileSessionTabStore
{
    public const int MaxRestoredTabs = 25;
    private const int MaxFileBytes = 256 * 1024;
    private const int MaxUrlLength = 2048;

    private static readonly HashSet<string> SensitiveQueryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "access_token", "id_token", "refresh_token", "token", "auth_token",
        "code", "password", "passwd", "pwd", "secret", "client_secret",
        "apikey", "api_key", "key", "sig", "signature", "session_key"
    };

    private readonly string directory;
    private readonly string filePath;

    public ProfileSessionTabStore(string profileDirectory)
    {
        if (string.IsNullOrWhiteSpace(profileDirectory))
            throw new ArgumentException("A profile directory is required.", nameof(profileDirectory));
        directory = Path.GetFullPath(profileDirectory);
        filePath = Path.Combine(directory, "browser-ui-session.json");
    }

    private static BrowserUiSessionState DefaultState() => new(OpenTabUrls: []);

    public BrowserUiSessionState Load()
    {
        CheckDirectoryNoReparse();
        if (!File.Exists(filePath))
            return DefaultState();

        CheckFileNoReparse(filePath);
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxFileBytes)
                return DefaultState();

            var loaded = JsonSerializer.Deserialize<BrowserUiSessionState>(stream);
            if (loaded is null)
                return DefaultState();

            var sanitizedUrls = SanitizeTabList(loaded.RestorePreviousTabs ? loaded.OpenTabUrls : null);
            var clampedIndex = sanitizedUrls.Count == 0
                ? 0
                : Math.Clamp(loaded.ActiveTabIndex, 0, sanitizedUrls.Count - 1);

            return new BrowserUiSessionState(
                ShowBookmarksBar: loaded.ShowBookmarksBar,
                RestorePreviousTabs: loaded.RestorePreviousTabs,
                OpenTabUrls: sanitizedUrls,
                ActiveTabIndex: clampedIndex);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return DefaultState();
        }
    }

    public void Save(BrowserUiSessionState state, bool allowTabPersistence = true)
    {
        ArgumentNullException.ThrowIfNull(state);
        Directory.CreateDirectory(directory);
        CheckDirectoryNoReparse();
        CheckFileNoReparse(filePath);

        var persistUrls = state.RestorePreviousTabs && allowTabPersistence;
        var sanitizedUrls = persistUrls ? SanitizeTabList(state.OpenTabUrls) : [];
        var clampedIndex = sanitizedUrls.Count == 0
            ? 0
            : Math.Clamp(state.ActiveTabIndex, 0, sanitizedUrls.Count - 1);

        var normalized = new BrowserUiSessionState(
            ShowBookmarksBar: state.ShowBookmarksBar,
            RestorePreviousTabs: state.RestorePreviousTabs,
            OpenTabUrls: sanitizedUrls,
            ActiveTabIndex: clampedIndex);

        var bytes = JsonSerializer.SerializeToUtf8Bytes(normalized);
        if (bytes.Length > MaxFileBytes)
            throw new IOException("Session UI state exceeds size limit.");

        var tempPath = Path.Combine(directory, ".ui-session-" + Guid.NewGuid().ToString("N") + ".tmp");
        var created = false;
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(bytes);
                stream.Flush(true);
            }
            CheckFileNoReparse(filePath);
            File.Move(tempPath, filePath, overwrite: true);
            created = false;
        }
        finally
        {
            if (created && File.Exists(tempPath))
            {
                try { File.Delete(tempPath); }
                catch (IOException) { }
            }
        }
    }

    public static IReadOnlyList<string> SanitizeTabList(IEnumerable<string>? urls)
    {
        if (urls is null) return [];
        var list = new List<string>();
        foreach (var raw in urls)
        {
            if (list.Count >= MaxRestoredTabs) break;
            if (TrySanitizeRestorableUrl(raw, out var clean))
                list.Add(clean);
        }
        return list;
    }

    public static bool TrySanitizeRestorableUrl(string? rawUrl, out string sanitized)
    {
        sanitized = "";
        if (string.IsNullOrWhiteSpace(rawUrl) || rawUrl.Length > MaxUrlLength || rawUrl.Any(char.IsControl))
            return false;
        if (WebView2ParityPolicy.IsDiagnosticsUrl(rawUrl))
            return false;
        if (!BrowserPolicy.IsWebUrl(rawUrl))
            return false;
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri))
            return false;
        if (uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo) || string.IsNullOrWhiteSpace(uri.Host))
            return false;

        var filteredQuery = FilterSensitiveQueryParameters(uri.Query);
        var builder = new UriBuilder(uri)
        {
            UserName = "",
            Password = "",
            Fragment = "",
            Query = filteredQuery
        };
        var candidate = builder.Uri.AbsoluteUri;
        if (candidate.Length > MaxUrlLength || WebView2ParityPolicy.IsDiagnosticsUrl(candidate))
            return false;

        sanitized = candidate;
        return true;
    }

    private static string FilterSensitiveQueryParameters(string rawQuery)
    {
        if (string.IsNullOrEmpty(rawQuery) || rawQuery == "?")
            return "";

        var trimmed = rawQuery.StartsWith('?') ? rawQuery[1..] : rawQuery;
        var parts = trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries);
        var kept = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            var eqIdx = part.IndexOf('=');
            var rawKey = eqIdx >= 0 ? part[..eqIdx] : part;
            string decodedKey;
            try { decodedKey = Uri.UnescapeDataString(rawKey).Trim(); }
            catch (UriFormatException) { decodedKey = rawKey.Trim(); }

            if (SensitiveQueryKeys.Contains(decodedKey))
                continue;

            kept.Add(part);
        }
        return kept.Count == 0 ? "" : string.Join('&', kept);
    }

    private void CheckDirectoryNoReparse()
    {
        for (var current = new DirectoryInfo(directory); current is not null && current.Exists; current = current.Parent)
        {
            var attrs = File.GetAttributes(current.FullName);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked session state directories are not supported.");
        }
    }

    private static void CheckFileNoReparse(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new IOException("Linked or directory session state files are not supported.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }
}
