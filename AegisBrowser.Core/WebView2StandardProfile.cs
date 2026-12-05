namespace AegisBrowser.Core;

public static class WebView2StandardProfile
{
    public static string PrepareUserDataFolder(string root, string profile, ProfileLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        var normalizedProfile = BrowserPolicy.ReadProfile(["--profile=" + profile]);
        var profilePath = BrowserPolicy.ProfilePath(root, normalizedProfile);
        if (!lease.IsHeldFor(profilePath))
            throw new IOException("The active profile lease is required before preparing the WebView2 user-data folder.");
        WebView2ProfilePaths.CheckExistingDirectoryChain(profilePath);
        var legacyCefCache = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(profilePath, "Cache")));
        var userDataFolder = WebView2ProfilePaths.UserDataFolderForProfile(root, normalizedProfile);
        WebView2ProfilePaths.RequireDistinct([legacyCefCache, userDataFolder]);
        if (File.Exists(userDataFolder))
            throw new IOException("WebView2 user-data folder path is occupied by a file.");
        Directory.CreateDirectory(userDataFolder);
        WebView2ProfilePaths.CheckExistingDirectoryChain(userDataFolder);
        return userDataFolder;
    }
}
