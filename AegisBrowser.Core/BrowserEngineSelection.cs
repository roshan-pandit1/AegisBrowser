namespace AegisBrowser.Core;

public enum BrowserEngine { CefSharp, WebView2Qualification, WebView2MainExperimental }
public sealed record BrowserLaunch(BrowserEngine Engine, Guid QualificationProfile, string[] CefArguments,
    WebView2Scenario? Scenario = null, bool StorageQualification = false, bool StorageInPrivate = false);

public static class BrowserEngineSelection
{
    // Qualification profiles are separate from application profiles. Combining
    // these arguments with --profile (including a protected profile) is refused.
    public static BrowserLaunch Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!args.Any(a => a.StartsWith("--engine=", StringComparison.OrdinalIgnoreCase)))
            return new(BrowserEngine.CefSharp, Guid.Empty, args);
        if (args.Length < 2 || args.Length > 5 ||
            !(args[0].Equals("--engine=webview2", StringComparison.OrdinalIgnoreCase) ||
              args[0].Equals("--engine=webview2-main", StringComparison.OrdinalIgnoreCase)) ||
            !args[1].StartsWith("--qualification-profile=", StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParseExact(args[1][24..], "D", out var id) || id == Guid.Empty)
            throw new ArgumentException("WebView2 requires an experimental engine and --qualification-profile=<GUID>; existing profiles are not supported.");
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
