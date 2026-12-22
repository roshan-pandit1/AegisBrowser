using System.Net;
using System.Net.Sockets;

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

    public static readonly string[] ProxiedDnsContainmentDisabledFeatures =
    [
        "AsyncDns",
        "DnsOverHttps",
        "UseDnsHttpsSvcb"
    ];

    public static string? BuildBrowserArguments(
        PrivacyConfiguration configuration,
        int? developerProxyPort = null,
        IEnumerable<string>? additionalDisabledFeatures = null)
    {
        var arguments = BuildPrivacySurfaceSummary(configuration).AdditionalBrowserArguments ?? "";
        var disabledFeatures = new List<string>();
        if (developerProxyPort is int port)
        {
            if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(developerProxyPort));
            arguments += $" --proxy-server=http://127.0.0.1:{port} --proxy-bypass-list=<-loopback> --disable-quic --dns-prefetch-disable --host-resolver-rules=\"MAP * ~NOTFOUND , EXCLUDE 127.0.0.1\"";
            if (!arguments.Contains("--force-webrtc-ip-handling-policy=disable_non_proxied_udp", StringComparison.Ordinal))
                arguments += " --force-webrtc-ip-handling-policy=disable_non_proxied_udp";
            if (!arguments.Contains("--enforce-webrtc-ip-permission-check", StringComparison.Ordinal))
                arguments += " --enforce-webrtc-ip-permission-check";
            disabledFeatures.AddRange(ProxiedDnsContainmentDisabledFeatures);
        }
        if (additionalDisabledFeatures is not null)
            disabledFeatures.AddRange(additionalDisabledFeatures);

        return ConsolidateDisableFeatures(arguments, disabledFeatures);
    }

    public static string? ConsolidateDisableFeatures(string? arguments, params IEnumerable<string> additionalFeatures) =>
        ConsolidateFeatureSwitch(arguments, "--disable-features=", additionalFeatures);

    public static string? ConsolidateDisableBlinkFeatures(string? arguments, params IEnumerable<string> additionalFeatures) =>
        ConsolidateFeatureSwitch(arguments, "--disable-blink-features=", additionalFeatures);

    private static string? ConsolidateFeatureSwitch(string? arguments, string switchPrefix, IEnumerable<string>? additionalFeatures)
    {
        var tokens = SplitCommandLineTokens(arguments);
        var keptTokens = new List<string>(tokens.Count + 1);
        var features = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var token in tokens)
        {
            if (token.StartsWith(switchPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var rawCsv = token[switchPrefix.Length..].Trim().Trim('"');
                foreach (var item in rawCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (seen.Add(item))
                        features.Add(item);
                }
            }
            else
            {
                keptTokens.Add(token);
            }
        }

        if (additionalFeatures is not null)
        {
            foreach (var rawFeature in additionalFeatures)
            {
                if (string.IsNullOrWhiteSpace(rawFeature)) continue;
                foreach (var item in rawFeature.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (seen.Add(item))
                        features.Add(item);
                }
            }
        }

        if (features.Count > 0)
            keptTokens.Add(switchPrefix + string.Join(",", features));

        return keptTokens.Count == 0 ? null : string.Join(" ", keptTokens);
    }

    private static List<string> SplitCommandLineTokens(string? arguments)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(arguments))
            return result;

        var start = -1;
        var inQuotes = false;
        for (var i = 0; i < arguments.Length; i++)
        {
            var c = arguments[i];
            if (c == '"')
            {
                if (start < 0) start = i;
                inQuotes = !inQuotes;
            }
            else if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (start >= 0)
                {
                    result.Add(arguments[start..i]);
                    start = -1;
                }
            }
            else if (start < 0)
            {
                start = i;
            }
        }
        if (start >= 0)
            result.Add(arguments[start..]);

        return result;
    }

    public static bool IsPrivateOrLoopbackHost(string? rawHost)
    {
        if (string.IsNullOrWhiteSpace(rawHost))
            return false;

        var host = rawHost.Trim().Trim('[', ']').TrimEnd('.');
        if (host.Length == 0)
            return false;

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
            return true;

        var zoneIdx = host.IndexOf('%');
        if (zoneIdx > 0)
            host = host[..zoneIdx];

        if (IPAddress.TryParse(host, out var ip))
            return IsPrivateOrLoopbackAddress(ip);

        if (Uri.TryCreate("http://" + host + "/", UriKind.Absolute, out var canonicalUri) &&
            !string.IsNullOrEmpty(canonicalUri.DnsSafeHost) &&
            !string.Equals(canonicalUri.DnsSafeHost, host, StringComparison.OrdinalIgnoreCase) &&
            IPAddress.TryParse(canonicalUri.DnsSafeHost, out var canonicalIp))
        {
            return IsPrivateOrLoopbackAddress(canonicalIp);
        }

        return false;
    }

    public static bool IsPrivateOrLoopbackAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var ip = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 127 ||                                  // 127.0.0.0/8 loopback
                   b[0] == 10 ||                                   // 10.0.0.0/8 private
                   (b[0] == 172 && b[1] is >= 16 and <= 31) ||     // 172.16.0.0/12 private
                   (b[0] == 192 && b[1] == 168) ||                 // 192.168.0.0/16 private
                   (b[0] == 169 && b[1] == 254) ||                 // 169.254.0.0/16 link-local
                   b[0] == 0;                                      // 0.0.0.0/8 local "this host"
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.IPv6Any))
                return true;
            var b = ip.GetAddressBytes();
            return (b[0] & 0xFE) == 0xFC ||                        // fc00::/7 Unique Local
                   (b[0] == 0xFE && (b[1] & 0xC0) == 0x80);        // fe80::/10 Link-Local
        }

        return false;
    }

    public static bool IsPublicWebOrigin(string? uriString)
    {
        if (string.IsNullOrWhiteSpace(uriString) ||
            IsDiagnosticsUrl(uriString) ||
            uriString.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!Uri.TryCreate(uriString, UriKind.Absolute, out var uri))
            return false;

        if (!uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
            return false;

        if (string.IsNullOrEmpty(uri.DnsSafeHost))
            return false;

        return !IsPrivateOrLoopbackHost(uri.DnsSafeHost);
    }

    public static bool IsCrossOriginPrivateNetworkRequest(
        string? requestUri,
        string? topLevelUri,
        string? initiatorUri = null)
    {
        if (string.IsNullOrWhiteSpace(requestUri) || IsDiagnosticsUrl(requestUri))
            return false;

        if (!Uri.TryCreate(requestUri, UriKind.Absolute, out var targetUri) ||
            string.IsNullOrEmpty(targetUri.DnsSafeHost))
            return false;

        if (!targetUri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
            !targetUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
            !targetUri.Scheme.Equals("ws", StringComparison.OrdinalIgnoreCase) &&
            !targetUri.Scheme.Equals("wss", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!IsPrivateOrLoopbackHost(targetUri.DnsSafeHost))
            return false;

        return IsPublicWebOrigin(initiatorUri) || IsPublicWebOrigin(topLevelUri);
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

    public static bool IsAllowedSubframeNavigation(string? uri) =>
        IsAllowedNavigation(uri) || string.Equals(uri, "about:srcdoc", StringComparison.OrdinalIgnoreCase);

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
        Func<NetworkRequest, FilterDecision> evaluateFilter,
        string? initiatorUri = null)
    {
        ArgumentNullException.ThrowIfNull(evaluateFilter);
        if (IsDiagnosticsUrl(requestUri))
        {
            if (isMainFrame && string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
                return new(WebView2ResourceAction.ServeDiagnostics, new(false, false, "Internal / non-network resource"));
            return new(WebView2ResourceAction.Block, new(true, true, "Blocked subresource access to local diagnostics"));
        }
        if (requestUri == "about:blank" || string.Equals(requestUri, "about:srcdoc", StringComparison.OrdinalIgnoreCase))
            return new(WebView2ResourceAction.Allow, new(false, false, "Internal / non-network resource"));
        if (string.IsNullOrEmpty(requestUri) || !BrowserPolicy.IsWebUrl(requestUri))
            return new(WebView2ResourceAction.Block, new(true, null, "Blocked non-web scheme or embedded credentials"));

        if (IsCrossOriginPrivateNetworkRequest(requestUri, isMainFrame ? null : topLevelUri, initiatorUri))
            return new(WebView2ResourceAction.Block, new(true, true, "Blocked cross-origin private or loopback network access from public page"));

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
