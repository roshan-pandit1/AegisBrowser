using System.Text;
using System.Text.Json;
using AegisBrowser.Core;

namespace AegisBrowser;

internal static class DiagnosticsDocument
{
    internal const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'none'; img-src 'none'; frame-src 'none'; object-src 'none'; base-uri 'none'; form-action 'none'";

    private const string DefaultMetadataTag =
        "<script id=\"aegis-engine-metadata\" type=\"application/json\">{\"engine\":\"Microsoft Edge WebView2 (Sandboxed Renderer)\",\"rendererSandboxed\":true,\"runtimeVersion\":\"Evergreen\",\"profile\":\"default\",\"userDataIsolation\":\"Isolated per-profile folder (webview2-data)\",\"privacyMode\":\"Standard\",\"trackingPrevention\":\"Aegis ABP network filter + WebView2 Balanced\",\"viewportLetterboxing\":false,\"webGlRestricted\":false,\"remoteFontsBlocked\":false,\"downloadsPolicy\":\"Denied (DownloadStarting canceled)\",\"proxyBoundary\":\"Fail-closed for required-proxy profiles (EnsureRuntimeReady)\"}</script>";

    internal static string LoadTemplate()
    {
        using var stream = typeof(DiagnosticsDocument).Assembly.GetManifestResourceStream("AegisBrowser.diagnostics.html")
            ?? throw new InvalidOperationException("Diagnostics resource missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    internal static byte[] RenderWebView2Utf8(
        string profile,
        string runtimeVersion,
        PrivacyConfiguration configuration,
        WebView2TrackingLevel trackingLevel,
        bool letterboxingActive,
        bool webGlRestricted,
        bool remoteFontsBlocked,
        string proxyMode = "Browser defaults",
        string? proxyBoundary = null)
    {
        var template = LoadTemplate();
        var effectiveBoundary = proxyBoundary ?? (string.Equals(proxyMode, "Browser defaults", StringComparison.Ordinal)
            ? "Per-profile local loopback gateway pass-through (no OS kill switch; real-time proxy switching ready)"
            : "Per-profile local loopback gateway (fail-closed 502 on upstream failure; no OS kill switch)");
        var metadataJson = JsonSerializer.Serialize(new
        {
            engine = "Microsoft Edge WebView2 (Sandboxed Renderer)",
            rendererSandboxed = true,
            runtimeVersion,
            profile,
            userDataIsolation = "Isolated per-profile folder (" + WebView2ProfilePaths.ProfileSubdirectoryName + ")",
            privacyMode = configuration.Mode.ToString(),
            preset = configuration.Mode.ToString(),
            proxyMode,
            trackingPrevention = configuration.Mode == PrivacyMode.WebCompatibility ? "Disabled at startup" : "Aegis ABP network filter + WebView2 " + trackingLevel,
            viewportLetterboxing = letterboxingActive,
            webGlRestricted,
            remoteFontsBlocked,
            downloadsPolicy = "Denied (DownloadStarting canceled)",
            proxyBoundary = effectiveBoundary
        });
        var replacement = "<script id=\"aegis-engine-metadata\" type=\"application/json\">" + metadataJson + "</script>";
        var html = template.Contains(DefaultMetadataTag, StringComparison.Ordinal)
            ? template.Replace(DefaultMetadataTag, replacement, StringComparison.Ordinal)
            : template;
        return Encoding.UTF8.GetBytes(html);
    }
}
