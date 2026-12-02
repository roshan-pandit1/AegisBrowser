namespace AegisBrowser.Core;

// Preparation only. Path inspection is not an atomic handle-based containment
// boundary; a same-user process can replace a directory after inspection.
// Do not use this observation alone to authorize a browser or a profile.
public static class WebView2ProfilePaths
{
    public const string ProfileSubdirectoryName = "webview2-data";

    // Standard named profiles store WebView2 user data inside a dedicated subdirectory
    // under the leased profile folder so WebView2 never collides with legacy CefSharp
    // RootCachePath / Cache files stored directly in profile-<slug>.
    public static string UserDataFolderForProfile(string root, string profile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        if (profile.Length > 40 || profile.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
            throw new ArgumentException("Profile names require 1–40 ASCII letters, digits, hyphens or underscores.", nameof(profile));
        var normalizedProfile = profile.ToLowerInvariant();
        var canonicalRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var profilePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(canonicalRoot, "profile-" + normalizedProfile)));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var rootPrefix = canonicalRoot + Path.DirectorySeparatorChar;
        if (!profilePath.StartsWith(rootPrefix, comparison))
            throw new IOException("Profile path is outside its root.");
        var userDataFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(profilePath, ProfileSubdirectoryName)));
        var profilePrefix = profilePath + Path.DirectorySeparatorChar;
        if (!userDataFolder.StartsWith(profilePrefix, comparison) || string.Equals(userDataFolder, profilePath, comparison))
            throw new IOException("WebView2 user-data folder must remain isolated inside the profile directory.");
        return userDataFolder;
    }

    public static string FolderFor(string root, Guid profileId)
    {
        if (profileId == Guid.Empty) throw new ArgumentException("A profile identity is required.", nameof(profileId));
        var canonicalRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var result = Path.GetFullPath(Path.Combine(canonicalRoot, profileId.ToString("N")));
        var prefix = Path.EndsInDirectorySeparator(canonicalRoot) ? canonicalRoot : canonicalRoot + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!result.StartsWith(prefix, comparison)) throw new IOException("Profile path is outside its root.");
        return result;
    }

    public static void RequireDistinct(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var canonical = paths.Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p))).ToArray();
        var unique = new HashSet<string>(comparer);
        foreach (var path in canonical)
            if (!unique.Add(path)) throw new IOException("Profile folder collision.");
        foreach (var parent in canonical)
        foreach (var child in canonical)
        {
            var prefix = Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar;
            if (!comparer.Equals(parent, child) && child.StartsWith(prefix,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new IOException("Profile folders overlap.");
        }
    }

    public static void CheckExistingDirectoryChain(string path)
    {
        for (DirectoryInfo? directory = new(Path.GetFullPath(path)); directory is not null; directory = directory.Parent)
        {
            var attributes = File.GetAttributes(directory.FullName);
            if ((attributes & FileAttributes.Directory) == 0 || (attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Profile directory chain is unsafe.");
        }
    }
}
