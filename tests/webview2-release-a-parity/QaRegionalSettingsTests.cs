extern alias GatewayCore;
using AegisBrowser.Core;
using Settings = GatewayCore::AegisBrowser.Core.QaRegionalSettings;
using Store = GatewayCore::AegisBrowser.Core.QaRegionalSettingsStore;

internal static class QaRegionalSettingsTests
{
    public static void Run()
    {
        static void Check(bool value, string label)
        {
            if (!value) throw new InvalidOperationException("FAIL: " + label);
        }
        static void Reject(Settings settings)
        {
            try { settings.Validate(); throw new InvalidOperationException("Invalid regional setting accepted."); }
            catch (ArgumentException) { }
        }
        var directory = Path.Combine(Path.GetTempPath(), "aegis-qa-region-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var expected = new Settings { QaTimezoneId = "America/New_York", QaLocale = "en-US", QaAcceptLanguage = "en-US,en;q=0.9", QaLatitude = 40.7128, QaLongitude = -74.0060 };
            new Settings().RequireQualifiedRuntime();
            try { expected.RequireQualifiedRuntime(); throw new Exception("Unqualified regional emulation was allowed."); }
            catch (InvalidOperationException) { }
            var store = new Store(directory);
            Check(store.Load() == new Settings(), "missing settings use defaults");
            store.Save(expected);
            Check(new Store(directory).Load() == expected, "regional settings round trip");
            var merged = expected.Merge(new Settings { QaLocale = "fr-FR", QaLatitude = 48.8 });
            merged.Validate();
            Check(merged.QaLocale == "fr-FR" && merged.QaAcceptLanguage is null && merged.QaLatitude == 48.8 && merged.QaLongitude == expected.QaLongitude,
                "CLI overrides merge with persisted settings");
            Check(expected.Merge(new Settings { QaLocale = "EN-us" }).QaAcceptLanguage == expected.QaAcceptLanguage,
                "unchanged CLI locale retains language preferences");
            Reject(expected with { QaTimezoneId = "Not/AZone" });
            Reject(expected with { QaLocale = "invalid locale" });
            Reject(expected with { QaAcceptLanguage = "en-US\r\nInjected: yes" });
            Reject(expected with { QaAcceptLanguage = "fr-FR,fr;q=0.9" });
            Reject(expected with { QaLongitude = null });
            Reject(expected with { QaLatitude = double.NaN });
            File.WriteAllText(Path.Combine(directory, "qa-region.json"), "broken");
            try { _ = store.Load(); throw new InvalidOperationException("Corrupt regional settings accepted."); }
            catch (IOException) { }
            try { store.Save(expected); throw new InvalidOperationException("Corrupt regional settings overwritten."); }
            catch (IOException) { }
            Check(File.ReadAllText(Path.Combine(directory, "qa-region.json")) == "broken", "corrupt settings preserved");

            var launch = BrowserEngineSelection.Parse(["--profile=qa", "--qa-timezone=America/New_York", "--qa-locale=en-US", "--qa-lat=40.7", "--qa-lon=-74.0"]);
            Check(launch.QaTimezoneId == expected.QaTimezoneId && launch.QaLocale == expected.QaLocale && launch.QaLatitude == 40.7 && launch.QaLongitude == -74.0,
                "regional CLI overrides parsed");
            foreach (var options in new[] { new[] { "--qa-lat=NaN" }, new[] { "--qa-lon=181" }, new[] { "--qa-timezone=" }, new[] { "--qa-lat=4", "--qa-lat=5" } })
            {
                try { _ = BrowserEngineSelection.Parse(options); throw new InvalidOperationException("Invalid QA argument accepted."); }
                catch (ArgumentException) { }
            }
            try { _ = BrowserEngineSelection.Parse(["--dev-proxy-url=http://proxy.example:8080"]); throw new InvalidOperationException("Proxy hostname accepted."); }
            catch (ArgumentException) { }
            Check(BrowserEngineSelection.Parse(["--dev-proxy-url=http://[::1]:8080"]).DeveloperProxy is not null,
                "literal IPv6 proxy accepted");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
