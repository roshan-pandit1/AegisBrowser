namespace AegisBrowser.Core;

public enum WebView2ResourceAction { Allow, ServeDiagnostics, Block }
public enum WebView2PermissionDecision { Deny, Prompt }
public enum WebView2TrackingLevel { Basic, Balanced, Strict }

public sealed record WebView2ResourceDecision(WebView2ResourceAction Action, FilterDecision FilterDecision);
public sealed record WebView2PermissionResult(WebView2PermissionDecision Decision, bool SavesInProfile, string StatusMessage);
public sealed record WebView2PopupResult(bool Allowed, string StatusMessage);
public sealed record WebView2DownloadResult(bool Cancel, bool Handled, string StatusMessage);
public sealed record WebView2PrivacySurfaceSummary(
    string? AdditionalBrowserArguments,
    WebView2TrackingLevel TrackingLevel,
    string CookiePolicyStatus,
    string WebRtcPolicyStatus);

public static class WebView2ParityPolicy
{
    public static bool TrackingPreventionEnabled(PrivacyConfiguration configuration) => configuration.Mode != PrivacyMode.WebCompatibility;

    public static string? BuildBrowserArguments(PrivacyConfiguration configuration, int? developerProxyPort = null)
    {
        var arguments = BuildPrivacySurfaceSummary(configuration).AdditionalBrowserArguments ?? "";
        if (developerProxyPort is int port)
        {
            if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(developerProxyPort));
            arguments += $" --proxy-server=http://127.0.0.1:{port} --proxy-bypass-list=<-loopback> --disable-quic --dns-prefetch-disable --host-resolver-rules=\"MAP * ~NOTFOUND , EXCLUDE 127.0.0.1\"";
            if (!arguments.Contains("--force-webrtc-ip-handling-policy=disable_non_proxied_udp", StringComparison.Ordinal))
                arguments += " --force-webrtc-ip-handling-policy=disable_non_proxied_udp";
        }
        return string.IsNullOrWhiteSpace(arguments) ? null : arguments.Trim();
    }
    private static readonly HashSet<string> SupportedPermissionKinds = new(StringComparer.Ordinal)
    {
        "Camera", "Microphone", "Geolocation", "Notifications", "ClipboardRead"
    };

    public static bool IsDiagnosticsUrl(string? uri)
    {
        if (string.IsNullOrEmpty(uri) || !Uri.TryCreate(uri, UriKind.Absolute, out var parsed)) return false;
        return parsed.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
               parsed.Host.Equals("aegis-diagnostics.invalid", StringComparison.OrdinalIgnoreCase) &&
               parsed.IsDefaultPort &&
               string.IsNullOrEmpty(parsed.UserInfo) &&
               string.IsNullOrEmpty(parsed.Query) &&
               parsed.AbsolutePath is "/" or "";
    }

    public static bool IsAllowedNavigation(string? uri) =>
        IsDiagnosticsUrl(uri) || uri == "about:blank" || (uri is not null && BrowserPolicy.IsWebUrl(uri));

    public static string MapResourceType(string? resourceContextName, bool isMainFrame) => resourceContextName switch
    {
        "Script" => "script",
        "Stylesheet" => "stylesheet",
        "Image" => "image",
        "Font" => "font",
        "Media" => "media",
        "XmlHttpRequest" or "Fetch" => "xmlhttprequest",
        "Document" => isMainFrame ? "other" : "subdocument",
        "Ping" or "CspViolationReport" => "ping",
        "Websocket" => "websocket",
        _ => "other"
    };

    public static WebView2ResourceDecision EvaluateResourceRequest(
        string? requestUri,
        string? method,
        string? topLevelUri,
        string? resourceContextName,
        bool isMainFrame,
        bool disableRemoteFonts,
        Func<NetworkRequest, FilterDecision> evaluateFilter)
    {
        ArgumentNullException.ThrowIfNull(evaluateFilter);
        if (IsDiagnosticsUrl(requestUri))
        {
            if (isMainFrame && string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
                return new(WebView2ResourceAction.ServeDiagnostics, new(false, false, "Internal / non-network resource"));
            return new(WebView2ResourceAction.Block, new(true, true, "Blocked subresource access to local diagnostics"));
        }
        if (requestUri == "about:blank")
            return new(WebView2ResourceAction.Allow, new(false, false, "Internal / non-network resource"));
        if (string.IsNullOrEmpty(requestUri) || !BrowserPolicy.IsWebUrl(requestUri))
            return new(WebView2ResourceAction.Block, new(true, null, "Blocked non-web scheme or embedded credentials"));

        if (disableRemoteFonts && !isMainFrame && string.Equals(resourceContextName, "Font", StringComparison.OrdinalIgnoreCase))
        {
            var thirdParty = SiteClassifier.Default.IsThirdParty(requestUri, topLevelUri);
            return new(WebView2ResourceAction.Block, new(true, thirdParty, "Profile policy: remote web fonts disabled"));
        }

        var networkRequest = new NetworkRequest(requestUri, topLevelUri, MapResourceType(resourceContextName, isMainFrame), isMainFrame);
        var decision = evaluateFilter(networkRequest);
        return new(decision.Blocked ? WebView2ResourceAction.Block : WebView2ResourceAction.Allow, decision);
    }

    public static WebView2PermissionResult EvaluatePermission(string? permissionKindName, string? requestingUri, string? topLevelUri)
    {
        var kindLabel = string.IsNullOrWhiteSpace(permissionKindName) ? "UnknownPermission" : permissionKindName;
        if (!string.IsNullOrEmpty(permissionKindName) &&
            SupportedPermissionKinds.Contains(permissionKindName) &&
            !string.IsNullOrEmpty(requestingUri) &&
            !string.IsNullOrEmpty(topLevelUri) &&
            BrowserPolicy.CanPromptPermission(requestingUri, topLevelUri))
        {
            return new(WebView2PermissionDecision.Prompt, SavesInProfile: false,
                $"Permission decision requested for {BrowserPolicy.DisplayOrigin(requestingUri)}: {kindLabel}");
        }
        var displayOrigin = string.IsNullOrEmpty(requestingUri) ? "unavailable origin" : BrowserPolicy.DisplayOrigin(requestingUri);
        return new(WebView2PermissionDecision.Deny, SavesInProfile: false,
            $"Permission blocked: {kindLabel} ({displayOrigin})");
    }

    public static WebView2PopupResult EvaluatePopup(string? targetUri, bool isUserInitiated, bool isClosing)
    {
        if (!isClosing && isUserInitiated &&
            (string.IsNullOrEmpty(targetUri) || targetUri == "about:blank" || BrowserPolicy.IsWebUrl(targetUri)))
            return new(true, "Opening user-initiated popup window.");
        return new(false, "Popup blocked: a user gesture and a web destination are required.");
    }

    public static WebView2DownloadResult EvaluateDownload() =>
        new(Cancel: true, Handled: true, "Downloads are disabled in this version.");

    public static WebView2PrivacySurfaceSummary BuildPrivacySurfaceSummary(PrivacyConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        configuration = configuration.Effective();
        var flags = new List<string>();
        if (configuration.DisableWebGl) flags.Add("--disable-3d-apis");
        if (configuration.RestrictWebRtcNonProxiedUdp == true)
            flags.Add("--force-webrtc-ip-handling-policy=disable_non_proxied_udp");
        if (configuration.BlockThirdPartyCookies == true)
            flags.Add("--test-third-party-cookie-phaseout");

        var tracking = configuration.Mode == PrivacyMode.Strict || configuration.BlockThirdPartyCookies == true
            ? WebView2TrackingLevel.Strict
            : configuration.Mode == PrivacyMode.Standard
                ? WebView2TrackingLevel.Balanced
                : WebView2TrackingLevel.Basic;

        var cookieStatus = configuration.Mode == PrivacyMode.WebCompatibility ? "WebView2 tracking prevention disabled for WebCompatibility" : configuration.BlockThirdPartyCookies switch
        {
            true => "WebView2 Strict Tracking Prevention + third-party cookie restriction switch requested at startup (SDK readback unavailable)",
            false => "WebView2 runtime default (third-party cookie override cleared)",
            null => "WebView2 runtime default (Tracking Prevention active)"
        };

        var webRtcStatus = configuration.RestrictWebRtcNonProxiedUdp switch
        {
            true => "WebView2 non-proxied WebRTC UDP restriction switch requested at startup (not OS containment)",
            false => "WebView2 runtime default (WebRTC override cleared)",
            null => "WebView2 runtime default (no Aegis override)"
        };

        return new(flags.Count == 0 ? null : string.Join(' ', flags), tracking, cookieStatus, webRtcStatus);
    }
}
