using System.Text;
using AegisBrowser;
using AegisBrowser.Core;

var checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException("FAIL: " + name);
    checks++;
}
void RejectArgs(string[] args, string name)
{
    try { _ = BrowserEngineSelection.Parse(args); throw new InvalidOperationException("Accepted invalid args: " + name); }
    catch (ArgumentException) { checks++; }
}

// 1. Default WebView2 engine selection & legacy opt-in rules
var defaultLaunch = BrowserEngineSelection.Parse([]);
Check(defaultLaunch.Engine == BrowserEngine.WebView2 && defaultLaunch.CefArguments.Length == 0, "default launch uses WebView2");

var namedLaunch = BrowserEngineSelection.Parse(["--profile=Personal"]);
Check(namedLaunch.Engine == BrowserEngine.WebView2 && namedLaunch.CefArguments.SequenceEqual(["--profile=Personal"]), "named profile uses WebView2");

var managerLaunch = BrowserEngineSelection.Parse(["--profiles"]);
Check(managerLaunch.Engine == BrowserEngine.WebView2 && managerLaunch.CefArguments.SequenceEqual(["--profiles"]), "profile manager arg preserved");

var legacyDefault = BrowserEngineSelection.Parse(["--engine=cef-legacy"]);
Check(legacyDefault.Engine == BrowserEngine.CefSharp && legacyDefault.CefArguments.Length == 0, "explicit cef-legacy default profile");

var legacyNamed = BrowserEngineSelection.Parse(["--engine=cef-legacy", "--profile=Personal"]);
Check(legacyNamed.Engine == BrowserEngine.CefSharp && legacyNamed.CefArguments.SequenceEqual(["--profile=Personal"]), "explicit cef-legacy named profile");

RejectArgs(["--engine=cefsharp"], "unrecognized cefsharp flag rejected");
RejectArgs(["--engine=cef-legacy", "--engine=cef-legacy"], "duplicate engine flag rejected");
RejectArgs(["--engine=cef-legacy", "--no-sandbox"], "unsafe flag under cef-legacy rejected");
RejectArgs(["--no-sandbox"], "unsafe flag under default WebView2 rejected");
RejectArgs(["--profile=Personal", "--disable-web-security"], "extra chromium flag rejected");
RejectArgs(["--profile=../escape"], "path traversal profile rejected");
RejectArgs(["--engine=webview2", "--profile=Personal"], "qualification engine mixed with named profile rejected");

var proxyCaps = ExperimentalProxyCapabilities.ForEngine(BrowserEngine.WebView2);
Check(!proxyCaps.ProtectedBrowsingAuthorized && proxyCaps.Evidence == ExperimentalProxyEvidence.NotEstablished,
    "Release B protected proxy remains fail-closed on WebView2");

// Evergreen runtime availability evaluation
var validRuntime = WebView2RuntimeAvailability.Evaluate("158.0.4370.45");
Check(validRuntime.IsAvailable && validRuntime.Version == "158.0.4370.45", "valid Evergreen version accepted");
var missingRuntime = WebView2RuntimeAvailability.Evaluate(null, new FileNotFoundException("Runtime missing"));
Check(!missingRuntime.IsAvailable && missingRuntime.UserMessage.Contains("WebView2 Evergreen Runtime", StringComparison.Ordinal),
    "missing Evergreen runtime yields actionable guidance");
var emptyRuntime = WebView2RuntimeAvailability.Evaluate("   ");
Check(!emptyRuntime.IsAvailable, "whitespace runtime version rejected");
var controlCharRuntime = WebView2RuntimeAvailability.Evaluate("158.0\nbad");
Check(!controlCharRuntime.IsAvailable, "control characters in runtime version rejected");

// 2. Per-profile UserDataFolder isolation
var tempRoot = Path.Combine(Path.GetTempPath(), "aegis-release-a-parity-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tempRoot);
try
{
    var personalFolder = WebView2ProfilePaths.UserDataFolderForProfile(tempRoot, "Personal");
    var personalUpper = WebView2ProfilePaths.UserDataFolderForProfile(tempRoot, "PERSONAL");
    var researchFolder = WebView2ProfilePaths.UserDataFolderForProfile(tempRoot, "Research");
    var personalProfileRoot = BrowserPolicy.ProfilePath(tempRoot, "Personal");
    var legacyCefCache = Path.Combine(personalProfileRoot, "Cache");

    Check(string.Equals(personalFolder, personalUpper, StringComparison.OrdinalIgnoreCase), "case-insensitive profile normalization");
    Check(!string.Equals(personalFolder, researchFolder, StringComparison.OrdinalIgnoreCase), "distinct profiles get distinct WebView2 folders");
    Check(!string.Equals(personalFolder, personalProfileRoot, StringComparison.OrdinalIgnoreCase), "WebView2 folder isolated from legacy CEF root");
    WebView2ProfilePaths.RequireDistinct([personalFolder, researchFolder, legacyCefCache]);
    Check(true, "WebView2 folders and legacy CEF cache are mutually non-overlapping");

    using var leasePersonal = new ProfileLease(personalProfileRoot);
    using var leaseResearch = new ProfileLease(BrowserPolicy.ProfilePath(tempRoot, "Research"));
    var prepared = WebView2StandardProfile.PrepareUserDataFolder(tempRoot, "Personal", leasePersonal);
    Check(Directory.Exists(prepared) && string.Equals(prepared, personalFolder, StringComparison.OrdinalIgnoreCase),
        "PrepareUserDataFolder creates isolated webview2-data directory under held lease");

    try { _ = WebView2StandardProfile.PrepareUserDataFolder(tempRoot, "Personal", leaseResearch); Check(false, "wrong lease accepted"); }
    catch (IOException) { Check(true, "wrong profile lease rejected"); }

    leasePersonal.Dispose();
    try { _ = WebView2StandardProfile.PrepareUserDataFolder(tempRoot, "Personal", leasePersonal); Check(false, "disposed lease accepted"); }
    catch (IOException) { Check(true, "disposed profile lease rejected"); }

    var fileConflictRoot = BrowserPolicy.ProfilePath(tempRoot, "Conflict");
    using var leaseConflict = new ProfileLease(fileConflictRoot);
    File.WriteAllText(Path.Combine(fileConflictRoot, WebView2ProfilePaths.ProfileSubdirectoryName), "occupied");
    try { _ = WebView2StandardProfile.PrepareUserDataFolder(tempRoot, "Conflict", leaseConflict); Check(false, "file conflict accepted"); }
    catch (IOException) { Check(true, "file occupying webview2-data rejected"); }
}
finally
{
    if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
}

// 3. Navigation & Request Filter Evaluation
Check(WebView2ParityPolicy.IsAllowedNavigation("https://example.com/path?q=1"), "HTTPS navigation allowed");
Check(WebView2ParityPolicy.IsAllowedNavigation("http://localhost:8080/"), "loopback HTTP allowed");
Check(WebView2ParityPolicy.IsAllowedNavigation(BrowserPolicy.DiagnosticsUrl), "diagnostics navigation allowed");
Check(WebView2ParityPolicy.IsAllowedNavigation("about:blank"), "about:blank allowed");
foreach (var blockedNav in new[] { "", "javascript:alert(1)", "file:///C:/Windows/win.ini", "data:text/html,x", "edge://settings", "https://user:pass@example.com/" })
    Check(!WebView2ParityPolicy.IsAllowedNavigation(blockedNav), "blocked navigation: " + blockedNav);

var session = new PrivacySession(new PrivacyConfiguration
{
    Mode = PrivacyMode.Standard,
    BlockedDomains = ["blocked.tracker.test"],
    AllowedDomains = ["cdn.allowed.test"],
    SiteExceptions = ["trusted.partner.test"],
    UserRules = "||ads.network.test^$third-party\n"
});

var diagMain = WebView2ParityPolicy.EvaluateResourceRequest(
    BrowserPolicy.DiagnosticsUrl, "GET", BrowserPolicy.DiagnosticsUrl, "Document", isMainFrame: true, disableRemoteFonts: false, session.Evaluate);
Check(diagMain.Action == WebView2ResourceAction.ServeDiagnostics, "main-frame GET diagnostics served locally");

var diagIframe = WebView2ParityPolicy.EvaluateResourceRequest(
    BrowserPolicy.DiagnosticsUrl, "GET", "https://example.com/", "Document", isMainFrame: false, disableRemoteFonts: false, session.Evaluate);
Check(diagIframe.Action == WebView2ResourceAction.Block, "cross-frame diagnostics embed blocked");

var blockedDomain = WebView2ParityPolicy.EvaluateResourceRequest(
    "https://sub.blocked.tracker.test/collect.js", "GET", "https://news.example/", "Script", isMainFrame: false, disableRemoteFonts: false, session.Evaluate);
Check(blockedDomain.Action == WebView2ResourceAction.Block, "blocked domain subresource blocked");

var blockedRule = WebView2ParityPolicy.EvaluateResourceRequest(
    "https://ads.network.test/banner.png", "GET", "https://news.example/", "Image", isMainFrame: false, disableRemoteFonts: false, session.Evaluate);
Check(blockedRule.Action == WebView2ResourceAction.Block, "ABP third-party rule blocked");

var allowedException = WebView2ParityPolicy.EvaluateResourceRequest(
    "https://ads.network.test/banner.png", "GET", "https://trusted.partner.test/home", "Image", isMainFrame: false, disableRemoteFonts: false, session.Evaluate);
Check(allowedException.Action == WebView2ResourceAction.Allow, "site exception overrides third-party block");

var fontBlocked = WebView2ParityPolicy.EvaluateResourceRequest(
    "https://cdn.allowed.test/font.woff2", "GET", "https://news.example/", "Font", isMainFrame: false, disableRemoteFonts: true, session.Evaluate);
Check(fontBlocked.Action == WebView2ResourceAction.Block, "remote font blocked when DisableRemoteFonts is enabled");

var fontAllowedWhenOff = WebView2ParityPolicy.EvaluateResourceRequest(
    "https://cdn.allowed.test/font.woff2", "GET", "https://news.example/", "Font", isMainFrame: false, disableRemoteFonts: false, session.Evaluate);
Check(fontAllowedWhenOff.Action == WebView2ResourceAction.Allow, "remote font allowed when DisableRemoteFonts is disabled");

var strictSession = new PrivacySession(new PrivacyConfiguration { Mode = PrivacyMode.Strict });
var strictThirdParty = WebView2ParityPolicy.EvaluateResourceRequest(
    "https://other.example/widget.js", "GET", "https://first.example/", "Script", isMainFrame: false, disableRemoteFonts: false, strictSession.Evaluate);
var strictFirstParty = WebView2ParityPolicy.EvaluateResourceRequest(
    "https://sub.first.example/app.js", "GET", "https://first.example/", "Script", isMainFrame: false, disableRemoteFonts: false, strictSession.Evaluate);
var strictTopNav = WebView2ParityPolicy.EvaluateResourceRequest(
    "https://other.example/", "GET", "https://first.example/", "Document", isMainFrame: true, disableRemoteFonts: false, strictSession.Evaluate);
Check(strictThirdParty.Action == WebView2ResourceAction.Block &&
      strictFirstParty.Action == WebView2ResourceAction.Allow &&
      strictTopNav.Action == WebView2ResourceAction.Allow,
      "Strict mode blocks third-party subresources while preserving first-party and top-level navigation");
Check(session.Snapshot().Blocked >= 2 && session.Snapshot().Allowed >= 2, "PrivacySession inspector records WebView2 evaluations");

// 4. Origin Permission Policy
foreach (var kind in new[] { "Camera", "Microphone", "Geolocation", "Notifications", "ClipboardRead" })
{
    var sameHttps = WebView2ParityPolicy.EvaluatePermission(kind, "https://meet.example:443/room", "https://meet.example/lobby");
    Check(sameHttps.Decision == WebView2PermissionDecision.Prompt && !sameHttps.SavesInProfile, "same secure origin prompts for " + kind);
}
var loopbackPerm = WebView2ParityPolicy.EvaluatePermission("Camera", "http://127.0.0.1:8080/app", "http://127.0.0.1:8080/");
Check(loopbackPerm.Decision == WebView2PermissionDecision.Prompt && !loopbackPerm.SavesInProfile, "loopback HTTP origin prompts");

foreach (var denied in new (string Kind, string Req, string Top)[]
{
    ("Camera", "https://embed.evil.example/", "https://meet.example/"),
    ("Camera", "http://insecure.example/", "http://insecure.example/"),
    ("Camera", "https://meet.example:8443/", "https://meet.example/"),
    ("Geolocation", BrowserPolicy.DiagnosticsUrl, BrowserPolicy.DiagnosticsUrl),
    ("MultipleAutomaticDownloads", "https://meet.example/", "https://meet.example/"),
    ("FileReadWrite", "https://meet.example/", "https://meet.example/"),
    ("WindowManagement", "https://meet.example/", "https://meet.example/"),
    ("LocalFonts", "https://meet.example/", "https://meet.example/"),
    ("OtherPermission", "https://meet.example/", "https://meet.example/")
})
{
    var res = WebView2ParityPolicy.EvaluatePermission(denied.Kind, denied.Req, denied.Top);
    Check(res.Decision == WebView2PermissionDecision.Deny && !res.SavesInProfile,
        $"denied permission {denied.Kind} for {denied.Req}");
}

// 5. User-Gesture OAuth Popup & Download Boundary + Diagnostics Document
Check(WebView2ParityPolicy.EvaluatePopup("https://idp.example/oauth/authorize", isUserInitiated: true, isClosing: false).Allowed,
    "user-initiated HTTPS OAuth popup allowed");
Check(WebView2ParityPolicy.EvaluatePopup("about:blank", isUserInitiated: true, isClosing: false).Allowed,
    "user-initiated blank popup allowed for OAuth postMessage/redirect");
Check(WebView2ParityPolicy.EvaluatePopup("", isUserInitiated: true, isClosing: false).Allowed,
    "user-initiated empty-target window.open allowed");
Check(!WebView2ParityPolicy.EvaluatePopup("https://idp.example/oauth", isUserInitiated: false, isClosing: false).Allowed,
    "unsolicited popup blocked");
Check(!WebView2ParityPolicy.EvaluatePopup("https://idp.example/oauth", isUserInitiated: true, isClosing: true).Allowed,
    "popup blocked while closing");
Check(!WebView2ParityPolicy.EvaluatePopup("javascript:alert(1)", isUserInitiated: true, isClosing: false).Allowed,
    "javascript popup blocked");
Check(!WebView2ParityPolicy.EvaluatePopup("https://user:pass@idp.example/", isUserInitiated: true, isClosing: false).Allowed,
    "credentialed popup blocked");

var downloadDecision = WebView2ParityPolicy.EvaluateDownload();
Check(downloadDecision.Cancel && downloadDecision.Handled, "downloads remain strictly canceled and handled");

var surfaceSummary = WebView2ParityPolicy.BuildPrivacySurfaceSummary(new PrivacyConfiguration
{
    Mode = PrivacyMode.Strict,
    BlockThirdPartyCookies = true,
    RestrictWebRtcNonProxiedUdp = true,
    DisableWebGl = true
});
Check(surfaceSummary.TrackingLevel == WebView2TrackingLevel.Strict &&
      surfaceSummary.AdditionalBrowserArguments is not null &&
      surfaceSummary.AdditionalBrowserArguments.Contains("--disable-3d-apis", StringComparison.Ordinal) &&
      surfaceSummary.AdditionalBrowserArguments.Contains("--force-webrtc-ip-handling-policy=disable_non_proxied_udp", StringComparison.Ordinal),
      "privacy surface summary maps strict tracking and Chromium surface flags");

var diagHtml = Encoding.UTF8.GetString(DiagnosticsDocument.RenderWebView2Utf8(
    "personal", "158.0.4370.45", new PrivacyConfiguration { Mode = PrivacyMode.Strict },
    WebView2TrackingLevel.Strict, letterboxingActive: true, webGlRestricted: true, remoteFontsBlocked: true));
Check(diagHtml.Contains("Microsoft Edge WebView2 (Sandboxed Renderer)", StringComparison.Ordinal) &&
      diagHtml.Contains("\"rendererSandboxed\":true", StringComparison.Ordinal) &&
      diagHtml.Contains("158.0.4370.45", StringComparison.Ordinal) &&
      diagHtml.Contains("webview2-data", StringComparison.Ordinal) &&
      diagHtml.Contains("default-src 'none'", StringComparison.Ordinal),
      "diagnostics HTML reports sandboxed WebView2 engine and isolated profile state under strict CSP");

// 6. WebView2 SDK redistribution notice integrity check
var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
var licensePath = Path.Combine(repoRoot, "third-party-licenses", "WEBVIEW2-SDK-LICENSE.txt");
var noticePath = Path.Combine(repoRoot, "third-party-licenses", "WEBVIEW2-SDK-THIRD-PARTY-NOTICES.txt");
var readmePath = Path.Combine(repoRoot, "third-party-licenses", "README.md");
Check(File.Exists(licensePath) &&
      Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(licensePath))) ==
      "0AF8F1B807512AAE39C2AC1AA4D0CAE65CABECB6FD554B8439A5162A0D6ECA55",
      "WEBVIEW2-SDK-LICENSE.txt matches exact Microsoft.Web.WebView2 1.0.4370.26 SHA-256");
Check(File.Exists(noticePath) &&
      Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(noticePath))) ==
      "106423785C5B7EBA0A8E61D1837F2132E9C828E20AD530F565D981C1DF60DD90",
      "WEBVIEW2-SDK-THIRD-PARTY-NOTICES.txt matches exact Microsoft.Web.WebView2 1.0.4370.26 SHA-256");
var readmeText = File.ReadAllText(readmePath, Encoding.UTF8);
Check(readmeText.Contains("https://thirdpartysource.microsoft.com", StringComparison.Ordinal) &&
      readmeText.Contains("Evergreen Runtime", StringComparison.Ordinal) &&
      readmeText.Contains("endorse", StringComparison.OrdinalIgnoreCase),
      "third-party-licenses/README.md documents WebView2 SDK, Evergreen Runtime, thirdpartysource URL, and non-endorsement");

// 7. Regression check: WebView2PopupWindow shows owner HWND before EnsureCoreWebView2Async and defers WindowCloseRequested
var standardTabSource = File.ReadAllText(Path.Combine(repoRoot, "AegisBrowser", "WebView2StandardTab.cs"), Encoding.UTF8);
var showIdx = standardTabSource.IndexOf("popup.Show(ownerForm);", StringComparison.Ordinal);
var initIdx = standardTabSource.IndexOf("await popup.InitializeAsync();", StringComparison.Ordinal);
Check(showIdx > 0 && initIdx > showIdx,
    "WebView2PopupWindow creates visible HWND via Show(ownerForm) before EnsureCoreWebView2Async");
Check(standardTabSource.Contains("BeginInvoke((Action)(() => { if (!IsDisposed) Close(); }))", StringComparison.Ordinal),
    "WebView2PopupWindow defers WindowCloseRequested via BeginInvoke to avoid re-entrant COM teardown");
Check(standardTabSource.Contains("permArgs.Handled = true;", StringComparison.Ordinal) &&
      standardTabSource.Contains("var effectiveUri = !string.IsNullOrEmpty(frameUri) ? frameUri : permArgs.Uri;", StringComparison.Ordinal),
    "Subframe PermissionRequested sets Handled=true and evaluates the subframe's navigated origin even under Chromium permission delegation");
Check(WebView2ParityPolicy.EvaluatePermission("Geolocation", "http://127.0.0.1:50002/cross-frame", "http://127.0.0.1:50001/oauth-start").Decision == WebView2PermissionDecision.Deny,
    "different loopback ports are distinct origins and cross-origin geolocation is denied");

Console.WriteLine($"RELEASE_A_WEBVIEW2_PARITY_CHECKS={checks}");
