namespace AegisBrowser.Core;

public enum BrowserEngine { WebView2, WebView2Qualification, WebView2MainExperimental }
public sealed record BrowserLaunch(BrowserEngine Engine, Guid QualificationProfile, string[] ProfileArguments,
    WebView2Scenario? Scenario = null, bool StorageQualification = false, bool StorageInPrivate = false,
    bool CompatibilityPreset = false, Uri? DeveloperProxy = null, string? DeveloperProxyAuthEnv = null,
    string? QaTimezoneId = null, string? QaLocale = null, double? QaLatitude = null, double? QaLongitude = null);

public sealed record WebView2RuntimeStatus(bool IsAvailable, string? Version, string UserMessage);

public static class WebView2RuntimeAvailability
{
    public const string DownloadGuidance =
        "Microsoft Edge WebView2 Evergreen Runtime is required to run Aegis Browser's sandboxed browser engine on Windows 11.\n\n" +
        "Install or repair 'Microsoft Edge WebView2 Runtime' through Windows Settings > Apps > Installed apps (Modify -> Repair) " +
        "or from Microsoft's official WebView2 download page, then relaunch Aegis Browser.";

    public static WebView2RuntimeStatus Evaluate(string? versionString, Exception? error = null)
    {
        if (error is not null || string.IsNullOrWhiteSpace(versionString))
            return new(false, null, DownloadGuidance);
        var trimmed = versionString.Trim();
        if (trimmed.Length > 128 || trimmed.Any(char.IsControl))
            return new(false, null, "Installed Microsoft Edge WebView2 Runtime reported an invalid version string. Repair Microsoft Edge WebView2 Runtime and retry.");
        return new(true, trimmed, $"Microsoft Edge WebView2 Evergreen Runtime ({trimmed})");
    }
}

public static class BrowserEngineSelection
{
    // Standard desktop launches (--profile=<Name> or default) use sandboxed WebView2.
    // Legacy unsandboxed CefSharp support has been removed in Release A.
    // Qualification profiles remain isolated from application profiles.
    public static BrowserLaunch Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!args.Any(a => a.StartsWith("--engine=", StringComparison.OrdinalIgnoreCase)))
        {
            if (args.Length == 1 && args[0].Equals("--profiles", StringComparison.OrdinalIgnoreCase))
                return new(BrowserEngine.WebView2, Guid.Empty, args);
            var profileArgs = new List<string>();
            bool compatibility = false;
            Uri? developerProxy = null;
            string? authEnv = null;
            string? qaTimezone = null, qaLocale = null;
            double? qaLat = null, qaLon = null;
            foreach (var arg in args)
            {
                if (arg.Equals("--preset=compat", StringComparison.OrdinalIgnoreCase) && !compatibility) compatibility = true;
                else if (arg.StartsWith("--dev-proxy-url=", StringComparison.OrdinalIgnoreCase) && developerProxy is null)
                    developerProxy = ParseDeveloperProxy(arg[16..]);
                else if (arg.StartsWith("--dev-proxy-auth-env=", StringComparison.OrdinalIgnoreCase) && authEnv is null)
                {
                    authEnv = arg[21..];
                    ValidateDeveloperCredentialVariableName(authEnv);
                }
                else if (arg.StartsWith("--qa-timezone=", StringComparison.OrdinalIgnoreCase) && qaTimezone is null)
                    qaTimezone = QaOptionValue(arg, "--qa-timezone=");
                else if (arg.StartsWith("--qa-locale=", StringComparison.OrdinalIgnoreCase) && qaLocale is null)
                    qaLocale = QaOptionValue(arg, "--qa-locale=");
                else if (arg.StartsWith("--qa-lat=", StringComparison.OrdinalIgnoreCase) && qaLat is null)
                    qaLat = QaCoordinate(arg, "--qa-lat=", -90, 90);
                else if (arg.StartsWith("--qa-lon=", StringComparison.OrdinalIgnoreCase) && qaLon is null)
                    qaLon = QaCoordinate(arg, "--qa-lon=", -180, 180);
                else profileArgs.Add(arg);
            }
            ValidateStandardProfileArgs(profileArgs.ToArray());
            if (authEnv is not null && developerProxy is null) throw new ArgumentException("Developer proxy credentials require a proxy URL.");
            return new(BrowserEngine.WebView2, Guid.Empty, profileArgs.ToArray(), CompatibilityPreset: compatibility, DeveloperProxy: developerProxy, DeveloperProxyAuthEnv: authEnv,
                QaTimezoneId: qaTimezone, QaLocale: qaLocale, QaLatitude: qaLat, QaLongitude: qaLon);
        }
        if (args[0].Equals("--engine=cef-legacy", StringComparison.OrdinalIgnoreCase) ||
            args[0].Equals("--engine=cefsharp", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Legacy CefSharp engine support has been removed; standard profiles run on sandboxed WebView2.");
        }
        if (args.Length < 2 || args.Length > 5 ||
            !(args[0].Equals("--engine=webview2", StringComparison.OrdinalIgnoreCase) ||
              args[0].Equals("--engine=webview2-main", StringComparison.OrdinalIgnoreCase)) ||
            !args[1].StartsWith("--qualification-profile=", StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParseExact(args[1][24..], "D", out var id) || id == Guid.Empty)
            throw new ArgumentException("WebView2 qualification requires --engine=webview2 or --engine=webview2-main and --qualification-profile=<GUID>; standard profiles launch WebView2 without --engine.");
        var engine = args[0].Equals("--engine=webview2-main", StringComparison.OrdinalIgnoreCase)
            ? BrowserEngine.WebView2MainExperimental : BrowserEngine.WebView2Qualification;
        WebView2Scenario? scenario = null;
        bool storage = false;
        bool inPrivate = false;
        foreach (var option in args.Skip(2))
        {
            const string scenarioPrefix = "--lifecycle-scenario=";
            if (option.StartsWith(scenarioPrefix, StringComparison.Ordinal))
            {
                var value = option[scenarioPrefix.Length..];
                if (scenario is not null || !Enum.TryParse<WebView2Scenario>(value, false, out var parsed) ||
                    !Enum.IsDefined(parsed) || parsed.ToString() != value) throw new ArgumentException("Invalid lifecycle scenario.");
                scenario = parsed;
            }
            else if (option == "--storage-qualification=true" && !storage) storage = true;
            else if (option == "--storage-inprivate=true" && !inPrivate) inPrivate = true;
            else throw new ArgumentException("Invalid qualification option.");
        }
        if (inPrivate && !storage) throw new ArgumentException("InPrivate qualification requires storage qualification mode.");
        if (engine != BrowserEngine.WebView2Qualification && (scenario is not null || storage || inPrivate))
            throw new ArgumentException("Qualification options require the WebView2 qualification shell.");
        return new(engine, id, [], scenario, storage, inPrivate);
    }

    private static string QaOptionValue(string option, string prefix)
    {
        var value = option[prefix.Length..];
        if (value.Length is < 1 or > 128 || value.Any(char.IsControl)) throw new ArgumentException("Invalid regional QA option.");
        return value;
    }

    private static double QaCoordinate(string option, string prefix, double minimum, double maximum)
    {
        if (!double.TryParse(option.AsSpan(prefix.Length), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value) || value < minimum || value > maximum)
            throw new ArgumentException("Invalid regional QA coordinate.");
        return value;
    }

    internal static void ValidateDeveloperCredentialVariableName(string variableName)
    {
        if (variableName.Length is < 1 or > 128 || !(char.IsAsciiLetter(variableName[0]) || variableName[0] == '_') ||
            variableName.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '_')))
            throw new ArgumentException("Invalid developer proxy credential environment variable name.");
    }

    public static Uri ParseDeveloperProxy(string value)
    {
        if (value.Any(char.IsWhiteSpace) || !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https" or "socks5" or "socks5h") || !System.Net.IPAddress.TryParse(uri.Host.Trim('[', ']'), out _) || uri.UserInfo.Length != 0 ||
            uri.Port is < 1 or > 65535 || uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            value.LastIndexOf(':') <= value.IndexOf("://", StringComparison.Ordinal) + 2 ||
            !int.TryParse(value.AsSpan(value.LastIndexOf(':') + 1), out var explicitPort) || explicitPort != uri.Port)
            throw new ArgumentException("Developer proxy must use an IP literal and explicit port with no embedded credentials.");
        return uri;
    }

    internal static string NormalizeProfileSlug(string profile)
    {
        if (string.IsNullOrEmpty(profile) || profile.Length > 40 ||
            profile.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
            throw new ArgumentException("Profile names require 1–40 ASCII letters, digits, hyphens or underscores.");
        return profile.ToLowerInvariant();
    }

    private static void ValidateStandardProfileArgs(string[] args)
    {
        if (args.Length == 0) return;
        if (args.Length != 1 || !args[0].StartsWith("--profile=", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Usage: AegisBrowser.exe [--profile=NAME]");
        _ = NormalizeProfileSlug(args[0][10..]);
    }
}

public static class WebView2QualificationPolicy
{
    public const string First = "https://aegis-qualification.invalid/one";
    public const string Second = "https://aegis-qualification.invalid/two";
    public static bool IsAllowedNavigation(string? uri) => uri is First or Second;
    public static bool IsAllowedZoom(double factor) => double.IsFinite(factor) && factor is >= 0.5 and <= 3.0;
    public static bool IsAllowedFindText(string? text) => !string.IsNullOrWhiteSpace(text) && text.Length <= 256 && !text.Any(char.IsControl);
    // All capabilities not explicitly implemented by the qualification host are denied.
    public static bool IsCapabilityAllowed(string capability) => false;
    public static void RejectRuntimeOverrides(IEnumerable<string> environmentNames)
    {
        if (environmentNames.Any(n => n.StartsWith("WEBVIEW2_", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("WebView2 environment overrides are not allowed for qualification profiles.");
    }
}
