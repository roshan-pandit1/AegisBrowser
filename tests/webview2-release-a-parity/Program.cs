extern alias GatewayCore;
using System.Text;
using System.Net;
using System.Net.Sockets;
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

var qaSettings = new GatewayCore::AegisBrowser.Core.QaRegionalSettings
{
    QaTimezoneId = "America/New_York", QaLocale = "en-US", QaAcceptLanguage = "en-US,en;q=0.9",
    QaLatitude = 40.7, QaLongitude = -74
};
var qaCalls = GatewayCore::AegisBrowser.Core.QaCdpProtocol.MainFrameOverrides(qaSettings);
Check(qaCalls.Select(c => c.Method).SequenceEqual(new[] { "Emulation.setTimezoneOverride", "Emulation.setLocaleOverride",
    "Emulation.setGeolocationOverride", "Network.enable", "Network.setExtraHTTPHeaders" }), "regional CDP main-frame call order");
using (var zoneJson = System.Text.Json.JsonDocument.Parse(qaCalls[0].Parameters))
    Check(zoneJson.RootElement.GetProperty("timezoneId").GetString() == "America/New_York", "timezone JSON");
using (var localeJson = System.Text.Json.JsonDocument.Parse(qaCalls[1].Parameters))
    Check(localeJson.RootElement.GetProperty("locale").GetString() == "en_US", "ICU locale JSON");
using (var geoJson = System.Text.Json.JsonDocument.Parse(qaCalls[2].Parameters))
    Check(geoJson.RootElement.GetProperty("latitude").GetDouble() == 40.7 &&
        geoJson.RootElement.GetProperty("longitude").GetDouble() == -74 &&
        geoJson.RootElement.GetProperty("accuracy").GetInt32() == 1, "geolocation JSON");
using (var languageJson = System.Text.Json.JsonDocument.Parse(qaCalls[4].Parameters))
    Check(languageJson.RootElement.GetProperty("headers").GetProperty("Accept-Language").GetString() == "en-US,en;q=0.9", "language header JSON");
using (var attachJson = System.Text.Json.JsonDocument.Parse(GatewayCore::AegisBrowser.Core.QaCdpProtocol.AutoAttach))
    Check(attachJson.RootElement.GetProperty("autoAttach").GetBoolean() &&
        attachJson.RootElement.GetProperty("waitForDebuggerOnStart").GetBoolean() &&
        attachJson.RootElement.GetProperty("flatten").GetBoolean(), "workers are attached paused using flat sessions");
var preflight = GatewayCore::AegisBrowser.Core.QaCdpProtocol.PreflightParameters(qaSettings);
using (var preflightJson = System.Text.Json.JsonDocument.Parse(preflight))
    Check(preflightJson.RootElement.GetProperty("returnByValue").GetBoolean() &&
        preflightJson.RootElement.GetProperty("expression").GetString()!.Contains("America/New_York", StringComparison.Ordinal),
        "regional preflight uses safely encoded expected values");
Check(GatewayCore::AegisBrowser.Core.QaCdpProtocol.PreflightSucceeded("{\"result\":{\"type\":\"boolean\",\"value\":true}}") &&
    !GatewayCore::AegisBrowser.Core.QaCdpProtocol.PreflightSucceeded("{\"result\":{\"type\":\"boolean\",\"value\":false}}") &&
    !GatewayCore::AegisBrowser.Core.QaCdpProtocol.PreflightSucceeded("{\"exceptionDetails\":{},\"result\":{\"type\":\"boolean\",\"value\":true}}") &&
    !GatewayCore::AegisBrowser.Core.QaCdpProtocol.PreflightSucceeded("{}"), "regional preflight fails closed for mismatch and invalid results");
var fallbackCalls = GatewayCore::AegisBrowser.Core.QaCdpProtocol.MainFrameOverrides(new() { QaLocale = "fr-FR" });
using (var languageJson = System.Text.Json.JsonDocument.Parse(fallbackCalls.Last().Parameters))
    Check(languageJson.RootElement.GetProperty("headers").GetProperty("Accept-Language").GetString() == "fr-FR", "locale supplies default language header");
Check(GatewayCore::AegisBrowser.Core.QaCdpProtocol.ExtractAcceptLanguageTags(qaSettings) == "en-US,en" &&
      GatewayCore::AegisBrowser.Core.QaCdpProtocol.AppendBrowserLanguageArguments("--disable-quic", qaSettings) == "--disable-quic --lang=en-US --accept-lang=en-US,en",
    "regional language helper strips quality weights for coherent navigator.languages");
var uaCalls = GatewayCore::AegisBrowser.Core.QaCdpProtocol.MainFrameOverrides(qaSettings, "Mozilla/5.0 Edg/158.0");
Check(uaCalls.Any(c => c.Method == "Emulation.setUserAgentOverride" && c.Parameters.Contains("\"acceptLanguage\":\"en-US,en\"", StringComparison.Ordinal)),
    "main-frame user-agent override aligns acceptLanguage without quality-weight pollution");
var workerCalls = new List<string>();
Task RecordWorker(string? session, string method, string parameters)
{
    workerCalls.Add(session + ":" + method);
    return Task.CompletedTask;
}
await GatewayCore::AegisBrowser.Core.QaCdpProtocol.ConfigureAttachedTargetAsync(qaSettings, "worker-id", "worker", true, RecordWorker);
Check(workerCalls.SequenceEqual(new[] { "worker-id:Emulation.setTimezoneOverride", "worker-id:Network.enable",
    "worker-id:Network.setExtraHTTPHeaders", "worker-id:Target.setAutoAttach", "worker-id:Runtime.runIfWaitingForDebugger" }) &&
    !workerCalls.Any(c => c.Contains("setLocaleOverride", StringComparison.Ordinal)),
    "worker overrides omit unsupported worker setLocaleOverride and precede resume");
workerCalls.Clear();
await GatewayCore::AegisBrowser.Core.QaCdpProtocol.ConfigureAttachedTargetAsync(qaSettings, "iframe-id", "iframe", true, RecordWorker);
Check(workerCalls.SequenceEqual(new[] { "iframe-id:Emulation.setTimezoneOverride", "iframe-id:Emulation.setLocaleOverride",
    "iframe-id:Emulation.setGeolocationOverride", "iframe-id:Network.enable", "iframe-id:Network.setExtraHTTPHeaders",
    "iframe-id:Target.setAutoAttach", "iframe-id:Runtime.runIfWaitingForDebugger" }),
    "OOPIF iframe target receives full regional overrides before resume");
workerCalls.Clear();
await GatewayCore::AegisBrowser.Core.QaCdpProtocol.ConfigureAttachedTargetAsync(qaSettings, "sw-id", "service_worker", true, RecordWorker);
Check(workerCalls.SequenceEqual(new[] { "sw-id:Target.setAutoAttach", "sw-id:Runtime.runIfWaitingForDebugger" }),
    "service_worker target attaches and resumes without deadlocking pid=0 renderer domains");
workerCalls.Clear();
async Task FailWorker(string? session, string method, string parameters)
{
    await RecordWorker(session, method, parameters);
    if (method == "Emulation.setTimezoneOverride") throw new InvalidOperationException();
}
try
{
    await GatewayCore::AegisBrowser.Core.QaCdpProtocol.ConfigureAttachedTargetAsync(qaSettings, "worker-id", "worker", true, FailWorker);
    Check(false, "failed worker override rejected");
}
catch (InvalidOperationException)
{
    Check(!workerCalls.Any(c => c.Contains("runIfWaitingForDebugger", StringComparison.Ordinal)), "failed override leaves worker suspended");
}
try
{
    await GatewayCore::AegisBrowser.Core.QaCdpProtocol.ConfigureAttachedTargetAsync(qaSettings, "worker-id", "shared_worker", false, RecordWorker);
    Check(false, "already-running shared worker rejected");
}
catch (InvalidOperationException) { Check(true, "already-running shared worker rejected"); }
QaRegionalSettingsTests.Run();

// 1. Default WebView2 engine selection & legacy CefSharp rejection rules
var defaultLaunch = BrowserEngineSelection.Parse([]);
Check(defaultLaunch.Engine == BrowserEngine.WebView2 && defaultLaunch.ProfileArguments.Length == 0, "default launch uses WebView2");

var namedLaunch = BrowserEngineSelection.Parse(["--profile=Personal"]);
Check(namedLaunch.Engine == BrowserEngine.WebView2 && namedLaunch.ProfileArguments.SequenceEqual(["--profile=Personal"]), "named profile uses WebView2");

var managerLaunch = BrowserEngineSelection.Parse(["--profiles"]);
Check(managerLaunch.Engine == BrowserEngine.WebView2 && managerLaunch.ProfileArguments.SequenceEqual(["--profiles"]), "profile manager arg preserved");

RejectArgs(["--engine=cef-legacy"], "removed cef-legacy flag rejected");
RejectArgs(["--engine=cef-legacy", "--profile=Personal"], "removed cef-legacy with profile rejected");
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
    var settingsDirectory = Path.Combine(tempRoot, "compat-settings");
    var settingsStore = new PrivacySettingsStore(settingsDirectory);
    settingsStore.Save(new PrivacyConfiguration { Mode = PrivacyMode.WebCompatibility, DisableWebGl = true, BlockThirdPartyCookies = true });
    var savedCompatibility = settingsStore.Load();
    Check(savedCompatibility.Mode == PrivacyMode.WebCompatibility && !savedCompatibility.DisableWebGl && savedCompatibility.BlockThirdPartyCookies == false,
        "compatibility settings persist with consistent effective restrictions");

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

var compat = new PrivacyConfiguration { Mode = PrivacyMode.WebCompatibility, DisableWebGl = true,
    DisableRemoteFonts = true, LetterboxWebContent = true, BlockThirdPartyCookies = true }.Effective();
var compatSurface = WebView2ParityPolicy.BuildPrivacySurfaceSummary(compat);
Check(!compat.DisableWebGl && !compat.DisableRemoteFonts && !compat.LetterboxWebContent && compat.BlockThirdPartyCookies == false &&
      !(compatSurface.AdditionalBrowserArguments ?? "").Contains("--disable-3d-apis", StringComparison.Ordinal) &&
      !(compatSurface.AdditionalBrowserArguments ?? "").Contains("--test-third-party-cookie-phaseout", StringComparison.Ordinal), "compatibility clears conflicting surface restrictions");
Check(!WebView2ParityPolicy.TrackingPreventionEnabled(compat) && WebView2ParityPolicy.TrackingPreventionEnabled(new PrivacyConfiguration()),
    "tracking prevention is disabled only for compatibility at startup");
var proxyArguments = WebView2ParityPolicy.BuildBrowserArguments(compat, 12345) ?? "";
Check(proxyArguments.Contains("--proxy-server=http://127.0.0.1:12345", StringComparison.Ordinal) &&
      proxyArguments.Contains("--proxy-bypass-list=<-loopback>", StringComparison.Ordinal) &&
      proxyArguments.Contains("--disable-quic", StringComparison.Ordinal) &&
      proxyArguments.Contains("--dns-prefetch-disable", StringComparison.Ordinal) &&
      proxyArguments.Contains("--host-resolver-rules=\"MAP * ~NOTFOUND , EXCLUDE 127.0.0.1\"", StringComparison.Ordinal) &&
      proxyArguments.Contains("--force-webrtc-ip-handling-policy=disable_non_proxied_udp", StringComparison.Ordinal),
    "developer proxy startup arguments include proxy, QUIC/DNS-prefetch disable, host-resolver and WebRTC restrictions");
var compatSession = new PrivacySession(compat);
Check(!compatSession.Evaluate(new NetworkRequest("https://google-analytics.com/tracker.js", "https://example.org/", "script", false)).Blocked,
    "compatibility allows third-party resources");
Check(!compatSession.Evaluate(new NetworkRequest("https://other.example/redirect", "https://example.org/", "other", true)).Blocked,
    "compatibility allows redirected web navigations");
var compatLaunch = BrowserEngineSelection.Parse(["--preset=compat", "--profile=Personal", "--dev-proxy-url=http://127.0.0.1:8080"]);
Check(compatLaunch.CompatibilityPreset && compatLaunch.ProfileArguments.SequenceEqual(["--profile=Personal"]) && compatLaunch.DeveloperProxy?.Port == 8080,
    "compatibility and developer proxy arguments are parsed independently of profile");
RejectArgs(["--dev-proxy-url=http://user:secret@localhost:8080"], "proxy credentials rejected");
RejectArgs(["--dev-proxy-url=http://localhost"], "proxy port required");
foreach (var scheme in new[] { "http", "https", "socks5", "socks5h" })
{
    var launch = BrowserEngineSelection.Parse([$"--dev-proxy-url={scheme}://127.0.0.1:1080", "--dev-proxy-auth-env=AEGIS_PROXY_AUTH"]);
    Check(launch.DeveloperProxy?.Scheme == scheme && launch.DeveloperProxyAuthEnv == "AEGIS_PROXY_AUTH", "developer proxy scheme and credential reference parsed");
}
RejectArgs(["--dev-proxy-auth-env=AEGIS_PROXY_AUTH"], "credentials require a developer proxy");
RejectArgs(["--dev-proxy-url=socks5://127.0.0.1:1080", "--dev-proxy-auth-env=invalid=name"], "invalid environment variable rejected");
RejectArgs(["--dev-proxy-url=socks5://127.0.0.1:1080", "--dev-proxy-auth-env=A", "--dev-proxy-auth-env=B"], "duplicate credential reference rejected");

RejectArgs(["--preset=compat", "--preset=compat"], "duplicate preset rejected");
Environment.SetEnvironmentVariable("AEGIS_TEST_DIAGNOSTIC_SECRET", "user:diagnostic-secret-marker");
var compatHtml = Encoding.UTF8.GetString(DiagnosticsDocument.RenderWebView2Utf8("personal", "test", compat,
    WebView2TrackingLevel.Basic, false, false, false, "Standard application proxy — no OS kill switch"));
Check(compatHtml.Contains("\"preset\":\"WebCompatibility\"", StringComparison.Ordinal) &&
      compatHtml.Contains("\"proxyMode\":", StringComparison.Ordinal) && compatHtml.Contains("no OS kill switch", StringComparison.Ordinal),
    "diagnostics report active preset and proxy mode");
Check(!compatHtml.Contains("diagnostic-secret-marker", StringComparison.Ordinal), "diagnostics omit proxy environment secrets");
Environment.SetEnvironmentVariable("AEGIS_TEST_DIAGNOSTIC_SECRET", null);

// Loopback-only fixture: the gateway must return a proxy error after its upstream disappears.
var upstreamListener = new TcpListener(IPAddress.Loopback, 0);
upstreamListener.Start();
var upstreamPort = ((IPEndPoint)upstreamListener.LocalEndpoint).Port;
await using (var gateway = GatewayCore::AegisBrowser.Core.LoopbackProxyGateway.StartDeveloper(new Uri($"http://127.0.0.1:{upstreamPort}")))
{
    using (var successfulClient = new TcpClient())
    {
        await successfulClient.ConnectAsync(IPAddress.Loopback, gateway.Endpoint.Port);
        var accepted = upstreamListener.AcceptTcpClientAsync();
        await successfulClient.GetStream().WriteAsync(Encoding.ASCII.GetBytes("CONNECT destination.test:443 HTTP/1.1\r\nHost: destination.test:443\r\n\r\n"));
        using var upstreamClient = await accepted.WaitAsync(TimeSpan.FromSeconds(5));
        var requestBuffer = new byte[2048];
        var requestLength = await upstreamClient.GetStream().ReadAsync(requestBuffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Check(Encoding.ASCII.GetString(requestBuffer, 0, requestLength).StartsWith("CONNECT destination.test:443", StringComparison.Ordinal),
            "developer gateway forwards CONNECT without local destination resolution");
        await upstreamClient.GetStream().WriteAsync(Encoding.Latin1.GetBytes("HTTP/1.1 200 Connection Established\r\nX-Value: \u00e9\r\n\r\n"));
        var tunnelBuffer = new byte[2048];
        var tunnelLength = await successfulClient.GetStream().ReadAsync(tunnelBuffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Check(Encoding.ASCII.GetString(tunnelBuffer, 0, tunnelLength).StartsWith("HTTP/1.1 200", StringComparison.Ordinal),
            "developer gateway relays an established upstream tunnel");
        Check(tunnelBuffer.AsSpan(0, tunnelLength).Contains((byte)0xe9), "developer gateway preserves non-ASCII response headers");
    }
    using var client = new TcpClient();
    await client.ConnectAsync(IPAddress.Loopback, gateway.Endpoint.Port);
    var upstreamAccept = upstreamListener.AcceptTcpClientAsync();
    await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes("GET http://example.test/path HTTP/1.1\r\nHost: example.test\r\n\r\n"));
    using (var upstreamClient = await upstreamAccept.WaitAsync(TimeSpan.FromSeconds(5)))
    {
        var buffer = new byte[2048];
        var count = await upstreamClient.GetStream().ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Check(Encoding.ASCII.GetString(buffer, 0, count).Contains("GET http://example.test/path", StringComparison.Ordinal), "developer gateway forwards request to upstream");
    }
    var responseBuffer = new byte[2048];
    var responseLength = await client.GetStream().ReadAsync(responseBuffer).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    Check(Encoding.ASCII.GetString(responseBuffer, 0, responseLength).StartsWith("HTTP/1.1 502", StringComparison.Ordinal), "dropped upstream produces 502");
}
upstreamListener.Stop();

// A pipelined second request must not bypass per-request upstream authentication.
foreach (var chunkedBody in new[] { false, true })
{
var pipelineProxy = new TcpListener(IPAddress.Loopback, 0);
pipelineProxy.Start();
var pipelinePort = ((IPEndPoint)pipelineProxy.LocalEndpoint).Port;
using (var secret = new GatewayCore::AegisBrowser.Core.Socks5FixtureCredentials("u"u8.ToArray(), "p"u8.ToArray()))
await using (var pipelineGateway = GatewayCore::AegisBrowser.Core.LoopbackProxyGateway.StartDeveloper(new Uri($"http://127.0.0.1:{pipelinePort}"), secret))
using (var client = new TcpClient())
{
    await client.ConnectAsync(IPAddress.Loopback, pipelineGateway.Endpoint.Port);
    var accepting = pipelineProxy.AcceptTcpClientAsync();
    var bodyText = chunkedBody ? "3\r\nabc\r\n0\r\n\r\n" : "abc";
    var framing = chunkedBody ? "Transfer-Encoding: chunked" : "Content-Length: 3";
    await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes($"POST http://example.invalid/a HTTP/1.1\r\nHost: example.invalid\r\n{framing}\r\n\r\n{bodyText}GET http://other.invalid/b HTTP/1.1\r\nHost: other.invalid\r\n\r\n"));
    using var peer = await accepting.WaitAsync(TimeSpan.FromSeconds(5));
    var wire = peer.GetStream();
    var bytes = new List<byte>();
    var one = new byte[1];
    while (bytes.Count < 4096)
    {
        await wire.ReadExactlyAsync(one).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        bytes.Add(one[0]);
        if (bytes.Count >= 4 && bytes[^4] == 13 && bytes[^3] == 10 && bytes[^2] == 13 && bytes[^1] == 10) break;
    }
    var sentHeader = Encoding.Latin1.GetString(bytes.ToArray());
    Check(sentHeader.Contains("Proxy-Authorization: Basic dTpw\r\n", StringComparison.Ordinal), "pipelined request is authenticated at upstream");
    var body = new byte[bodyText.Length];
    await wire.ReadExactlyAsync(body).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    Check(Encoding.ASCII.GetString(body) == bodyText, "developer request body forwarded exactly");
    using var noExtra = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
    var extra = false;
    try { extra = await wire.ReadAsync(one, noExtra.Token) != 0; } catch (OperationCanceledException) { }
    Check(!extra, "second pipelined request is not forwarded without authentication");
    await wire.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
}
pipelineProxy.Stop();
}

// A SOCKS upstream that disappears during negotiation must not trigger direct fallback.
var deadSocks = new TcpListener(IPAddress.Loopback, 0);
deadSocks.Start();
var deadSocksPort = ((IPEndPoint)deadSocks.LocalEndpoint).Port;
await using (var socksGateway = GatewayCore::AegisBrowser.Core.LoopbackProxyGateway.StartDeveloper(new Uri($"socks5h://127.0.0.1:{deadSocksPort}")))
using (var client = new TcpClient())
{
    await client.ConnectAsync(IPAddress.Loopback, socksGateway.Endpoint.Port);
    var accepted = deadSocks.AcceptTcpClientAsync();
    await client.GetStream().WriteAsync("GET http://unresolvable.invalid/ HTTP/1.1\r\nHost: unresolvable.invalid\r\n\r\n"u8.ToArray());
    using (var peer = await accepted.WaitAsync(TimeSpan.FromSeconds(5)))
    {
        var greeting = new byte[3];
        await peer.GetStream().ReadExactlyAsync(greeting).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Check(greeting.AsSpan().SequenceEqual(new byte[] { 5, 1, 0 }), "unauthenticated SOCKS method offered");
    }
    var response = new byte[512];
    var length = await client.GetStream().ReadAsync(response).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    Check(Encoding.ASCII.GetString(response, 0, length).StartsWith("HTTP/1.1 502", StringComparison.Ordinal), "dropped SOCKS upstream produces 502");
}
deadSocks.Stop();

// Dynamic per-profile gateway hot-swapping between Direct, HTTP upstream, SOCKS5h upstream, and fail-closed mode.
{
    var hotSwapA = new TcpListener(IPAddress.Loopback, 0); hotSwapA.Start();
    var hotSwapB = new TcpListener(IPAddress.Loopback, 0); hotSwapB.Start();
    try
    {
        var portA = ((IPEndPoint)hotSwapA.LocalEndpoint).Port;
        var portB = ((IPEndPoint)hotSwapB.LocalEndpoint).Port;
        await using var dynamicGateway = GatewayCore::AegisBrowser.Core.LoopbackProxyGateway.StartStandardProfile();
        Check(dynamicGateway.CurrentMode == GatewayCore::AegisBrowser.Core.GatewayRoutingMode.FailClosed,
            "standard profile gateway starts fail-closed");

        dynamicGateway.SwitchToUpstream(GatewayCore::AegisBrowser.Core.ProxyProtocol.Http, new IPEndPoint(IPAddress.Loopback, portA));
        using (var clientA = new TcpClient())
        {
            await clientA.ConnectAsync(IPAddress.Loopback, dynamicGateway.Endpoint.Port);
            var acceptA = hotSwapA.AcceptTcpClientAsync();
            await clientA.GetStream().WriteAsync("GET http://target.invalid/one HTTP/1.1\r\nHost: target.invalid\r\n\r\n"u8.ToArray());
            using var peerA = await acceptA.WaitAsync(TimeSpan.FromSeconds(5));
            var bufA = new byte[512];
            var lenA = await peerA.GetStream().ReadAsync(bufA).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Check(Encoding.ASCII.GetString(bufA, 0, lenA).StartsWith("GET http://target.invalid/one", StringComparison.Ordinal),
                "dynamic gateway routes to initial HTTP upstream");
            await peerA.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nA!"u8.ToArray());
            var respA = new byte[256];
            var rlenA = await clientA.GetStream().ReadAsync(respA).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Check(Encoding.ASCII.GetString(respA, 0, rlenA).StartsWith("HTTP/1.1 200", StringComparison.Ordinal),
                "dynamic gateway delivers HTTP response from initial upstream");
        }

        dynamicGateway.SwitchToUpstream(GatewayCore::AegisBrowser.Core.ProxyProtocol.Http, new IPEndPoint(IPAddress.Loopback, portB));
        using (var clientB = new TcpClient())
        {
            await clientB.ConnectAsync(IPAddress.Loopback, dynamicGateway.Endpoint.Port);
            var acceptB = hotSwapB.AcceptTcpClientAsync();
            await clientB.GetStream().WriteAsync("GET http://target.invalid/two HTTP/1.1\r\nHost: target.invalid\r\n\r\n"u8.ToArray());
            using var peerB = await acceptB.WaitAsync(TimeSpan.FromSeconds(5));
            var bufB = new byte[512];
            var lenB = await peerB.GetStream().ReadAsync(bufB).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Check(Encoding.ASCII.GetString(bufB, 0, lenB).StartsWith("GET http://target.invalid/two", StringComparison.Ordinal) &&
                  !hotSwapA.Pending(),
                "hot-swapping upstream routes new connections immediately to replacement upstream");
            await peerB.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nB!"u8.ToArray());
            var respB = new byte[256];
            var rlenB = await clientB.GetStream().ReadAsync(respB).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Check(Encoding.ASCII.GetString(respB, 0, rlenB).StartsWith("HTTP/1.1 200", StringComparison.Ordinal),
                "dynamic gateway delivers HTTP response from replacement upstream");
        }

        dynamicGateway.FailClose();
        using (var clientFail = new TcpClient())
        {
            await clientFail.ConnectAsync(IPAddress.Loopback, dynamicGateway.Endpoint.Port);
            await clientFail.GetStream().WriteAsync("GET http://target.invalid/blocked HTTP/1.1\r\nHost: target.invalid\r\n\r\n"u8.ToArray());
            var respFail = new byte[256];
            var rlenFail = await clientFail.GetStream().ReadAsync(respFail).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Check(Encoding.ASCII.GetString(respFail, 0, rlenFail).StartsWith("HTTP/1.1 502", StringComparison.Ordinal) &&
                  !hotSwapA.Pending() && !hotSwapB.Pending(),
                "fail-closed dynamic gateway rejects traffic with 502 without contacting upstreams");
        }
    }
    finally
    {
        hotSwapA.Stop();
        hotSwapB.Stop();
    }
}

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
var appCsproj = File.ReadAllText(Path.Combine(repoRoot, "AegisBrowser", "AegisBrowser.csproj"), Encoding.UTF8);
Check(!appCsproj.Contains("CefSharp", StringComparison.OrdinalIgnoreCase),
    "AegisBrowser.csproj contains zero CefSharp package references");

Console.WriteLine($"RELEASE_A_WEBVIEW2_PARITY_CHECKS={checks}");
