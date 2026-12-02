namespace AegisBrowser.Core;

public enum BrowserEngine { WebView2, CefSharp, WebView2Qualification, WebView2MainExperimental }
public sealed record BrowserLaunch(BrowserEngine Engine, Guid QualificationProfile, string[] CefArguments,
    WebView2Scenario? Scenario = null, bool StorageQualification = false, bool StorageInPrivate = false);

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
    // Unsandboxed CefSharp requires explicit --engine=cef-legacy for legacy test harnesses.
    // Qualification profiles remain isolated from application profiles.
    public static BrowserLaunch Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!args.Any(a => a.StartsWith("--engine=", StringComparison.OrdinalIgnoreCase)))
        {
            if (args.Length == 1 && args[0].Equals("--profiles", StringComparison.OrdinalIgnoreCase))
                return new(BrowserEngine.WebView2, Guid.Empty, args);
            ValidateStandardProfileArgs(args);
            return new(BrowserEngine.WebView2, Guid.Empty, args);
        }
        if (args[0].Equals("--engine=cef-legacy", StringComparison.OrdinalIgnoreCase))
        {
            var remaining = args[1..];
            if (remaining.Any(a => a.StartsWith("--engine=", StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Only one --engine option may be specified.");
            ValidateStandardProfileArgs(remaining);
            return new(BrowserEngine.CefSharp, Guid.Empty, remaining);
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
