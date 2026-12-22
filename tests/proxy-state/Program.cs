using System.Net;
using System.Net.Sockets;
using System.Text;
using AegisBrowser.Core;
using Microsoft.Data.Sqlite;

var count = 0;
void Check(bool value)
{
    if (!value) throw new InvalidOperationException($"Proxy state check {count + 1} failed.");
    count++;
}

var profile = Guid.NewGuid();
var standardCapabilities = ExperimentalProxyCapabilities.ForEngine(BrowserEngine.WebView2);
var webCapabilities = ExperimentalProxyCapabilities.ForEngine(BrowserEngine.WebView2MainExperimental);
Check(standardCapabilities.BuildingBlocks == ExperimentalProxyCapability.None && standardCapabilities.Evidence == ExperimentalProxyEvidence.NotEstablished && !standardCapabilities.ProtectedBrowsingAuthorized);
Check(webCapabilities.BuildingBlocks == ExperimentalProxyCapability.None && webCapabilities.Evidence == ExperimentalProxyEvidence.NotEstablished && !webCapabilities.ProtectedBrowsingAuthorized);
Check(ExperimentalProxyCapabilities.ForEngine(BrowserEngine.WebView2Qualification) == webCapabilities);
try { ExperimentalProxyCapabilities.ForEngine((BrowserEngine)int.MaxValue); throw new InvalidOperationException("Invalid engine accepted."); }
catch (ArgumentOutOfRangeException) { Check(true); }
var tracker = new ExperimentalProxyStateTracker(profile);
Check(tracker.Snapshot().ProfileId == profile);
Check(tracker.Snapshot().State == ExperimentalProxyState.Unconfigured);
Check(!tracker.Snapshot().HasObservedGateway);
try { _ = new ExperimentalProxyStateTracker(Guid.Empty); throw new InvalidOperationException("Missing identity accepted."); }
catch (ArgumentException) { Check(true); }

var absent = tracker.Begin(null, false);
Check(absent.State == ExperimentalProxyState.Blocked && absent.Reason == ExperimentalProxyReason.MissingConfiguration);
Check(!tracker.GatewayReady(absent.Generation));
var invalid = tracker.Begin(new(ProxyProtocol.Http, "127.0.0.1", 0, false, null, "", true), false);
Check(invalid.State == ExperimentalProxyState.Blocked && invalid.Reason == ExperimentalProxyReason.InvalidConfiguration);
var direct = tracker.Begin(new(ProxyProtocol.Direct, "", 0, false, null, "", false), false);
Check(direct.State == ExperimentalProxyState.Blocked && direct.Reason == ExperimentalProxyReason.DirectNotAllowed);
var credential = tracker.Begin(new(ProxyProtocol.Socks5, "127.0.0.1", 1234, true, Guid.NewGuid(), "", true), false);
Check(credential.State == ExperimentalProxyState.Blocked && credential.Reason == ExperimentalProxyReason.MissingCredential);

var draft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", 1234, false, null, "", true);
var first = tracker.Begin(draft, false);
Check(first.State == ExperimentalProxyState.Connecting && first.Generation != credential.Generation);
Check(!tracker.GatewayReady(credential.Generation));
Check(tracker.GatewayReady(first.Generation));
Check(tracker.Snapshot().HasObservedGateway);
Check(!tracker.GatewayReady(first.Generation));
var replacement = tracker.Begin(draft with { Port = 1235 }, false);
Check(!tracker.Snapshot().HasObservedGateway && replacement.State == ExperimentalProxyState.Connecting);
Check(!tracker.GatewayReady(first.Generation));
Check(!tracker.GatewayFailed(first.Generation, ExperimentalProxyReason.Timeout));
Check(tracker.GatewayReady(replacement.Generation));
Check(tracker.GatewayFailed(replacement.Generation, ExperimentalProxyReason.ConnectionLost, degraded: true));
Check(tracker.Snapshot().State == ExperimentalProxyState.Degraded && !tracker.Snapshot().HasObservedGateway);
Check(!tracker.GatewayReady(replacement.Generation));
var reconnect = tracker.Begin(draft, false);
Check(tracker.GatewayFailed(reconnect.Generation, ExperimentalProxyReason.AuthenticationFailed));
Check(tracker.Snapshot().State == ExperimentalProxyState.Failed && !tracker.Snapshot().HasObservedGateway);
Check(!tracker.GatewayReady(reconnect.Generation));
try { tracker.GatewayFailed(reconnect.Generation, ExperimentalProxyReason.None); throw new InvalidOperationException("Invalid failure accepted."); }
catch (ArgumentOutOfRangeException) { Check(true); }
var last = tracker.Begin(draft, false);
Check(tracker.GatewayReady(last.Generation));
var disconnect = tracker.Disconnect();
Check(disconnect.State == ExperimentalProxyState.Disconnecting && !disconnect.HasObservedGateway);
Check(!tracker.GatewayReady(last.Generation));
Check(!tracker.GatewayFailed(last.Generation, ExperimentalProxyReason.GatewayStopped));
Check(!tracker.Disconnected(last.Generation));
Check(tracker.Disconnected(disconnect.Generation));
Check(tracker.Snapshot().State == ExperimentalProxyState.Blocked && tracker.Snapshot().Reason == ExperimentalProxyReason.Disconnected);

// Independent profiles never share their state or generation.
var other = new ExperimentalProxyStateTracker(Guid.NewGuid());
var otherAttempt = other.Begin(draft, false);
var ownAttempt = tracker.Begin(draft, false);
Check(!tracker.GatewayReady(otherAttempt.Generation));
Check(other.GatewayReady(otherAttempt.Generation));
Check(tracker.Snapshot().Generation == ownAttempt.Generation && !tracker.Snapshot().HasObservedGateway && other.Snapshot().HasObservedGateway);

// A replaced generation cannot become current, regardless of callback timing.
for (var i = 0; i < 100; i++)
{
    var old = tracker.Begin(draft, false);
    using var gate = new ManualResetEventSlim();
    var late = Task.Run(() => { gate.Wait(); return tracker.GatewayReady(old.Generation); });
    var next = tracker.Begin(draft, false);
    gate.Set();
    Check(!late.GetAwaiter().GetResult());
    Check(tracker.Snapshot().Generation == next.Generation && !tracker.Snapshot().HasObservedGateway);
}
// Quick-paste proxy parser unit checks (formats, protocol auto-detection, colon/underscore passwords, redaction).
Check(ProxyQuickPaste.TryParse("  proxy.example:8080  ", out var qpHttp, out _) &&
      qpHttp is { Protocol: ProxyProtocol.Http, Host: "proxy.example", Port: 8080, Credentials: null } &&
      qpHttp.ToString() == "[quick-paste proxy redacted]");
Check(ProxyQuickPaste.TryParse("secure.example:1001", out var qpHttps, out _) &&
      qpHttps is { Protocol: ProxyProtocol.Https, Host: "secure.example", Port: 1001, Credentials: null });
Check(ProxyQuickPaste.TryParse("socks-a.example:1002", out var qpSocks1002, out _) &&
      qpSocks1002 is { Protocol: ProxyProtocol.Socks5, Port: 1002 });
Check(ProxyQuickPaste.TryParse("socks-b.example:1080", out var qpSocks1080, out _) &&
      qpSocks1080 is { Protocol: ProxyProtocol.Socks5, Port: 1080 });
Check(ProxyQuickPaste.TryParse("gate.example:1080:user_01:p@ss_word:with:colons_99", out var qpFourPart, out _) &&
      qpFourPart is { Protocol: ProxyProtocol.Socks5, Host: "gate.example", Port: 1080 } &&
      qpFourPart.Credentials is { Username: "user_01", Password: "p@ss_word:with:colons_99" } &&
      !qpFourPart.ToString().Contains("user_01", StringComparison.Ordinal) &&
      !qpFourPart.ToString().Contains("colons_99", StringComparison.Ordinal));
Check(ProxyQuickPaste.TryParse("acct_1:s3c:r3t_!@192.0.2.55:3128", out var qpAtFormat, out _) &&
      qpAtFormat is { Protocol: ProxyProtocol.Http, Host: "192.0.2.55", Port: 3128 } &&
      qpAtFormat.Credentials is { Username: "acct_1", Password: "s3c:r3t_!" });
Check(ProxyQuickPaste.TryParse("socks5h://u_name:p:w_d@127.0.0.1:9050", out var qpSocks5hUrl, out _) &&
      qpSocks5hUrl is { Protocol: ProxyProtocol.Socks5, Host: "127.0.0.1", Port: 9050 } &&
      qpSocks5hUrl.Credentials is { Username: "u_name", Password: "p:w_d" });
Check(ProxyQuickPaste.TryParse("socks5://[2001:db8::1]:9050", out var qpIpv6Url, out _) &&
      qpIpv6Url is { Protocol: ProxyProtocol.Socks5, Host: "2001:db8::1", Port: 9050, Credentials: null });
Check(ProxyQuickPaste.TryParse("[::1]:1001:ipv6_u:ipv6:p_w", out var qpIpv6Trailing, out _) &&
      qpIpv6Trailing is { Protocol: ProxyProtocol.Https, Host: "::1", Port: 1001 } &&
      qpIpv6Trailing.Credentials is { Username: "ipv6_u", Password: "ipv6:p_w" });
Check(ProxyQuickPaste.TryParse("http://override.example:1080", out var qpExplicitHttp, out _) &&
      qpExplicitHttp is { Protocol: ProxyProtocol.Http, Host: "override.example", Port: 1080 });
Check(!ProxyQuickPaste.TryParse("socks4://unsupported.example:1080", out _, out var badSchemeErr) &&
      badSchemeErr.Contains("Unsupported scheme", StringComparison.Ordinal));
Check(!ProxyQuickPaste.TryParse("proxy.example:8080:onlyuser:", out _, out _));
Check(!ProxyQuickPaste.TryParse("http://proxy.example:8080/path", out _, out _));

// 1-to-1 multi-line bulk proxy planning, DPAPI credential isolation, count mismatch, held-lease live apply, and partial error reporting.
var bulkTempRoot = Path.Combine(Path.GetTempPath(), "aegis-bulk-1to1-state-" + Guid.NewGuid().ToString("N"));
try
{
    var bulkProfiles = new ProfileRepository(bulkTempRoot);
    var bp1 = bulkProfiles.Create("bulk-p1");
    var bp2 = bulkProfiles.Create("bulk-p2");
    var bp3 = bulkProfiles.Create("bulk-p3");
    var bpActive = bulkProfiles.Create("bulk-active");
    var bulkRepo = new ProxyRepository(bulkTempRoot);
    var bulkVault = new ProxyCredentialVault(bulkTempRoot);
    var bulkEditor = new ProxyConfigurationEditor(bulkTempRoot, bulkRepo, bulkVault);

    using var activeLease = new ProfileLease(BrowserPolicy.ProfilePath(bulkTempRoot, bpActive.Slug));
    var heldActiveEditor = new HeldLeaseProxyConfigurationEditor(bulkRepo, bulkVault, activeLease);
    ProxyConfiguration? liveCallbackConfig = null;
    var bulkService = new ProxyBulkDrafts(
        bulkEditor,
        activeProfileSlug: bpActive.Slug,
        activeProfileEditor: heldActiveEditor,
        onActiveProfileApplied: (_, cfg) => liveCallbackConfig = cfg);

    // Multi-line parsing + secret redaction check.
    var secretPass2 = "p@ss_w0rd:colon_2";
    var multilineExact = $"""
        gate1.example:8080

          gate2.example:1080:user_two:{secretPass2}  
        user_three:sec:ret3@gate3.example:1001
        socks5h://user_four:pass_4@127.0.0.1:9050
        """;
    var targetFour = new[] { bp1, bp2, bp3, bpActive };
    var previewsFour = bulkService.Preview(targetFour, CancellationToken.None);
    Check(previewsFour.All(p => p.Outcome == ProfileOperationOutcome.Succeeded));

    var exactPlan = ProxyBulkDrafts.BuildOneToOnePlan(targetFour, multilineExact, previewsFour);
    Check(!exactPlan.HasCountMismatch && !exactPlan.HasErrors && exactPlan.Lines.Count == 4);
    Check(exactPlan.Mappings[0] is { ModeDisplay: "HTTP", EndpointDisplay: "gate1.example:8080", AuthDisplay: "None", Disposition: ProxyBulkRowDisposition.Ready });
    Check(exactPlan.Mappings[1] is { ModeDisplay: "SOCKS5h", EndpointDisplay: "gate2.example:1080", AuthDisplay: "Present", Disposition: ProxyBulkRowDisposition.Ready });
    Check(exactPlan.Mappings[2] is { ModeDisplay: "HTTPS", EndpointDisplay: "gate3.example:1001", AuthDisplay: "Present", Disposition: ProxyBulkRowDisposition.Ready });
    Check(exactPlan.Mappings[3] is { ModeDisplay: "SOCKS5h", EndpointDisplay: "127.0.0.1:9050", AuthDisplay: "Present", Disposition: ProxyBulkRowDisposition.Ready });
    Check(!exactPlan.Mappings[1].ToString().Contains("user_two", StringComparison.Ordinal) &&
          !exactPlan.Mappings[1].ToString().Contains(secretPass2, StringComparison.Ordinal) &&
          !exactPlan.Lines[1].ToString().Contains(secretPass2, StringComparison.Ordinal));

    // Apply 1-to-1 exact match including active held-lease profile -> verify distinct DPAPI secrets and live callback.
    var exactResults = bulkService.ApplyOneToOne(previewsFour, exactPlan, "batch-1to1", allowCountMismatch: false, CancellationToken.None);
    Check(exactResults.All(r => r.Outcome == ProfileOperationOutcome.Succeeded));
    var saved1 = bulkEditor.Load(bp1)!;
    var saved2 = bulkEditor.Load(bp2)!;
    var saved3 = bulkEditor.Load(bp3)!;
    var savedActive = heldActiveEditor.Load(bpActive)!;
    Check(!saved1.Settings.AuthenticationRequired && saved1.Settings.CredentialId is null && saved1.Settings.Label == "batch-1to1");
    var cid2 = saved2.Settings.CredentialId ?? throw new InvalidOperationException("Missing credential p2.");
    var cid3 = saved3.Settings.CredentialId ?? throw new InvalidOperationException("Missing credential p3.");
    var cid4 = savedActive.Settings.CredentialId ?? throw new InvalidOperationException("Missing credential active.");
    Check(saved2.Settings.Protocol == ProxyProtocol.Socks5 && bulkVault.Read(bp2.Id, cid2).Password == secretPass2);
    Check(saved3.Settings.Protocol == ProxyProtocol.Https && cid3 != cid2 && bulkVault.Read(bp3.Id, cid3).Password == "sec:ret3");
    Check(savedActive.Settings.Protocol == ProxyProtocol.Socks5 &&
          cid4 != cid2 && cid4 != cid3 && liveCallbackConfig == savedActive &&
          bulkVault.Read(bpActive.Id, cid4).Password == "pass_4");

    // Count mismatch (fewer lines than profiles): fail-closed when allowCountMismatch=false, assigns first N when allowCountMismatch=true.
    var previewsThree = bulkService.Preview([bp1, bp2, bp3], CancellationToken.None);
    var fewerPlan = ProxyBulkDrafts.BuildOneToOnePlan([bp1, bp2, bp3], "new1.example:8080\nnew2.example:1080:u2:p2", previewsThree);
    Check(fewerPlan.HasCountMismatch && fewerPlan.UnassignedProfileCount == 1 && fewerPlan.Mappings[2].Disposition == ProxyBulkRowDisposition.Unassigned);
    var rejectedMismatch = false;
    try { _ = bulkService.ApplyOneToOne(previewsThree, fewerPlan, allowCountMismatch: false); }
    catch (ArgumentException) { rejectedMismatch = true; }
    Check(rejectedMismatch && bulkEditor.Load(bp1)?.Settings.Host == "gate1.example");

    var confirmedPartial = bulkService.ApplyOneToOne(previewsThree, fewerPlan, allowCountMismatch: true);
    Check(confirmedPartial[0].Outcome == ProfileOperationOutcome.Succeeded &&
          confirmedPartial[1].Outcome == ProfileOperationOutcome.Succeeded &&
          confirmedPartial[2].Outcome == ProfileOperationOutcome.Canceled &&
          bulkEditor.Load(bp1)?.Settings.Host == "new1.example" &&
          bulkEditor.Load(bp2)?.Settings.Host == "new2.example" &&
          bulkEditor.Load(bp3)?.Settings.Host == "gate3.example");

    // Invalid line fails closed before any profile is modified, while preview plan reports per-row InvalidLine.
    var previewsBad = bulkService.Preview([bp1, bp2], CancellationToken.None);
    var badPlan = ProxyBulkDrafts.BuildOneToOnePlan([bp1, bp2], "should-not-save.example:8080\nftp://bad-scheme:21", previewsBad);
    Check(badPlan.HasErrors && badPlan.InvalidLineCount == 1 &&
          badPlan.Mappings[0].Disposition == ProxyBulkRowDisposition.Ready &&
          badPlan.Mappings[1].Disposition == ProxyBulkRowDisposition.InvalidLine);
    var rejectedInvalid = false;
    try { _ = bulkService.ApplyOneToOne(previewsBad, badPlan, allowCountMismatch: true); }
    catch (ArgumentException) { rejectedInvalid = true; }
    Check(rejectedInvalid && bulkEditor.Load(bp1)?.Settings.Host == "new1.example");

    // Partial error reporting when middle profile is locked in another window/process.
    using (var externalLock = new ProfileLease(BrowserPolicy.ProfilePath(bulkTempRoot, bp2.Slug)))
    {
        var mixedPreviews = bulkService.Preview([bp1, bp2, bp3], CancellationToken.None);
        Check(mixedPreviews[0].Outcome == ProfileOperationOutcome.Succeeded &&
              mixedPreviews[1].Outcome == ProfileOperationOutcome.Failed &&
              mixedPreviews[2].Outcome == ProfileOperationOutcome.Succeeded);
        var mixedPlan = ProxyBulkDrafts.BuildOneToOnePlan(
            [bp1, bp2, bp3],
            "ok1.example:8080:u_a:p_a\nlocked2.example:8080:u_b:p_b\nok3.example:1080:u_c:p_c",
            mixedPreviews);
        Check(mixedPlan.Mappings[1].Disposition == ProxyBulkRowDisposition.ProfileBusyOrFailed);
        var mixedResults = bulkService.ApplyOneToOne(mixedPreviews, mixedPlan);
        Check(mixedResults[0].Outcome == ProfileOperationOutcome.Succeeded &&
              mixedResults[1].Outcome == ProfileOperationOutcome.Failed &&
              mixedResults[2].Outcome == ProfileOperationOutcome.Succeeded);
    }
    Check(bulkEditor.Load(bp1)?.Settings.Host == "ok1.example" &&
          bulkEditor.Load(bp2)?.Settings.Host == "new2.example" &&
          bulkEditor.Load(bp3)?.Settings.Host == "ok3.example");
}
finally
{
    try { if (Directory.Exists(bulkTempRoot)) Directory.Delete(bulkTempRoot, true); } catch { }
}

// Bulk profile creation service checks (slug/display generation, existing-slug skip, Web compatibility + Regional QA, 1-to-1 DPAPI proxies).
var bulkCreateRoot = Path.Combine(Path.GetTempPath(), "aegis-bulk-create-state-" + Guid.NewGuid().ToString("N"));
try
{
    var createRepo = new ProfileRepository(bulkCreateRoot);
    var createProxyRepo = new ProxyRepository(bulkCreateRoot);
    var createVault = new ProxyCredentialVault(bulkCreateRoot);
    var createProxyEditor = new ProxyConfigurationEditor(bulkCreateRoot, createProxyRepo, createVault);
    var bulkCreateService = new ProfileBulkCreateService(bulkCreateRoot, createRepo, createProxyEditor);

    // Pre-create rs-2 in metadata and profile-rs-4 as an existing unmigrated folder on disk.
    var existingRs2 = createRepo.Create(new ProfileDraft("rs-2", "Existing RS 2", "keep-intact", ["existing"], []));
    Directory.CreateDirectory(BrowserPolicy.ProfilePath(bulkCreateRoot, "rs-4"));

    // Validation checks: empty prefix, out-of-range count, invalid QA, and unconfirmed proxy count mismatch.
    Check(bulkCreateService.BuildPlan(new ProfileBulkCreateRequest("", 1, 10)).ValidationError is not null);
    Check(bulkCreateService.BuildPlan(new ProfileBulkCreateRequest("rs-", 1, 101)).ValidationError is not null);
    Check(bulkCreateService.BuildPlan(new ProfileBulkCreateRequest("rs-", 1, 0)).ValidationError is not null);
    Check(bulkCreateService.BuildPlan(new ProfileBulkCreateRequest(
        "rs-", 1, 2, regionalQa: new QaRegionalSettings { QaTimezoneId = "Invalid/Timezone" })).ValidationError is not null);

    var sharedQa = new QaRegionalSettings
    {
        QaTimezoneId = "America/New_York",
        QaLocale = "en-US",
        QaAcceptLanguage = "en-US,en;q=0.9",
        QaLatitude = 40.7128,
        QaLongitude = -74.0060
    };

    var mismatchReq = new ProfileBulkCreateRequest(
        slugPrefix: "rs-",
        startNumber: 1,
        count: 5,
        displayNamePrefix: "RS ",
        webCompatibility: true,
        regionalQa: sharedQa,
        rawProxyList: "only-one.example:8080\nsecond-line.example:8080");
    var mismatchPlan = bulkCreateService.BuildPlan(mismatchReq);
    Check(mismatchPlan.WillCreateCount == 3 && mismatchPlan.ExistingSkipCount == 2 && mismatchPlan.HasProxyCountMismatch);
    var mismatchRejected = false;
    try { _ = bulkCreateService.Execute(mismatchReq, allowProxyCountMismatch: false); }
    catch (ArgumentException) { mismatchRejected = true; }
    Check(mismatchRejected && createRepo.GetBySlug("rs-1") is null);

    var passRs3 = "rs3_p@ss:colon_!";
    var exactReq = new ProfileBulkCreateRequest(
        slugPrefix: "rs-",
        startNumber: 1,
        count: 5,
        displayNamePrefix: "RS ",
        webCompatibility: true,
        regionalQa: sharedQa,
        rawProxyList: $"gate-rs1.example:8080\r\n  gate-rs3.example:1080:user_rs3:{passRs3}  \r\nsocks5h://user_rs5:pass_rs5@127.0.0.1:9050");
    var plan = bulkCreateService.BuildPlan(exactReq);
    Check(plan.ValidationError is null && !plan.HasProxyCountMismatch && plan.WillCreateCount == 3 && plan.ExistingSkipCount == 2);
    Check(plan.Rows[0] is { Slug: "rs-1", DisplayName: "RS 1", AlreadyExists: false });
    Check(plan.Rows[1] is { Slug: "rs-2", DisplayName: "RS 2", AlreadyExists: true });
    Check(plan.Rows[3] is { Slug: "rs-4", DisplayName: "RS 4", AlreadyExists: true });
    Check(!plan.Rows[2].ToString().Contains(passRs3, StringComparison.Ordinal) &&
          !plan.Rows[2].ProxyDisplay.Contains("user_rs3", StringComparison.Ordinal));

    var summary = bulkCreateService.Execute(exactReq, allowProxyCountMismatch: false);
    Check(summary.CreatedCount == 3 && summary.SkippedCount == 2 && summary.FailedCount == 0 && summary.CreatedProfiles.Count == 3);

    // Existing rs-2 must remain untouched.
    var reloadedRs2 = createRepo.GetBySlug("rs-2")!;
    Check(reloadedRs2.Id == existingRs2.Id && reloadedRs2.Notes == "keep-intact" && createProxyEditor.Load(reloadedRs2) is null);

    // Newly created rs-1, rs-3, rs-5 must have WebCompatibility + Regional QA + 1-to-1 DPAPI proxies.
    foreach (var created in summary.CreatedProfiles)
    {
        var dir = BrowserPolicy.ProfilePath(bulkCreateRoot, created.Slug);
        Check(new PrivacySettingsStore(dir).Load().Mode == PrivacyMode.WebCompatibility);
        Check(new QaRegionalSettingsStore(dir).Load() == sharedQa);
    }

    var rs1 = createRepo.GetBySlug("rs-1")!;
    var rs3 = createRepo.GetBySlug("rs-3")!;
    var rs5 = createRepo.GetBySlug("rs-5")!;
    Check(rs1.DisplayName == "RS 1" && rs3.DisplayName == "RS 3" && rs5.DisplayName == "RS 5");

    var pRs1 = createProxyEditor.Load(rs1)!;
    var pRs3 = createProxyEditor.Load(rs3)!;
    var pRs5 = createProxyEditor.Load(rs5)!;
    Check(pRs1.Settings is { Protocol: ProxyProtocol.Http, Host: "gate-rs1.example", Port: 8080, AuthenticationRequired: false });
    var rs3Cid = pRs3.Settings.CredentialId ?? throw new InvalidOperationException("Missing rs-3 credential.");
    var rs5Cid = pRs5.Settings.CredentialId ?? throw new InvalidOperationException("Missing rs-5 credential.");
    Check(rs3Cid != rs5Cid &&
          createVault.Read(rs3.Id, rs3Cid).Password == passRs3 &&
          createVault.Read(rs5.Id, rs5Cid).Password == "pass_rs5");
}
finally
{
    try { if (Directory.Exists(bulkCreateRoot)) Directory.Delete(bulkCreateRoot, true); } catch { }
}

// DNS containment, consolidated --disable-features, private-network blocking, FingerprintIsolationMode SQLite migration, window clamping, and auto-geo sync checks.
static int CountSwitch(string? args, string prefix) =>
    string.IsNullOrWhiteSpace(args)
        ? 0
        : args.Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(t => t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

var compatCfg = new PrivacyConfiguration { Mode = PrivacyMode.WebCompatibility }.Effective();
var proxiedBaseArgs = WebView2ParityPolicy.BuildBrowserArguments(compatCfg, 23456) ?? "";
Check(CountSwitch(proxiedBaseArgs, "--disable-features=") == 1);
Check(proxiedBaseArgs.Contains("--disable-features=AsyncDns,DnsOverHttps,UseDnsHttpsSvcb", StringComparison.Ordinal));
Check(proxiedBaseArgs.Contains("--host-resolver-rules=\"MAP * ~NOTFOUND , EXCLUDE 127.0.0.1\"", StringComparison.Ordinal) &&
      proxiedBaseArgs.Contains("--dns-prefetch-disable", StringComparison.Ordinal) &&
      proxiedBaseArgs.Contains("--disable-quic", StringComparison.Ordinal) &&
      proxiedBaseArgs.Contains("--force-webrtc-ip-handling-policy=disable_non_proxied_udp", StringComparison.Ordinal));

var seedSample = DeviceFingerprintGenerator.GenerateCryptographicSeed();
var fpClean = DeviceFingerprintGenerator.CreateFromSeed(seedSample, mode: FingerprintIsolationMode.CdpOnlyClean);
var fpFull = DeviceFingerprintGenerator.CreateFromSeed(seedSample, mode: FingerprintIsolationMode.FullDeterministic);
var fpOff = DeviceFingerprintGenerator.CreateFromSeed(seedSample, mode: FingerprintIsolationMode.Off);
Check(fpClean is { Enabled: true, Mode: FingerprintIsolationMode.CdpOnlyClean, UsesJsRealmHooks: false, UsesHardwareSpoofing: false });
Check(fpFull is { Enabled: true, Mode: FingerprintIsolationMode.FullDeterministic, UsesJsRealmHooks: true, UsesHardwareSpoofing: true });
Check(fpOff is { Enabled: false, Mode: FingerprintIsolationMode.Off, UsesJsRealmHooks: false, UsesHardwareSpoofing: false });

var combinedFullArgs = DeviceFingerprintProtocol.AppendBrowserArguments(
    QaCdpProtocol.AppendBrowserLanguageArguments(proxiedBaseArgs, new QaRegionalSettings { QaLocale = "sr-RS", QaAcceptLanguage = "sr-RS,sr;q=0.9" }),
    fpFull,
    "146.0.3856.62") ?? "";
Check(CountSwitch(combinedFullArgs, "--disable-features=") == 1 &&
      combinedFullArgs.Contains("--disable-features=AsyncDns,DnsOverHttps,UseDnsHttpsSvcb,WebGPU", StringComparison.Ordinal) &&
      combinedFullArgs.Contains("Chrome/146.0.0.0", StringComparison.Ordinal));

var combinedCleanArgs = DeviceFingerprintProtocol.AppendBrowserArguments(proxiedBaseArgs, fpClean, "146.0.3856.62") ?? "";
Check(CountSwitch(combinedCleanArgs, "--disable-features=") == 1 &&
      combinedCleanArgs.Contains("--disable-features=AsyncDns,DnsOverHttps,UseDnsHttpsSvcb", StringComparison.Ordinal) &&
      !combinedCleanArgs.Contains("WebGPU", StringComparison.Ordinal) &&
      combinedCleanArgs.Contains("Chrome/146.0.0.0", StringComparison.Ordinal));

var dedupedManual = WebView2ParityPolicy.ConsolidateDisableFeatures(
    "--disable-quic --disable-features=AsyncDns,Foo --disable-features=DnsOverHttps,Foo",
    "UseDnsHttpsSvcb", "WebGPU") ?? "";
Check(CountSwitch(dedupedManual, "--disable-features=") == 1 &&
      dedupedManual.Contains("--disable-features=AsyncDns,Foo,DnsOverHttps,UseDnsHttpsSvcb,WebGPU", StringComparison.Ordinal));

// Private/loopback cross-origin containment checks.
var filterSession = new PrivacySession(compatCfg);
foreach (var blockedTarget in new[]
{
    "http://localhost:8080/probe",
    "http://api.localhost:3000/status",
    "http://127.0.0.1:9222/json",
    "http://127.255.255.254:1080/",
    "http://[::1]:8080/local",
    "http://[::ffff:127.0.0.1]:8080/mapped",
    "http://10.0.0.1/admin",
    "http://172.16.0.1:8080/",
    "http://172.31.255.254/",
    "http://192.168.1.1/router",
    "http://169.254.169.254/latest/meta-data/"
})
{
    var decisionFromHttps = WebView2ParityPolicy.EvaluateResourceRequest(
        blockedTarget, "GET", "https://survey-vendor.example/study", "Fetch", isMainFrame: false, disableRemoteFonts: false, filterSession.Evaluate);
    var decisionFromHttp = WebView2ParityPolicy.EvaluateResourceRequest(
        blockedTarget, "GET", "http://public-page.qa.invalid:5000/index.html", "XmlHttpRequest", isMainFrame: false, disableRemoteFonts: false, filterSession.Evaluate);
    Check(decisionFromHttps.Action == WebView2ResourceAction.Block && decisionFromHttp.Action == WebView2ResourceAction.Block);
}

// Public non-RFC1918 addresses (e.g. 172.15.x.x, 172.32.x.x, 93.184.216.34) and loopback test origins remain allowed.
foreach (var allowedPublicTarget in new[]
{
    "https://172.15.255.254/api",
    "https://172.32.0.1/api",
    "https://93.184.216.34/resource.js"
})
{
    var pubDecision = WebView2ParityPolicy.EvaluateResourceRequest(
        allowedPublicTarget, "GET", "https://survey-vendor.example/study", "Fetch", isMainFrame: false, disableRemoteFonts: false, filterSession.Evaluate);
    Check(pubDecision.Action == WebView2ResourceAction.Allow);
}

foreach (var exemptOrigin in new[]
{
    "http://127.0.0.1:50001/main.html",
    "http://localhost:50001/test.html",
    "http://[::1]:50001/test.html",
    BrowserPolicy.DiagnosticsUrl
})
{
    var loopbackDecision = WebView2ParityPolicy.EvaluateResourceRequest(
        "http://127.0.0.1:50002/echo", "GET", exemptOrigin, "Fetch", isMainFrame: false, disableRemoteFonts: false, filterSession.Evaluate);
    Check(loopbackDecision.Action == WebView2ResourceAction.Allow);
}

// CDP-only clean mode emits native CDP overrides without JS prototype bootstrap scripts, while FullDeterministic emits JS bootstrap.
var cleanQa = new QaRegionalSettings { QaTimezoneId = "Europe/Belgrade", QaLocale = "sr-RS", QaAcceptLanguage = "sr-RS,sr;q=0.9" };
var cleanMainCalls = QaCdpProtocol.MainFrameOverrides(cleanQa, "Mozilla/5.0 Chrome/146.0.0.0", fpClean, 146);
var cleanWorkerCalls = QaCdpProtocol.WorkerOverrides(cleanQa, "Mozilla/5.0 Chrome/146.0.0.0", fpClean, 146);
Check(cleanMainCalls.Any(c => c.Method == "Emulation.setDeviceMetricsOverride") &&
      cleanMainCalls.Any(c => c.Method == "Emulation.setUserAgentOverride" && c.Parameters.Contains("146", StringComparison.Ordinal)) &&
      cleanMainCalls.Any(c => c.Method == "Emulation.setTimezoneOverride") &&
      !cleanMainCalls.Any(c => c.Method == "Page.addScriptToExecuteOnDocumentCreated") &&
      !cleanMainCalls.Any(c => c.Method == "Fetch.enable") &&
      !cleanWorkerCalls.Any(c => c.Method == "Runtime.evaluate"));

var fullMainCalls = QaCdpProtocol.MainFrameOverrides(cleanQa, "Mozilla/5.0 Chrome/146.0.0.0", fpFull, 146);
Check(fullMainCalls.Any(c => c.Method == "Page.addScriptToExecuteOnDocumentCreated" && c.Parameters.Contains("patchSpeechSynthesis", StringComparison.Ordinal)) &&
      fullMainCalls.Any(c => c.Method == "Fetch.enable"));

// Window clamping calculation guarantees outer bounds never exceed ScreenWidth or AvailHeight.
var smallFp = fpClean with { ScreenWidth = 1366, ScreenHeight = 768, AvailWidth = 1366, AvailHeight = 720, DeviceScaleFactor = 1.0 };
var (clampW100, clampH100) = smallFp.ComputeClampedWindowMaximumSize(1.0);
var (clampW125, clampH125) = smallFp.ComputeClampedWindowMaximumSize(1.25);
Check(clampW100 <= smallFp.ScreenWidth && clampH100 <= smallFp.AvailHeight);
Check(clampW125 <= smallFp.ScreenWidth && clampH125 <= smallFp.AvailHeight);

// SQLite schema v2 -> v3 migration + FingerprintIsolationMode persistence checks.
var fpModeRoot = Path.Combine(Path.GetTempPath(), "aegis-fp-mode-sqlite-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(fpModeRoot);
try
{
    var v2DbPath = Path.Combine(fpModeRoot, ProfileRepository.DatabaseFileName);
    var idEnabled = Guid.NewGuid();
    var idDisabled = Guid.NewGuid();
    var v2FpA = DeviceFingerprintGenerator.CreateUnique([], enabled: true);
    var v2FpB = DeviceFingerprintGenerator.CreateUnique([v2FpA], enabled: false);
    Directory.CreateDirectory(BrowserPolicy.ProfilePath(fpModeRoot, "v2-full"));
    Directory.CreateDirectory(BrowserPolicy.ProfilePath(fpModeRoot, "v2-off"));
    using (var rawDb = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = v2DbPath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString()))
    {
        rawDb.Open();
        using var cmd = rawDb.CreateCommand();
        cmd.CommandText = $"""
            CREATE TABLE profiles (
                id TEXT PRIMARY KEY NOT NULL, slug TEXT NOT NULL COLLATE NOCASE UNIQUE,
                display_name TEXT NOT NULL, notes TEXT NOT NULL,
                metadata_version INTEGER NOT NULL, revision INTEGER NOT NULL,
                created_utc TEXT NOT NULL, updated_utc TEXT NOT NULL
            );
            CREATE TABLE tags (id TEXT PRIMARY KEY NOT NULL, name TEXT NOT NULL COLLATE NOCASE UNIQUE);
            CREATE TABLE folders (id TEXT PRIMARY KEY NOT NULL, name TEXT NOT NULL COLLATE NOCASE UNIQUE);
            CREATE TABLE profile_tags (profile_id TEXT NOT NULL REFERENCES profiles(id), tag_id TEXT NOT NULL REFERENCES tags(id), PRIMARY KEY(profile_id, tag_id));
            CREATE TABLE profile_folders (profile_id TEXT NOT NULL REFERENCES profiles(id), folder_id TEXT NOT NULL REFERENCES folders(id), PRIMARY KEY(profile_id, folder_id));
            CREATE TABLE profile_device_fingerprints (
                profile_id TEXT PRIMARY KEY NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
                enabled INTEGER NOT NULL,
                profile_seed TEXT NOT NULL,
                payload_json TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );
            INSERT INTO profiles VALUES ('{idEnabled:D}', 'v2-full', 'V2 Full', '', 1, 1, '2026-01-01T00:00:00.0000000+00:00', '2026-01-01T00:00:00.0000000+00:00');
            INSERT INTO profiles VALUES ('{idDisabled:D}', 'v2-off', 'V2 Off', '', 1, 1, '2026-01-01T00:00:00.0000000+00:00', '2026-01-01T00:00:00.0000000+00:00');
            INSERT INTO profile_device_fingerprints VALUES ('{idEnabled:D}', 1, '{v2FpA.ProfileSeed}', $jsonA, '2026-01-01T00:00:00.0000000+00:00');
            INSERT INTO profile_device_fingerprints VALUES ('{idDisabled:D}', 0, '{v2FpB.ProfileSeed}', $jsonB, '2026-01-01T00:00:00.0000000+00:00');
            PRAGMA user_version=2;
            """;
        cmd.Parameters.AddWithValue("$jsonA", DeviceFingerprintGenerator.Serialize(v2FpA));
        cmd.Parameters.AddWithValue("$jsonB", DeviceFingerprintGenerator.Serialize(v2FpB));
        cmd.ExecuteNonQuery();
    }

    var migratedRepo = new ProfileRepository(fpModeRoot);
    var migratedFull = migratedRepo.GetDeviceFingerprint(idEnabled)!;
    var migratedOff = migratedRepo.GetDeviceFingerprint(idDisabled)!;
    Check(migratedFull is { Mode: FingerprintIsolationMode.FullDeterministic, Enabled: true } &&
          migratedOff is { Mode: FingerprintIsolationMode.Off, Enabled: false });

    var defFull = migratedRepo.GetBySlug("v2-full")!;
    var switchedClean = migratedRepo.SetDeviceFingerprintMode(defFull, FingerprintIsolationMode.CdpOnlyClean);
    Check(switchedClean is { Mode: FingerprintIsolationMode.CdpOnlyClean, Enabled: true });
    Check(new ProfileRepository(fpModeRoot).GetDeviceFingerprint(idEnabled) is { Mode: FingerprintIsolationMode.CdpOnlyClean, Enabled: true });
}
finally
{
    try { if (Directory.Exists(fpModeRoot)) Directory.Delete(fpModeRoot, true); } catch { }
}

// Auto-geo JSON mapping + proxy geo resolver + exact upstream error reporting checks.
var ipwhoSample = "{\"ip\":\"198.51.100.24\",\"success\":true,\"country_code\":\"RS\",\"latitude\":44.7866,\"longitude\":20.4489,\"timezone\":{\"id\":\"Europe/Belgrade\"}}"u8;
Check(ProxyGeoMapper.TryParseGeoResponse(ipwhoSample, out var geoIp, out var geoCountry, out var geoQa, out _) &&
      geoIp == "198.51.100.24" &&
      geoCountry == "RS" &&
      geoQa is { QaTimezoneId: "Europe/Belgrade", QaLocale: "sr-RS" or "sr-Latn-RS" } &&
      geoQa.QaAcceptLanguage!.StartsWith(geoQa.QaLocale!, StringComparison.OrdinalIgnoreCase));

var ipapiSample = "{\"ip\":\"203.0.113.9\",\"country_code\":\"DE\",\"timezone\":\"Europe/Berlin\",\"languages\":\"de-DE,de\"}"u8;
Check(ProxyGeoMapper.TryParseGeoResponse(ipapiSample, out var deIp, out var deCountry, out var deQa, out _) &&
      deIp == "203.0.113.9" && deCountry == "DE" &&
      deQa is { QaTimezoneId: "Europe/Berlin", QaLocale: "de-DE", QaAcceptLanguage: "de-DE,de;q=0.9" });

// Exact upstream HTTP 407 invalid-credentials & 502 Bad Gateway reporting on LoopbackProxyGateway.
using (var fake407Proxy = new TcpListener(IPAddress.Loopback, 0))
{
    fake407Proxy.Start();
    var p407 = ((IPEndPoint)fake407Proxy.LocalEndpoint).Port;
    var serve407 = Task.Run(async () =>
    {
        using var c = await fake407Proxy.AcceptTcpClientAsync();
        var s = c.GetStream();
        var buf = new byte[512];
        _ = await s.ReadAsync(buf);
        await s.WriteAsync("HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"up\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
    });
    await using var gw = LoopbackProxyGateway.StartStandardProfile();
    using var badCreds = new Socks5FixtureCredentials("user1"u8.ToArray(), "wrongpass"u8.ToArray());
    gw.SwitchToUpstream(ProxyProtocol.Http, new IPEndPoint(IPAddress.Loopback, p407), badCreds);
    using (var browserClient = new TcpClient())
    {
        await browserClient.ConnectAsync(IPAddress.Loopback, gw.Endpoint.Port);
        await browserClient.GetStream().WriteAsync("CONNECT target.example:443 HTTP/1.1\r\nHost: target.example:443\r\n\r\n"u8.ToArray());
        var respBuf = new byte[256];
        _ = await browserClient.GetStream().ReadAsync(respBuf);
    }
    await serve407;
    Check(gw.LastUpstreamError is not null &&
          gw.LastUpstreamError.Contains("HTTP 407", StringComparison.Ordinal) &&
          gw.LastUpstreamError.Contains("invalid-credentials", StringComparison.Ordinal) &&
          !gw.LastUpstreamError.Contains("wrongpass", StringComparison.Ordinal));
}

// Smart omnibox URL vs. search query resolution & per-profile session tab restore / bookmark / download store isolation checks.
Check(AddressInputResolver.Resolve("example.com/study?id=7", "duckduckgo") ==
      new AddressResolution(AddressInputKind.Navigation, "https://example.com/study?id=7"));
Check(AddressInputResolver.Resolve("127.0.0.1:8080/local", "duckduckgo") ==
      new AddressResolution(AddressInputKind.Navigation, "http://127.0.0.1:8080/local"));
Check(AddressInputResolver.Resolve("best regional qa tools", "duckduckgo") ==
      new AddressResolution(AddressInputKind.Search, "https://duckduckgo.com/?q=best%20regional%20qa%20tools"));
Check(AddressInputResolver.Resolve("best regional qa tools", "google") ==
      new AddressResolution(AddressInputKind.Search, "https://www.google.com/search?q=best%20regional%20qa%20tools"));
Check(AddressInputResolver.Resolve("javascript:alert(1)", "duckduckgo").Kind == AddressInputKind.Rejected);

var chromeStoreRoot = Path.Combine(Path.GetTempPath(), "aegis-chrome-stores-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(chromeStoreRoot);
try
{
    var profDirA = BrowserPolicy.ProfilePath(chromeStoreRoot, "chrome-a");
    var profDirB = BrowserPolicy.ProfilePath(chromeStoreRoot, "chrome-b");
    Directory.CreateDirectory(profDirA);
    Directory.CreateDirectory(profDirB);

    var sessA = new ProfileSessionTabStore(profDirA);
    var sessB = new ProfileSessionTabStore(profDirB);
    Check(!sessA.Load().RestorePreviousTabs && sessA.Load().ShowBookmarksBar);

    sessA.Save(new BrowserUiSessionState(
        ShowBookmarksBar: true,
        RestorePreviousTabs: true,
        OpenTabUrls:
        [
            "https://portal.example.org/survey?pid=99&access_token=topsecret#frag",
            "javascript:void(0)",
            BrowserPolicy.DiagnosticsUrl,
            "https://second.example.org/done"
        ],
        ActiveTabIndex: 3));

    var loadedSessA = sessA.Load();
    Check(loadedSessA.RestorePreviousTabs &&
          loadedSessA.OpenTabUrls!.SequenceEqual(["https://portal.example.org/survey?pid=99", "https://second.example.org/done"]) &&
          loadedSessA.ActiveTabIndex == 1);
    Check(!File.ReadAllText(Path.Combine(profDirA, "browser-ui-session.json")).Contains("topsecret", StringComparison.Ordinal));
    Check(!sessB.Load().RestorePreviousTabs && sessB.Load().OpenTabUrls!.Count == 0);

    sessA.Save(loadedSessA, allowTabPersistence: false);
    Check(sessA.Load().OpenTabUrls!.Count == 0);
}
finally
{
    if (Directory.Exists(chromeStoreRoot))
        Directory.Delete(chromeStoreRoot, true);
}

// Embedded WebView2 marker hiding, clean desktop brand strings, and full proxy geolocation sync (lat/lon + ~5000m accuracy) checks.
var generatedEdgeFp = DeviceFingerprintGenerator.CreateUnique([], enabled: true, mode: FingerprintIsolationMode.CdpOnlyClean);
Check(generatedEdgeFp.BrowserBrandName == "Microsoft Edge");
var generatedUa = generatedEdgeFp.BuildUserAgent(159);
var generatedLowBrands = generatedEdgeFp.BuildLowEntropyBrands(159);
var generatedFullBrands = generatedEdgeFp.BuildFullVersionBrands(159);
Check(!generatedUa.Contains("WebView2", StringComparison.OrdinalIgnoreCase) &&
      !generatedUa.Contains("AegisBrowser", StringComparison.OrdinalIgnoreCase) &&
      generatedLowBrands.All(b => !b.Brand.Contains("WebView2", StringComparison.OrdinalIgnoreCase) && !b.Brand.Contains("AegisBrowser", StringComparison.OrdinalIgnoreCase)) &&
      generatedFullBrands.All(b => !b.Brand.Contains("WebView2", StringComparison.OrdinalIgnoreCase) && !b.Brand.Contains("AegisBrowser", StringComparison.OrdinalIgnoreCase)));

var cleanHostUaOverride = DeviceFingerprintProtocol.BuildCleanDesktopUserAgentOverrideJson(159, "159.0.4402.55", "en-US,en");
Check(!cleanHostUaOverride.Contains("WebView2", StringComparison.OrdinalIgnoreCase) &&
      !cleanHostUaOverride.Contains("AegisBrowser", StringComparison.OrdinalIgnoreCase) &&
      cleanHostUaOverride.Contains("\"Microsoft Edge\"", StringComparison.Ordinal) &&
      cleanHostUaOverride.Contains("\"Chromium\"", StringComparison.Ordinal) &&
      cleanHostUaOverride.Contains("159.0.4402.55", StringComparison.Ordinal));

var sanitizedOffArgs = DeviceFingerprintProtocol.AppendBrowserArguments(proxiedBaseArgs, fpOff, "159.0.4402.55", sanitizeWebViewBrands: true) ?? "";
Check(sanitizedOffArgs.Contains("--disable-blink-features=AutomationControlled", StringComparison.Ordinal) &&
      sanitizedOffArgs.Contains("Edg/159.0.0.0", StringComparison.Ordinal) &&
      !sanitizedOffArgs.Contains("WebView2", StringComparison.OrdinalIgnoreCase) &&
      !sanitizedOffArgs.Contains("AegisBrowser", StringComparison.OrdinalIgnoreCase));

var hideMarkersScript = DeviceFingerprintProtocol.BuildHideWebViewMarkersScript();
Check(hideMarkersScript.Contains("aegis-diagnostics.invalid", StringComparison.Ordinal) &&
      hideMarkersScript.Contains("delete ch.webview", StringComparison.Ordinal));

var usGeoPayload = "{\"ip\":\"198.51.100.210\",\"success\":true,\"country_code\":\"US\",\"city\":\"Los Angeles\",\"latitude\":34.0522,\"longitude\":-118.2437,\"timezone\":{\"id\":\"America/Los_Angeles\"}}"u8;
Check(ProxyGeoMapper.TryParseGeoResponse(usGeoPayload, out var parsedUsIp, out var parsedUsCc, out var parsedUsQa, out var geoErr) &&
      string.IsNullOrEmpty(geoErr) &&
      parsedUsIp == "198.51.100.210" &&
      parsedUsCc == "US" &&
      parsedUsQa is
      {
          QaTimezoneId: "America/Los_Angeles",
          QaLocale: "en-US",
          QaAcceptLanguage: "en-US,en;q=0.9",
          QaLatitude: 34.0522,
          QaLongitude: -118.2437,
          QaAccuracyMeters: 5000.0
      });

var geoPersistDir = Path.Combine(Path.GetTempPath(), "aegis-geo-coords-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(geoPersistDir);
try
{
    var qaStore = new QaRegionalSettingsStore(geoPersistDir);
    qaStore.Save(parsedUsQa!);
    var reloadedUsQa = qaStore.Load();
    Check(reloadedUsQa.QaLatitude == 34.0522 &&
          reloadedUsQa.QaLongitude == -118.2437 &&
          reloadedUsQa.QaAccuracyMeters == 5000.0);

    var syncedCdpCalls = QaCdpProtocol.MainFrameOverrides(reloadedUsQa, sanitizeWebViewBrands: true, majorVersion: 159, liveBrowserVersion: "159.0.4402.55");
    var geoOverrideCall = syncedCdpCalls.Single(c => c.Method == "Emulation.setGeolocationOverride");
    using var geoDoc = System.Text.Json.JsonDocument.Parse(geoOverrideCall.Parameters);
    Check(Math.Abs(geoDoc.RootElement.GetProperty("latitude").GetDouble() - 34.0522) < 0.0001 &&
          Math.Abs(geoDoc.RootElement.GetProperty("longitude").GetDouble() - (-118.2437)) < 0.0001 &&
          geoDoc.RootElement.GetProperty("accuracy").GetInt32() == 5000);

    Check(!ProxyGeoMapper.NeedsRegionalSyncUpdate(reloadedUsQa, parsedUsQa!, "US"));
    Check(ProxyGeoMapper.NeedsRegionalSyncUpdate(new QaRegionalSettings { QaTimezoneId = "Europe/Belgrade", QaLocale = "sr-RS", QaAcceptLanguage = "sr-RS,sr;q=0.9" }, parsedUsQa!, "US"));
}
finally
{
    if (Directory.Exists(geoPersistDir))
        Directory.Delete(geoPersistDir, true);
}

// Subframe/OOPIF CDP overrides omit top-level-only Emulation.setDeviceMetricsOverride & Emulation.setAutomationOverride,
// and worklet/"other" attached targets resume cleanly without sending unsupported frame Emulation commands.
{
    var subframeCleanCalls = QaCdpProtocol.SubframeOverrides(cleanQa, "Mozilla/5.0 Chrome/159.0.0.0", fpClean, 159);
    Check(!subframeCleanCalls.Any(c => c.Method == "Emulation.setDeviceMetricsOverride") &&
          !subframeCleanCalls.Any(c => c.Method == "Emulation.setAutomationOverride") &&
          subframeCleanCalls.Any(c => c.Method == "Emulation.setTimezoneOverride") &&
          subframeCleanCalls.Any(c => c.Method == "Emulation.setUserAgentOverride") &&
          subframeCleanCalls.Any(c => c.Method == "Emulation.setHardwareConcurrencyOverride"));

    var attachedCalls = new List<string>();
    Task RecordAttached(string? session, string method, string _)
    {
        attachedCalls.Add($"{session}:{method}");
        return Task.CompletedTask;
    }

    await QaCdpProtocol.ConfigureAttachedTargetAsync(cleanQa, "oopif-1", "iframe", true, RecordAttached, deviceFingerprint: fpClean, majorVersion: 159);
    Check(!attachedCalls.Any(c => c.Contains("setDeviceMetricsOverride", StringComparison.Ordinal)) &&
          !attachedCalls.Any(c => c.Contains("setAutomationOverride", StringComparison.Ordinal)) &&
          attachedCalls[^1] == "oopif-1:Runtime.runIfWaitingForDebugger");

    attachedCalls.Clear();
    await QaCdpProtocol.ConfigureAttachedTargetAsync(cleanQa, "worklet-1", "auction_worklet", true, RecordAttached, deviceFingerprint: fpFull, majorVersion: 159);
    Check(attachedCalls.SequenceEqual(["worklet-1:Runtime.runIfWaitingForDebugger"]));
}

// ProfileDiagnosticsLogger structured logging & token redaction checks.
var diagLogDir = Path.Combine(Path.GetTempPath(), "aegis-diag-log-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(diagLogDir);
try
{
    var diagLogger = new ProfileDiagnosticsLogger(diagLogDir);
    _ = diagLogger.LogProcessFailed("RenderProcessExited", "Crashed", -1073741819, "https://user:pass@ups.surveyrouter.com/step?sid=99&token=secret123", "Renderer", "AutoReload");
    _ = diagLogger.LogWindowCloseBlocked("https://ups.surveyrouter.com/disqualify?access_token=tok999", "main-tab");
    var logContent = diagLogger.ReadLogText();
    Check(File.Exists(diagLogger.FilePath) &&
          logContent.Contains("[ProcessFailed] kind=RenderProcessExited reason=Crashed exitCode=-1073741819 url=https://ups.surveyrouter.com/step?sid=99&token=[REDACTED]", StringComparison.Ordinal) &&
          logContent.Contains("recovery=AutoReload", StringComparison.Ordinal) &&
          logContent.Contains("[WindowCloseBlocked] tab=main-tab url=https://ups.surveyrouter.com/disqualify?access_token=[REDACTED]", StringComparison.Ordinal) &&
          !logContent.Contains("secret123", StringComparison.Ordinal) &&
          !logContent.Contains("tok999", StringComparison.Ordinal) &&
          !logContent.Contains("user:pass", StringComparison.Ordinal));
}
finally
{
    if (Directory.Exists(diagLogDir))
        Directory.Delete(diagLogDir, true);
}

// ProfileFreshCloner: clones Proxy (+ re-encrypted DPAPI credentials), Regional QA, Privacy, Search, and Fingerprint
// into a brand-new profile with zero cookies/storage or stale user-data files.
var cloneRoot = Path.Combine(Path.GetTempPath(), "aegis-fresh-clone-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(cloneRoot);
try
{
    var cloneProfileRepo = new ProfileRepository(cloneRoot);
    var cloneProxyRepo = new ProxyRepository(cloneRoot);
    var cloneVault = new ProxyCredentialVault(cloneRoot);
    var cloneProxyEditor = new ProxyConfigurationEditor(cloneRoot, cloneProxyRepo, cloneVault);
    var cloner = new ProfileFreshCloner(cloneRoot, cloneProfileRepo, cloneProxyRepo, cloneVault);

    var srcDef = cloneProfileRepo.Create(new ProfileDraft("us-east-1", "US East 1", "Survey profile", ["us", "tier1"], ["Surveys"]));
    var srcPath = BrowserPolicy.ProfilePath(cloneRoot, srcDef.Slug);
    var srcPrivacy = new PrivacyConfiguration { Mode = PrivacyMode.WebCompatibility }.Effective();
    var srcSearch = new SearchSettings("brave");
    var srcQa = new QaRegionalSettings
    {
        QaTimezoneId = "America/New_York",
        QaLocale = "en-US",
        QaAcceptLanguage = "en-US,en;q=0.9",
        QaLatitude = 40.7128,
        QaLongitude = -74.0060,
        QaAccuracyMeters = 5000.0
    };
    new PrivacySettingsStore(srcPath).Save(srcPrivacy);
    new SearchSettingsStore(srcPath).Save(srcSearch);
    new QaRegionalSettingsStore(srcPath).Save(srcQa);
    var srcFp = cloneProfileRepo.SetDeviceFingerprintMode(srcDef, FingerprintIsolationMode.CdpOnlyClean);
    var savedSrcProxy = cloneProxyEditor.Save(
        srcDef,
        new ProxyDraft(ProxyProtocol.Socks5, "198.51.100.40", 1080, true, Guid.NewGuid(), "US Socks", true),
        0,
        new ProxyCredentials("survey_user", "survey_secret_pw")).Configuration;

    // Seed fake browser cookies/webview2-data in source profile to prove fresh clone gets zero old storage.
    var srcWvDir = Path.Combine(srcPath, WebView2ProfilePaths.ProfileSubdirectoryName, "Default", "Network");
    Directory.CreateDirectory(srcWvDir);
    File.WriteAllText(Path.Combine(srcWvDir, "Cookies"), "stale-cookie-db");

    var suggested1 = cloner.SuggestFreshSlug(srcDef.Slug);
    Check(suggested1 == "us-east-1-fresh");
    var clonedDef = cloner.CloneAsFreshProfile(srcDef, suggested1, "US East 1 (Fresh)");
    var suggested2 = cloner.SuggestFreshSlug(srcDef.Slug);
    Check(suggested2 == "us-east-1-fresh-2");

    var clonedPath = BrowserPolicy.ProfilePath(cloneRoot, clonedDef.Slug);
    Check(clonedDef.Id != srcDef.Id &&
          clonedDef.Slug == "us-east-1-fresh" &&
          clonedDef.Tags.SequenceEqual(srcDef.Tags) &&
          clonedDef.Folders.SequenceEqual(srcDef.Folders) &&
          !Directory.Exists(Path.Combine(clonedPath, WebView2ProfilePaths.ProfileSubdirectoryName)));

    var clonedPrivacy = new PrivacySettingsStore(clonedPath).Load();
    var clonedSearch = new SearchSettingsStore(clonedPath).Load();
    var clonedQa = new QaRegionalSettingsStore(clonedPath).Load();
    var clonedFp = cloneProfileRepo.GetDeviceFingerprint(clonedDef.Id);
    var clonedProxy = cloneProxyEditor.Load(clonedDef);
    Check(clonedPrivacy.Mode == PrivacyMode.WebCompatibility &&
          clonedSearch.EngineId == "brave" &&
          clonedQa == srcQa &&
          clonedFp is not null &&
          DeviceFingerprintGenerator.Serialize(clonedFp) == DeviceFingerprintGenerator.Serialize(srcFp) &&
          clonedProxy is not null &&
          clonedProxy.Settings.Protocol == ProxyProtocol.Socks5 &&
          clonedProxy.Settings.Host == "198.51.100.40" &&
          clonedProxy.Settings.Port == 1080 &&
          clonedProxy.Settings.AuthenticationRequired &&
          clonedProxy.Settings.CredentialId != savedSrcProxy.Settings.CredentialId);

    var clonedCreds = cloneVault.Read(clonedDef.Id, clonedProxy!.Settings.CredentialId!.Value);
    Check(clonedCreds.Username == "survey_user" && clonedCreds.Password == "survey_secret_pw");
}
finally
{
    if (Directory.Exists(cloneRoot))
        Directory.Delete(cloneRoot, true);
}

// Transient upstream HTTP 502 / 407 proxy error auto-clears on LoopbackProxyGateway once a subsequent request succeeds.
using (var transientUpstream = new TcpListener(IPAddress.Loopback, 0))
{
    transientUpstream.Start();
    var upPort = ((IPEndPoint)transientUpstream.LocalEndpoint).Port;
    var reqIndex = 0;
    var upstreamServeTask = Task.Run(async () =>
    {
        for (var turn = 0; turn < 2; turn++)
        {
            using var peer = await transientUpstream.AcceptTcpClientAsync();
            var ps = peer.GetStream();
            var buf = new byte[1024];
            _ = await ps.ReadAsync(buf);
            if (Interlocked.Increment(ref reqIndex) == 1)
                await ps.WriteAsync("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
            else
                await ps.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"u8.ToArray());
        }
    });

    await using var transGw = LoopbackProxyGateway.StartStandardProfile();
    var transitions = 0;
    transGw.UpstreamErrorStateChanged += () => Interlocked.Increment(ref transitions);
    transGw.SwitchToUpstream(ProxyProtocol.Http, new IPEndPoint(IPAddress.Loopback, upPort));

    using (var c1 = new TcpClient())
    {
        await c1.ConnectAsync(IPAddress.Loopback, transGw.Endpoint.Port);
        var s1 = c1.GetStream();
        await s1.WriteAsync("GET http://probe.invalid/first HTTP/1.1\r\nHost: probe.invalid\r\nConnection: close\r\n\r\n"u8.ToArray());
        var r1 = new byte[256];
        _ = await s1.ReadAsync(r1);
    }
    Check(!string.IsNullOrWhiteSpace(transGw.LastUpstreamError) &&
          transGw.LastUpstreamError!.Contains("502", StringComparison.Ordinal));

    using (var c2 = new TcpClient())
    {
        await c2.ConnectAsync(IPAddress.Loopback, transGw.Endpoint.Port);
        var s2 = c2.GetStream();
        await s2.WriteAsync("GET http://probe.invalid/second HTTP/1.1\r\nHost: probe.invalid\r\nConnection: close\r\n\r\n"u8.ToArray());
        var r2 = new byte[256];
        _ = await s2.ReadAsync(r2);
    }
    await upstreamServeTask;
    Check(transGw.LastUpstreamError is null && transitions >= 2);
}

// 1. LoopbackProxyGateway Header Hygiene & Native Chromium Header-Order Preservation:
{
    const string rawChromiumGet =
        "GET http://survey.example.com/entry HTTP/1.1\r\n" +
        "Host: survey.example.com\r\n" +
        "Proxy-Connection: keep-alive\r\n" +
        "Connection: keep-alive\r\n" +
        "Proxy-Authorization: Basic c2VjcmV0\r\n" +
        "Sec-CH-UA: \"Not/A)Brand\";v=\"8\", \"Chromium\";v=\"159\", \"Microsoft Edge\";v=\"159\"\r\n" +
        "Sec-CH-UA-Mobile: ?0\r\n" +
        "Sec-CH-UA-Platform: \"Windows\"\r\n" +
        "X-Forwarded-For: 10.0.0.42\r\n" +
        "Via: 1.1 local-hop\r\n" +
        "Forwarded: for=10.0.0.42;proto=http\r\n" +
        "X-Real-IP: 192.168.1.25\r\n" +
        "Upgrade-Insecure-Requests: 1\r\n" +
        "User-Agent: Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/159.0.0.0 Safari/537.36 Edg/159.0.0.0\r\n" +
        "Accept: text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8\r\n" +
        "Accept-Language: en-US,en;q=0.9\r\n\r\n";

    var sanitizedGet = LoopbackProxyGateway.SanitizeOutboundHeaderBlock(rawChromiumGet, isConnect: false, isUpgrade: false);
    Check(!sanitizedGet.Contains("Proxy-Connection:", StringComparison.OrdinalIgnoreCase) &&
          !sanitizedGet.Contains("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase) &&
          !sanitizedGet.Contains("X-Forwarded-For:", StringComparison.OrdinalIgnoreCase) &&
          !sanitizedGet.Contains("Via:", StringComparison.OrdinalIgnoreCase) &&
          !sanitizedGet.Contains("Forwarded:", StringComparison.OrdinalIgnoreCase) &&
          !sanitizedGet.Contains("X-Real-IP:", StringComparison.OrdinalIgnoreCase) &&
          !sanitizedGet.Contains("AegisBrowser", StringComparison.OrdinalIgnoreCase));

    var sanitizedLines = sanitizedGet.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    var headerOrder = sanitizedLines.Skip(1).Select(l => l[..l.IndexOf(':')]).ToArray();
    Check(headerOrder.SequenceEqual([
        "Host",
        "Connection",
        "Sec-CH-UA",
        "Sec-CH-UA-Mobile",
        "Sec-CH-UA-Platform",
        "Upgrade-Insecure-Requests",
        "User-Agent",
        "Accept",
        "Accept-Language"
    ]));

    const string rawConnect =
        "CONNECT ups.surveyrouter.com:443 HTTP/1.1\r\n" +
        "Host: ups.surveyrouter.com:443\r\n" +
        "Proxy-Connection: keep-alive\r\n" +
        "X-Forwarded-For: 192.168.1.9\r\n" +
        "Via: 1.1 hop\r\n" +
        "Forwarded: for=192.168.1.9\r\n" +
        "X-Real-IP: 192.168.1.9\r\n" +
        "User-Agent: Mozilla/5.0 Chrome/159.0.0.0 Edg/159.0.0.0\r\n\r\n";
    var sanitizedConnect = LoopbackProxyGateway.SanitizeOutboundHeaderBlock(rawConnect, isConnect: true, isUpgrade: false);
    Check(!sanitizedConnect.Contains("Proxy-Connection:", StringComparison.OrdinalIgnoreCase) &&
          !sanitizedConnect.Contains("X-Forwarded-For:", StringComparison.OrdinalIgnoreCase) &&
          !sanitizedConnect.Contains("Via:", StringComparison.OrdinalIgnoreCase) &&
          !sanitizedConnect.Contains("Forwarded:", StringComparison.OrdinalIgnoreCase) &&
          !sanitizedConnect.Contains("X-Real-IP:", StringComparison.OrdinalIgnoreCase) &&
          !sanitizedConnect.Contains("Connection: close", StringComparison.OrdinalIgnoreCase));

    // Live TCP forwarding audit through LoopbackProxyGateway (both HTTP GET and CONNECT):
    using var captureUpstream = new TcpListener(IPAddress.Loopback, 0);
    captureUpstream.Start();
    var capPort = ((IPEndPoint)captureUpstream.LocalEndpoint).Port;
    var capturedHeaders = new List<string>();
    var capServeTask = Task.Run(async () =>
    {
        for (var i = 0; i < 2; i++)
        {
            using var peer = await captureUpstream.AcceptTcpClientAsync();
            var ps = peer.GetStream();
            var buf = new List<byte>();
            var b = new byte[1];
            while (await ps.ReadAsync(b) == 1)
            {
                buf.Add(b[0]);
                var n = buf.Count;
                if (n >= 4 && buf[n - 4] == 13 && buf[n - 3] == 10 && buf[n - 2] == 13 && buf[n - 1] == 10)
                    break;
            }
            var text = System.Text.Encoding.ASCII.GetString(buf.ToArray());
            lock (capturedHeaders) capturedHeaders.Add(text);
            if (text.StartsWith("CONNECT ", StringComparison.Ordinal))
                await ps.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray());
            else
                await ps.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"u8.ToArray());
        }
    });

    await using var hygieneGw = LoopbackProxyGateway.StartStandardProfile();
    hygieneGw.SwitchToUpstream(ProxyProtocol.Http, new IPEndPoint(IPAddress.Loopback, capPort));
    using (var cli1 = new TcpClient())
    {
        await cli1.ConnectAsync(IPAddress.Loopback, hygieneGw.Endpoint.Port);
        await cli1.GetStream().WriteAsync(System.Text.Encoding.ASCII.GetBytes(rawChromiumGet));
        var rb = new byte[256];
        _ = await cli1.GetStream().ReadAsync(rb);
    }
    using (var cli2 = new TcpClient())
    {
        await cli2.ConnectAsync(IPAddress.Loopback, hygieneGw.Endpoint.Port);
        await cli2.GetStream().WriteAsync(System.Text.Encoding.ASCII.GetBytes(rawConnect));
        var rb = new byte[256];
        _ = await cli2.GetStream().ReadAsync(rb);
    }
    await capServeTask;
    Check(capturedHeaders.Count == 2 &&
          capturedHeaders.All(h =>
              !h.Contains("Proxy-Connection:", StringComparison.OrdinalIgnoreCase) &&
              !h.Contains("X-Forwarded-For:", StringComparison.OrdinalIgnoreCase) &&
              !h.Contains("Via:", StringComparison.OrdinalIgnoreCase) &&
              !h.Contains("Forwarded:", StringComparison.OrdinalIgnoreCase) &&
              !h.Contains("X-Real-IP:", StringComparison.OrdinalIgnoreCase) &&
              !h.Contains("AegisBrowser", StringComparison.OrdinalIgnoreCase)));
}

// 2. Strict WebRTC IP-Leak Lockdown & CDP Stealth (no Runtime.enable, Emulation.setAutomationOverride in Off mode):
{
    var webrtcArgs = WebView2ParityPolicy.BuildBrowserArguments(compatCfg, 34567) ?? "";
    Check(webrtcArgs.Contains("--force-webrtc-ip-handling-policy=disable_non_proxied_udp", StringComparison.Ordinal) &&
          webrtcArgs.Contains("--enforce-webrtc-ip-permission-check", StringComparison.Ordinal) &&
          CountSwitch(webrtcArgs, "--force-webrtc-ip-handling-policy=") == 1 &&
          CountSwitch(webrtcArgs, "--enforce-webrtc-ip-permission-check") == 1);

    var offModeStealthCalls = QaCdpProtocol.MainFrameOverrides(
        new QaRegionalSettings { QaTimezoneId = "America/New_York", QaLocale = "en-US", QaAcceptLanguage = "en-US,en;q=0.9" },
        sanitizeWebViewBrands: true,
        majorVersion: 159,
        liveBrowserVersion: "159.0.4402.72");
    Check(offModeStealthCalls.Any(c => c.Method == "Emulation.setAutomationOverride" && c.Parameters == "{\"enabled\":false}") &&
          !offModeStealthCalls.Any(c => c.Method == "Runtime.enable") &&
          !QaCdpProtocol.SubframeOverrides(cleanQa, "Mozilla/5.0", fpFull, 159, sanitizeWebViewBrands: true).Any(c => c.Method == "Runtime.enable") &&
          !QaCdpProtocol.WorkerOverrides(cleanQa, "Mozilla/5.0", fpFull, 159, sanitizeWebViewBrands: true).Any(c => c.Method == "Runtime.enable"));

    var secCh = DeviceFingerprintProtocol.BuildCleanSecChUaHeader(159);
    var secChFull = DeviceFingerprintProtocol.BuildCleanSecChUaFullVersionListHeader(159, "159.0.4402.72");
    Check(!secCh.Contains("WebView", StringComparison.OrdinalIgnoreCase) &&
          !secCh.Contains("Headless", StringComparison.OrdinalIgnoreCase) &&
          secCh.Contains("\"Microsoft Edge\";v=\"159\"", StringComparison.Ordinal) &&
          secChFull.Contains("\"Microsoft Edge\";v=\"159.0.4402.72\"", StringComparison.Ordinal));
}

// 3. Pre-Flight Leak & Latency Evaluator (clean PASS, transparent header FAIL, region mismatch FAIL, high RTT WARN, default profile WARN):
{
    var activeProxy = ProfileProxyStatus.ActiveUpstream(ProxyProtocol.Http, "198.51.100.10", 8080);
    var sampleDraft = new ProxyDraft(ProxyProtocol.Http, "198.51.100.10", 8080, false, null, "US Exit", true);
    var usQa = ProxyGeoMapper.BuildRegionalSettings("America/New_York", "US", "en-US", 40.7128, -74.0060, 5000.0);
    var fastUsGeo = new ProxyGeoLocationResult(
        ProxyProtocol.Http,
        ProxyTransportOutcome.Connected,
        DateTimeOffset.UtcNow,
        TimeSpan.FromMilliseconds(62),
        "198.51.100.210",
        "US",
        usQa,
        "Connected");
    var cleanEcho = new ProxyHeaderEchoResult(
        ProxyProtocol.Http,
        ProxyTransportOutcome.Connected,
        DateTimeOffset.UtcNow,
        TimeSpan.FromMilliseconds(65),
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Host"] = "httpbin.org", ["User-Agent"] = "Mozilla/5.0" },
        Array.Empty<string>(),
        "Connected");

    // (a) Dedicated clean profile -> PASS
    var passReport = ProxyPreflightLeakEvaluator.Evaluate("survey-us-01", activeProxy, sampleDraft, usQa, fastUsGeo, cleanEcho);
    Check(passReport.OverallSeverity == PreflightCheckSeverity.Pass &&
          passReport.RoundTripLatencyMs == 62 &&
          passReport.StatusBarBadgeText.Contains("PASS", StringComparison.Ordinal));

    // (b) Transparent proxy exposing Via & X-Forwarded-For -> FAIL: Upstream proxy exposes Via/X-Forwarded-For
    const string leakingJson = "{\"headers\":{\"Host\":\"httpbin.org\",\"Via\":\"1.1 squid-proxy\",\"X-Forwarded-For\":\"203.0.113.5\"}}";
    Check(ProxyPreflightLeakEvaluator.TryParseHeaderEchoResponse(
              System.Text.Encoding.UTF8.GetBytes(leakingJson),
              out _,
              out var parsedLeaks,
              out _) &&
          parsedLeaks.Count == 2);
    var leakingEcho = cleanEcho with { LeakedProxyHeaders = parsedLeaks };
    var headerFailReport = ProxyPreflightLeakEvaluator.Evaluate("survey-us-01", activeProxy, sampleDraft, usQa, fastUsGeo, leakingEcho);
    Check(headerFailReport.OverallSeverity == PreflightCheckSeverity.Fail &&
          headerFailReport.Findings.Any(f => f.Message.Contains("FAIL: Upstream proxy exposes Via/X-Forwarded-For", StringComparison.Ordinal)));

    // (c) Region mismatch (US proxy vs DE browser settings) -> FAIL: Proxy country != browser region
    var mismatchDeQa = ProxyGeoMapper.BuildRegionalSettings("Europe/Berlin", "DE", "de-DE", 52.52, 13.405, 5000.0);
    var regionFailReport = ProxyPreflightLeakEvaluator.Evaluate("survey-us-01", activeProxy, sampleDraft, mismatchDeQa, fastUsGeo, cleanEcho);
    Check(regionFailReport.OverallSeverity == PreflightCheckSeverity.Fail &&
          regionFailReport.Findings.Any(f => f.Message.Contains("FAIL: Proxy country != browser region", StringComparison.Ordinal)));

    // (d) High RTT (>180ms) -> WARN: High RTT (>180ms) — consider a same-country VPS/RDP
    var highRttGeo = fastUsGeo with { Elapsed = TimeSpan.FromMilliseconds(265) };
    var highRttReport = ProxyPreflightLeakEvaluator.Evaluate("survey-us-01", activeProxy, sampleDraft, usQa, highRttGeo, cleanEcho);
    Check(highRttReport.OverallSeverity == PreflightCheckSeverity.Warn &&
          highRttReport.Findings.Any(f => f.Message.Contains("WARN: High RTT (>180ms) — consider a same-country VPS/RDP", StringComparison.Ordinal)));

    // (e) Active 'default' profile -> WARN: Using default profile — clone a fresh profile before opening surveys
    var defaultWarnReport = ProxyPreflightLeakEvaluator.Evaluate("default", activeProxy, sampleDraft, usQa, fastUsGeo, cleanEcho);
    Check(defaultWarnReport.OverallSeverity == PreflightCheckSeverity.Warn &&
          defaultWarnReport.Findings.Any(f => f.Message.Contains("WARN: Using default profile — clone a fresh profile before opening surveys", StringComparison.Ordinal)));
}

Console.WriteLine($"PROXY_STATE_CHECKS={count}");
