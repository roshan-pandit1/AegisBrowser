using AegisBrowser.Core;
using CefSharp;
using CefSharp.WinForms;

namespace AegisBrowser;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var initialized = false;
        ProfileLease? lease = null;
        try
        {
            var selection = BrowserEngineSelection.Parse(args);
            if (selection.Engine == BrowserEngine.WebView2Qualification)
            {
                WebView2QualificationPolicy.RejectRuntimeOverrides(Environment.GetEnvironmentVariables().Keys.Cast<string>());
                using var qualification = new WebView2QualificationForm(selection.QualificationProfile, selection.Scenario, selection.StorageQualification, selection.StorageInPrivate);
                Application.Run(qualification);
                qualification.RecordMessageLoopReturned();
                return;
            }
            if (selection.Engine == BrowserEngine.WebView2MainExperimental)
            {
                WebView2QualificationPolicy.RejectRuntimeOverrides(Environment.GetEnvironmentVariables().Keys.Cast<string>());
                using var experimental = new MainForm(selection.QualificationProfile);
                Application.Run(experimental);
                experimental.RecordExperimentalMessageLoopReturned();
                return;
            }
            var root = ProfileCatalog.DefaultRoot;
            // The manager is a regular WinForms window; it never initializes WebView2/CEF or holds a profile lease.
            if (selection.CefArguments.Length == 1 && selection.CefArguments[0].Equals("--profiles", StringComparison.OrdinalIgnoreCase))
            {
                using var manager = new ProfileManagerForm(root);
                Application.Run(manager);
                return;
            }
            var profile = BrowserPolicy.ReadProfile(selection.CefArguments);
            var path = BrowserPolicy.ProfilePath(root, profile);
            ProfileRepository.CheckSafeProfilePath(root, profile);
            lease = new ProfileLease(path);
            ProfileSettingsTransactions.EnsureNoPending(root, profile);
            var definition = new ProfileRepository(root).GetOrMigrate(profile, lease);
            new ProxyRepository(root).EnsureRuntimeReady(definition, lease);
            _ = new PrivacySettingsStore(path, requireExistingDirectory: true).Load();

            if (selection.Engine == BrowserEngine.WebView2)
            {
                WebView2QualificationPolicy.RejectRuntimeOverrides(Environment.GetEnvironmentVariables().Keys.Cast<string>());
                var runtime = WebView2RuntimeProbe.CheckInstalledEvergreenRuntime();
                if (!runtime.IsAvailable)
                {
                    MessageBox.Show(runtime.UserMessage, "Microsoft Edge WebView2 Runtime Required",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    Environment.ExitCode = 1;
                    return;
                }
                var webView2Folder = WebView2StandardProfile.PrepareUserDataFolder(root, profile, lease);
                using var webViewWindow = new MainForm(profile, path, webView2Folder, lease, runtime.Version!);
                Application.Run(webViewWindow);
                return;
            }

            var settings = new CefSettings
            {
                RootCachePath = path,
                CachePath = Path.Combine(path, "Cache"),
                LogFile = Path.Combine(path, "chromium.log"),
                LogSeverity = LogSeverity.Warning
            };
            // Do not pass application command-line arguments through to Chromium.
            settings.CommandLineArgsDisabled = true;
            initialized = InitializeChromiumAfterPrivacyCheck(path, () =>
            {
                Cef.EnableWaitForBrowsersToClose();
                return Cef.Initialize(settings);
            });
            if (!initialized) throw new InvalidOperationException("Chromium initialization failed.");
            using var context = Cef.GetGlobalRequestContext();
            if (!context.RegisterSchemeHandlerFactory("https", "aegis-diagnostics.invalid", new DiagnosticsFactory()))
                throw new InvalidOperationException("Could not register local diagnostics.");
            using var window = new MainForm(profile, path, lease);
            Application.Run(window);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Aegis Browser could not start. The profile may already be open.\n\n" + ex.Message,
                "Aegis Browser", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Environment.ExitCode = 1;
        }
        finally
        {
            if (initialized) { Cef.WaitForBrowsersToClose(10000); Cef.Shutdown(); }
            lease?.Dispose();
        }
    }

    // Validate persisted privacy policy before starting the Chromium process tree.
    // MainForm validates it again when it constructs its live privacy session.
    internal static bool InitializeChromiumAfterPrivacyCheck(string profilePath, Func<bool> initialize)
    {
        _ = new PrivacySettingsStore(profilePath, requireExistingDirectory: true).Load();
        return initialize();
    }
}
