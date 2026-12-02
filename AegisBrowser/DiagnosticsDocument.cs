using System.Text;
using System.Text.Json;
using AegisBrowser.Core;

namespace AegisBrowser;

internal static class DiagnosticsDocument
{
    internal const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'none'; img-src 'none'; frame-src 'none'; object-src 'none'; base-uri 'none'; form-action 'none'";

    private const string LegacyMetadataTag =
        "<script id=\"aegis-engine-metadata\" type=\"application/json\">{\"engine\":\"CefSharp Legacy (Unsandboxed)\",\"rendererSandboxed\":false,\"runtimeVersion\":\"CEF 154.0.340\",\"profile\":\"legacy\",\"userDataIsolation\":\"Legacy CEF profile root\",\"privacyMode\":\"Standard\",\"trackingPrevention\":\"Aegis ABP network filter\",\"viewportLetterboxing\":false,\"webGlRestricted\":false,\"remoteFontsBlocked\":false,\"downloadsPolicy\":\"Denied (DenyDownloads)\",\"proxyBoundary\":\"Fail-closed for required-proxy profiles\"}</script>";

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
        bool remoteFontsBlocked)
    {
        var template = LoadTemplate();
        var metadataJson = JsonSerializer.Serialize(new
        {
            engine = "Microsoft Edge WebView2 (Sandboxed Renderer)",
            rendererSandboxed = true,
            runtimeVersion,
            profile,
            userDataIsolation = "Isolated per-profile folder (" + WebView2ProfilePaths.ProfileSubdirectoryName + ")",
            privacyMode = configuration.Mode.ToString(),
            trackingPrevention = "Aegis ABP network filter + WebView2 " + trackingLevel,
            viewportLetterboxing = letterboxingActive,
            webGlRestricted,
            remoteFontsBlocked,
            downloadsPolicy = "Denied (DownloadStarting canceled)",
            proxyBoundary = "Fail-closed for required-proxy profiles (EnsureRuntimeReady)"
        });
        var replacement = "<script id=\"aegis-engine-metadata\" type=\"application/json\">" + metadataJson + "</script>";
        var html = template.Contains(LegacyMetadataTag, StringComparison.Ordinal)
            ? template.Replace(LegacyMetadataTag, replacement, StringComparison.Ordinal)
            : template;
        return Encoding.UTF8.GetBytes(html);
    }
}
