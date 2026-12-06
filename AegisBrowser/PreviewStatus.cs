namespace AegisBrowser;

internal static class PreviewStatus
{
    internal const string Label = "RELEASE CANDIDATE (UNSIGNED)";
    internal const string Details =
        "Unsigned Windows 11 x64 Release Candidate (portable archive; Authenticode code signing is not configured). " +
        "Standard profiles run on the sandboxed Microsoft Edge WebView2 Evergreen Runtime with isolated per-profile storage (webview2-data). " +
        "Dedicated Worker OffscreenCanvas WebGL and loopback STUN caveats are documented in PRIVACY.md. " +
        "File downloads and OS-level WFP kill-switch containment remain disabled; per-profile proxies run in Standard application proxy — no OS kill switch mode.";
}
