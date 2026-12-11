using AegisBrowser.Core;

namespace AegisBrowser;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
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
            // The manager is a regular WinForms window; it never initializes WebView2 or holds a profile lease.
            if (selection.ProfileArguments.Length == 1 && selection.ProfileArguments[0].Equals("--profiles", StringComparison.OrdinalIgnoreCase))
            {
                using var manager = new ProfileManagerForm(root);
                Application.Run(manager);
                return;
            }

            var profile = BrowserPolicy.ReadProfile(selection.ProfileArguments);
            var path = BrowserPolicy.ProfilePath(root, profile);
            ProfileRepository.CheckSafeProfilePath(root, profile);
            lease = new ProfileLease(path);
            ProfileSettingsTransactions.EnsureNoPending(root, profile);
            var profileRepository = new ProfileRepository(root);
            var definition = profileRepository.GetOrMigrate(profile, lease);
            var deviceFingerprint = profileRepository.GetDeviceFingerprint(definition.Id);
            var proxyRepository = new ProxyRepository(root);
            proxyRepository.EnsureRuntimeReady(definition, lease);
            _ = new PrivacySettingsStore(path, requireExistingDirectory: true).Load();
            var qaSettings = new QaRegionalSettingsStore(path).Load().Merge(new QaRegionalSettings
            {
                QaTimezoneId = selection.QaTimezoneId,
                QaLocale = selection.QaLocale,
                QaLatitude = selection.QaLatitude,
                QaLongitude = selection.QaLongitude
            });
            qaSettings.Validate();

            WebView2QualificationPolicy.RejectRuntimeOverrides(Environment.GetEnvironmentVariables().Keys.Cast<string>());
            var runtime = WebView2RuntimeProbe.CheckInstalledEvergreenRuntime();
            if (!runtime.IsAvailable)
            {
                MessageBox.Show(runtime.UserMessage, "Microsoft Edge WebView2 Runtime Required",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                Environment.ExitCode = 1;
                return;
            }
            qaSettings.RequireQualifiedRuntime(runtimeQualified: runtime.IsAvailable);
            var webView2Folder = WebView2StandardProfile.PrepareUserDataFolder(root, profile, lease);
            using var developerCredentials = ExperimentalProxyLoopbackOptions.DeveloperCredentials(selection.DeveloperProxyAuthEnv);
            LoopbackProxyGateway? gateway = null;
            try
            {
                bool developerCliOverride;
                ProfileProxyStatus initialProxyStatus;
                if (selection.DeveloperProxy is not null)
                {
                    gateway = LoopbackProxyGateway.StartDeveloper(selection.DeveloperProxy, developerCredentials);
                    developerCliOverride = true;
                    initialProxyStatus = ProfileProxyStatus.DeveloperCliOverride();
                }
                else
                {
                    gateway = LoopbackProxyGateway.StartStandardProfile();
                    developerCliOverride = false;
                    var savedProxy = proxyRepository.Get(definition, lease);
                    var proxyVault = new ProxyCredentialVault(root);
                    initialProxyStatus = gateway.ApplyProfileProxyAsync(savedProxy, definition.Id, proxyVault).GetAwaiter().GetResult();
                }

                using var webViewWindow = new MainForm(profile, path, webView2Folder, lease, runtime.Version!,
                    selection.CompatibilityPreset, gateway, qaSettings,
                    profilesRoot: root, developerCliOverride: developerCliOverride, initialProxyStatus: initialProxyStatus,
                    deviceFingerprint: deviceFingerprint);
                Application.Run(webViewWindow);
            }
            finally { if (gateway is not null) gateway.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        }
        catch (Exception ex)
        {
            MessageBox.Show("Aegis Browser could not start. The profile may already be open.\n\n" + ex.Message,
                "Aegis Browser", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Environment.ExitCode = 1;
        }
        finally
        {
            lease?.Dispose();
        }
    }
}
