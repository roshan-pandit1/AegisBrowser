using AegisBrowser.Core;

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

Console.WriteLine($"PROXY_STATE_CHECKS={count}");
