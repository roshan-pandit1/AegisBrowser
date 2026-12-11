namespace AegisBrowser.Core;

public enum PrivacyMode { Standard, Strict, Custom, WebCompatibility }

public sealed record PrivacyConfiguration
{
    public PrivacyConfiguration Effective() => Mode == PrivacyMode.WebCompatibility
        ? this with { DisableWebGl = false, DisableRemoteFonts = false, LetterboxWebContent = false, BlockThirdPartyCookies = false }
        : this;
    public PrivacyMode Mode { get; init; } = PrivacyMode.Standard;
    public bool UseListsInCustom { get; init; }
    // Opt-in: apply third-party-qualified network rules when the top-level
    // site cannot be determined. Classification itself remains unknown.
    public bool ApplyThirdPartyRulesWhenSiteUnknown { get; init; }
    // Null preserves the existing Chromium preference for older profiles.
    // False explicitly restores Chromium's default after an opt-in is removed.
    public bool? BlockThirdPartyCookies { get; init; }
    // Null preserves an existing Chromium preference; false resets it to its default.
    public bool? RestrictWebRtcNonProxiedUdp { get; init; }
    // Opt-in Tor-inspired viewport bucketing; takes effect on next profile launch.
    // This does not alter screen metrics, browser API values or network identity.
    public bool LetterboxWebContent { get; init; }
    // Optional browser-native restrictions for individual fingerprint surfaces.
    // Both are off by default; enabling either requires restarting the profile.
    public bool DisableWebGl { get; init; }
    public bool DisableRemoteFonts { get; init; }
    public string FilterList { get; init; } = StarterList;
    public string UserRules { get; init; } = "";
    public string[] BlockedDomains { get; init; } = [];
    public string[] AllowedDomains { get; init; } = [];
    public string[] SiteExceptions { get; init; } = [];

    // Deliberately small, authored starter list. Not advertised as all of EasyPrivacy.
    public const string StarterList = "! Aegis starter tracking list v1\n"
        + "||google-analytics.com^$third-party\n||analytics.google.com^$third-party\n"
        + "||doubleclick.net^$third-party\n||scorecardresearch.com^$third-party\n"
        + "||quantserve.com^$third-party\n||hotjar.com^$third-party\n";
}
