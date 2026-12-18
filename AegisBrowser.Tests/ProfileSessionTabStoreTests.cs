using AegisBrowser.Core;

internal static class ProfileSessionTabStoreTests
{
    public static void Run()
    {
        var count = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new Exception("FAIL: " + name);
            count++;
        }

        var root = Path.Combine(Path.GetTempPath(), "aegis-session-tabs-" + Guid.NewGuid().ToString("N"));
        try
        {
            var profileA = Path.Combine(root, "profile-a");
            var profileB = Path.Combine(root, "profile-b");
            Directory.CreateDirectory(profileA);
            Directory.CreateDirectory(profileB);

            var storeA = new ProfileSessionTabStore(profileA);
            var storeB = new ProfileSessionTabStore(profileB);

            // Default state keeps RestorePreviousTabs disabled and zero URLs persisted.
            var defaultState = storeA.Load();
            Check(!defaultState.RestorePreviousTabs && defaultState.ShowBookmarksBar && (defaultState.OpenTabUrls?.Count ?? 0) == 0,
                "default session tab state disables tab restore");

            storeA.Save(new BrowserUiSessionState(
                ShowBookmarksBar: false,
                RestorePreviousTabs: false,
                OpenTabUrls: ["https://example.com/one"],
                ActiveTabIndex: 0));
            var afterDisabledSave = storeA.Load();
            Check(!afterDisabledSave.RestorePreviousTabs && !afterDisabledSave.ShowBookmarksBar && afterDisabledSave.OpenTabUrls!.Count == 0,
                "disabled RestorePreviousTabs never persists tab URLs to disk");

            // Enabled RestorePreviousTabs sanitizes fragments, OAuth/sensitive query tokens, and blocks unsafe/internal URLs.
            storeA.Save(new BrowserUiSessionState(
                ShowBookmarksBar: true,
                RestorePreviousTabs: true,
                OpenTabUrls:
                [
                    "https://survey.example.com/study?id=42&access_token=secret123&lang=sr#oauth-fragment",
                    "javascript:alert(1)",
                    "https://user:pass@evil.example.com/",
                    BrowserPolicy.DiagnosticsUrl,
                    "http://127.0.0.1:8080/local-page?code=oauth_code&step=2"
                ],
                ActiveTabIndex: 4));

            var reloadedA = storeA.Load();
            Check(reloadedA.RestorePreviousTabs &&
                  reloadedA.OpenTabUrls!.Count == 2 &&
                  reloadedA.OpenTabUrls[0] == "https://survey.example.com/study?id=42&lang=sr" &&
                  reloadedA.OpenTabUrls[1] == "http://127.0.0.1:8080/local-page?step=2" &&
                  reloadedA.ActiveTabIndex == 1,
                "enabled session restore sanitizes sensitive tokens/fragments and rejects unsafe URLs");

            var rawBytesText = File.ReadAllText(Path.Combine(profileA, "browser-ui-session.json"));
            Check(!rawBytesText.Contains("secret123", StringComparison.Ordinal) &&
                  !rawBytesText.Contains("oauth_code", StringComparison.Ordinal) &&
                  !rawBytesText.Contains("oauth-fragment", StringComparison.Ordinal),
                "sensitive query parameters and URL fragments never touch disk");

            // Strict privacy / paused history suppression clears persisted tab URLs even when toggle is true.
            storeA.Save(reloadedA, allowTabPersistence: false);
            Check(storeA.Load().OpenTabUrls!.Count == 0, "privacy suppression clears persisted tab URLs");

            // Profile B remains completely isolated from Profile A.
            var loadedB = storeB.Load();
            Check(!loadedB.RestorePreviousTabs && loadedB.ShowBookmarksBar && loadedB.OpenTabUrls!.Count == 0,
                "profile B session UI settings remain isolated from profile A");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }

        Console.WriteLine($"PASS: {count} profile session tab restore checks");
    }
}
