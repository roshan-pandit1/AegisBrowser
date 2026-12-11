namespace AegisBrowser.Core;

// These describe available experimental building blocks, not production
// support, complete routing coverage, or permission to start a profile.
[Flags]
public enum ExperimentalProxyCapability
{
    None = 0,
    HttpPreferenceConstruction = 1,
    UnauthenticatedSocks5PreferenceConstruction = 2,
    SingleAttemptHttpBasicFixtureHandler = 4
}

public enum ExperimentalProxyEvidence { NotEstablished }

public readonly record struct ExperimentalProxyEngineCapabilities(
    ExperimentalProxyCapability BuildingBlocks, ExperimentalProxyEvidence Evidence,
    bool ProtectedBrowsingAuthorized);

public static class ExperimentalProxyCapabilities
{
    public static ExperimentalProxyEngineCapabilities ForEngine(BrowserEngine engine) => engine switch
    {
        BrowserEngine.WebView2 or BrowserEngine.WebView2Qualification or BrowserEngine.WebView2MainExperimental =>
            new(ExperimentalProxyCapability.None, ExperimentalProxyEvidence.NotEstablished, false),
        _ => throw new ArgumentOutOfRangeException(nameof(engine))
    };
}
