namespace AegisBrowser.Core;

public enum BrowserEngine { CefSharp, WebView2Qualification }
public sealed record BrowserLaunch(BrowserEngine Engine, Guid QualificationProfile, string[] CefArguments);

public static class BrowserEngineSelection
{
    // Qualification profiles are separate from application profiles. Combining
    // these arguments with --profile (including a protected profile) is refused.
    public static BrowserLaunch Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!args.Any(a => a.StartsWith("--engine=", StringComparison.OrdinalIgnoreCase)))
            return new(BrowserEngine.CefSharp, Guid.Empty, args);
        if (args.Length != 2 || !args[0].Equals("--engine=webview2", StringComparison.OrdinalIgnoreCase) ||
            !args[1].StartsWith("--qualification-profile=", StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParseExact(args[1][24..], "D", out var id) || id == Guid.Empty)
            throw new ArgumentException("WebView2 requires --engine=webview2 --qualification-profile=<GUID>; existing profiles are not supported.");
        return new(BrowserEngine.WebView2Qualification, id, []);
    }
}

public static class WebView2QualificationPolicy
{
    public const string First = "https://aegis-qualification.invalid/one";
    public const string Second = "https://aegis-qualification.invalid/two";
    public static bool IsAllowedNavigation(string? uri) => uri is First or Second;
    // All capabilities not explicitly implemented by the qualification host are denied.
    public static bool IsCapabilityAllowed(string capability) => false;
    public static void RejectRuntimeOverrides(IEnumerable<string> environmentNames)
    {
        if (environmentNames.Any(n => n.StartsWith("WEBVIEW2_", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("WebView2 environment overrides are not allowed for qualification profiles.");
    }
}
