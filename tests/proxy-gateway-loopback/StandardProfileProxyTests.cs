using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AegisBrowser;
using AegisBrowser.Core;
using WinForms = System.Windows.Forms;

internal static class StandardProfileProxyTests
{
    public static async Task<int> RunAllAsync(Action<bool, string> check)
    {
        var startChecks = 0;
        void LocalCheck(bool condition, string description)
        {
            check(condition, description);
            startChecks++;
        }

        var testRoot = Path.Combine(Path.GetTempPath(), "aegis-standard-proxy-suite-" + Guid.NewGuid().ToString("N"));
        var profilesRoot = Path.Combine(testRoot, "profiles");
        Directory.CreateDirectory(profilesRoot);

        try
        {
            await VerifySavedProxyStartupAndSafetyAsync(profilesRoot, LocalCheck);
            await VerifyDpapiCredentialsAndHotSwapAsync(profilesRoot, LocalCheck);
            await VerifyTransportTesterAndGuiRealTimeUpdatesAsync(profilesRoot, LocalCheck);
        }
        finally
        {
            try { if (Directory.Exists(testRoot)) Directory.Delete(testRoot, true); }
            catch (IOException) { }
        }

        return startChecks;
    }

    private static async Task VerifySavedProxyStartupAndSafetyAsync(string root, Action<bool, string> check)
    {
        var profiles = new ProfileRepository(root);
        var proxyRepo = new ProxyRepository(root);
        var vault = new ProxyCredentialVault(root);

        var httpProfile = profiles.Create("saved-http-launch");
        var socksProfile = profiles.Create("saved-socks5h-launch");
        var directProfile = profiles.Create("saved-direct-launch");

        var probe = new StubLeaseProbe();
        var starter = new CountingChildStarter();
        using var supervisor = new ProfileProcessSupervisor(probe, starter);
        var dashboard = new ProfileDashboard(root, profiles, supervisor, proxyRepo);

        var httpCreds = new ProxyCredentials("http-user-" + Guid.NewGuid().ToString("N")[..8], "http-pass-" + Guid.NewGuid().ToString("N")[..12]);
        var socksCreds = new ProxyCredentials("socks-user-" + Guid.NewGuid().ToString("N")[..8], "socks-pass-" + Guid.NewGuid().ToString("N")[..12]);

        var editor = new ProxyConfigurationEditor(root, proxyRepo, vault);
        var savedHttp = editor.Save(
            httpProfile,
            new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", 18080, true, null, "HTTP upstream", true),
            0,
            httpCreds).Configuration;
        var savedSocks = editor.Save(
            socksProfile,
            new ProxyDraft(ProxyProtocol.Socks5, "proxy.example.test", 11080, true, null, "SOCKS5h upstream", true),
            0,
            socksCreds).Configuration;

        // Verify DPAPI encryption on disk excludes plaintext credentials.
        var dbBytes = File.ReadAllBytes(Path.Combine(root, ProxyRepository.DatabaseFileName));
        check(!Encoding.UTF8.GetString(dbBytes).Contains(httpCreds.Password, StringComparison.Ordinal) &&
              !Encoding.UTF8.GetString(dbBytes).Contains(socksCreds.Password, StringComparison.Ordinal),
            "SQLite proxy database excludes DPAPI plaintext credentials");
        foreach (var binFile in Directory.GetFiles(Path.Combine(root, ProxyCredentialVault.DirectoryName), "*.bin", SearchOption.AllDirectories))
        {
            var cipherText = Encoding.UTF8.GetString(File.ReadAllBytes(binFile));
            check(!cipherText.Contains(httpCreds.Username, StringComparison.Ordinal) &&
                  !cipherText.Contains(httpCreds.Password, StringComparison.Ordinal) &&
                  !cipherText.Contains(socksCreds.Username, StringComparison.Ordinal) &&
                  !cipherText.Contains(socksCreds.Password, StringComparison.Ordinal),
                "DPAPI credential ciphertext file excludes plaintext username and password");
        }

        // (a) Saved HTTP and SOCKS5h profiles inspect as StandardProxy, CanLaunch is true, Dashboard.Launch and EnsureRuntimeReady succeed without draft block.
        var inspected = proxyRepo.Inspect([httpProfile, socksProfile, directProfile]);
        check(inspected[httpProfile.Id] == SavedProxyState.StandardProxy &&
              inspected[socksProfile.Id] == SavedProxyState.StandardProxy &&
              inspected[directProfile.Id] == SavedProxyState.BrowserDefaults,
            "saved HTTP and SOCKS5h profiles inspect as StandardProxy rather than blocked RequiredDraft");

        var rows = dashboard.Load();
        var httpRow = rows.Single(r => r.Slug == httpProfile.Slug);
        var socksRow = rows.Single(r => r.Slug == socksProfile.Slug);
        check(httpRow.CanLaunch && socksRow.CanLaunch, "dashboard allows launching profiles with saved HTTP and SOCKS5h proxies");

        dashboard.Launch(httpRow);
        dashboard.Launch(socksRow);
        check(starter.LaunchedSlugs.Contains(httpProfile.Slug) && starter.LaunchedSlugs.Contains(socksProfile.Slug),
            "ProfileDashboard.Launch starts saved HTTP and SOCKS5h profiles without a draft block");

        using (var httpLease = new ProfileLease(BrowserPolicy.ProfilePath(root, httpProfile.Slug)))
        using (var socksLease = new ProfileLease(BrowserPolicy.ProfilePath(root, socksProfile.Slug)))
        {
            proxyRepo.EnsureRuntimeReady(httpProfile, httpLease);
            proxyRepo.EnsureRuntimeReady(socksProfile, socksLease);
            check(true, "ProxyRepository.EnsureRuntimeReady allows valid saved HTTP and SOCKS5h profiles with DPAPI credentials");

            // Release B OS-level containment gate remains disabled and untouched.
            var caps = ExperimentalProxyCapabilities.ForEngine(BrowserEngine.WebView2);
            var prep = ProtectedProxyPreparation.Prepare(root, httpProfile, httpLease);
            check(!caps.ProtectedBrowsingAuthorized && !prep.CanStartProtectedBrowsing && prep.ContainmentState == ProxyContainmentState.NotConfigured,
                "Release B OS-level WFP containment gate remains disabled and fail-closed");

            // Missing DPAPI credential file still fails closed at EnsureRuntimeReady.
            var brokenProfile = profiles.Create("missing-cred-profile");
            using var brokenLease = new ProfileLease(BrowserPolicy.ProfilePath(root, brokenProfile.Slug));
            proxyRepo.Save(brokenProfile, brokenLease,
                new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", 18081, true, Guid.NewGuid(), "", true), 0);
            var missingRejected = false;
            try { proxyRepo.EnsureRuntimeReady(brokenProfile, brokenLease); }
            catch (IOException) { missingRejected = true; }
            check(missingRejected, "saved proxy with missing DPAPI credential still fails closed at EnsureRuntimeReady");
        }

        // Verify startup gateway binding for saved HTTP and SOCKS5h profiles.
        await using var gateway = LoopbackProxyGateway.StartStandardProfile();
        var statusHttp = await gateway.ApplyProfileProxyAsync(savedHttp, httpProfile.Id, vault);
        check(statusHttp.IsActiveProxy && gateway.CurrentMode == GatewayRoutingMode.Upstream &&
              gateway.CurrentProtocol == ProxyProtocol.Http &&
              statusHttp.ProxyModeText.Contains("Standard application proxy — no OS kill switch", StringComparison.Ordinal),
            "saved HTTP profile binds directly to LoopbackProxyGateway in Standard application proxy mode");

        var statusSocks = await gateway.ApplyProfileProxyAsync(
            savedSocks,
            socksProfile.Id,
            vault,
            dnsResolver: (_, _) => Task.FromResult(new[] { IPAddress.Loopback }));
        check(statusSocks.IsActiveProxy && gateway.CurrentMode == GatewayRoutingMode.Upstream &&
              gateway.CurrentProtocol == ProxyProtocol.Socks5 &&
              statusSocks.ProxyModeText.Contains("SOCKS5h", StringComparison.Ordinal),
            "saved SOCKS5h hostname profile resolves and binds to LoopbackProxyGateway in Standard application proxy mode");
    }

    private static async Task VerifyDpapiCredentialsAndHotSwapAsync(string root, Action<bool, string> check)
    {
        var deadline = TimeSpan.FromSeconds(10);
        var profiles = new ProfileRepository(root);
        var proxyRepo = new ProxyRepository(root);
        var vault = new ProxyCredentialVault(root);

        var liveProfile = profiles.Create("hot-swap-live");
        var livePath = BrowserPolicy.ProfilePath(root, liveProfile.Slug);
        using var liveLease = new ProfileLease(livePath);
        var liveEditor = new HeldLeaseProxyConfigurationEditor(proxyRepo, vault, liveLease);

        var userHttpA = "dpapi-http-a-" + Guid.NewGuid().ToString("N")[..8];
        var passHttpA = "secret-http-a-" + Guid.NewGuid().ToString("N")[..12];
        var userSocksB = "dpapi-socks-b-" + Guid.NewGuid().ToString("N")[..8];
        var passSocksB = "secret-socks-b-" + Guid.NewGuid().ToString("N")[..12];
        var userHttpC = "dpapi-http-c-" + Guid.NewGuid().ToString("N")[..8];
        var passHttpC = "secret-http-c-" + Guid.NewGuid().ToString("N")[..12];

        await using var originDirect = new StandardOriginFixture("direct-origin");
        await using var originA = new StandardOriginFixture("origin-a", [userHttpA, passHttpA, userSocksB, passSocksB, userHttpC, passHttpC]);
        await using var originB = new StandardOriginFixture("origin-b", [userHttpA, passHttpA, userSocksB, passSocksB, userHttpC, passHttpC]);
        await using var originC = new StandardOriginFixture("origin-c", [userHttpA, passHttpA, userSocksB, passSocksB, userHttpC, passHttpC]);

        await using var httpProxyA = new StandardHttpProxyFixture(originA.Port, $"{userHttpA}:{passHttpA}");
        await using var socksProxyB = new StandardSocks5hFixture(originB.Port, userSocksB, passSocksB, "remote-socks-target.invalid");
        await using var httpProxyC = new StandardHttpProxyFixture(originC.Port, $"{userHttpC}:{passHttpC}");

        // Single long-lived per-profile gateway representing a running WebView2 session.
        await using var gateway = LoopbackProxyGateway.StartStandardProfile();
        var gatewayPort = gateway.Endpoint.Port;

        // 1. Before configuration is applied, gateway starts fail-closed (502, zero direct traffic).
        check(gateway.CurrentMode == GatewayRoutingMode.FailClosed, "standard profile gateway starts fail-closed prior to route initialization");
        var initialReply = await SendForwardGetAsync(gatewayPort, $"http://127.0.0.1:{originDirect.Port}/initial", $"127.0.0.1:{originDirect.Port}", deadline);
        check(initialReply.StartsWith("HTTP/1.1 502", StringComparison.Ordinal) && originDirect.RequestCount == 0,
            "initial fail-closed gateway blocks traffic with 502 without contacting origin");

        // 2. Apply Direct pass-through mode ("No saved proxy (browser defaults)").
        var directStatus = await gateway.ApplyProfileProxyAsync(null, liveProfile.Id, vault);
        check(directStatus.Mode == GatewayRoutingMode.Direct && directStatus.ProxyModeText == "Browser defaults",
            "unconfigured profile enters Direct pass-through mode");

        var directGet = await SendForwardGetAsync(gatewayPort, $"http://127.0.0.1:{originDirect.Port}/direct", $"127.0.0.1:{originDirect.Port}", deadline);
        check(directGet.Contains("200 OK", StringComparison.Ordinal) && directGet.Contains("direct-origin", StringComparison.Ordinal) &&
              originDirect.RequestCount == 1,
            "Direct pass-through mode forwards HTTP traffic transparently");

        // Self-loop protection in Direct mode.
        var selfLoopReply = await SendForwardGetAsync(gatewayPort, $"http://127.0.0.1:{gatewayPort}/loop", $"127.0.0.1:{gatewayPort}", deadline);
        check(selfLoopReply.StartsWith("HTTP/1.1 502", StringComparison.Ordinal), "Direct pass-through mode blocks proxy self-loop requests");

        // Open a persistent CONNECT tunnel in Direct mode to verify it is evicted when hot-swapping to a proxy.
        using var directTunnelClient = new TcpClient();
        await directTunnelClient.ConnectAsync(IPAddress.Loopback, gatewayPort).WaitAsync(deadline);
        await WriteAsciiAsync(directTunnelClient.GetStream(), $"CONNECT 127.0.0.1:{originDirect.Port} HTTP/1.1\r\nHost: 127.0.0.1:{originDirect.Port}\r\n\r\n");
        var directTunnelEstablished = await ReadHttpHeaderAsync(directTunnelClient.GetStream(), deadline);
        check(directTunnelEstablished.StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "Direct pass-through mode establishes CONNECT tunnel");

        // 3. Hot-swap Direct -> Authenticated HTTP Proxy A (using DPAPI-protected credentials).
        var configA = liveEditor.Save(
            liveProfile,
            new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", httpProxyA.Port, true, null, "Proxy A", true),
            0,
            new ProxyCredentials(userHttpA, passHttpA)).Configuration;
        var statusA = await gateway.ApplyProfileProxyAsync(configA, liveProfile.Id, vault);
        check(statusA.IsActiveProxy && gateway.CurrentUpstream?.Port == httpProxyA.Port,
            "hot-swap switches gateway from Direct to authenticated HTTP Upstream A");

        // Verify previous Direct CONNECT tunnel is closed immediately on hot-swap.
        var tunnelProbeBuf = new byte[16];
        var tunnelReadAfterSwap = 0;
        try
        {
            await WriteAsciiAsync(directTunnelClient.GetStream(), "GET /after-swap HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n");
            tunnelReadAfterSwap = await directTunnelClient.GetStream().ReadAsync(tunnelProbeBuf).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (Exception ex) when (ex is IOException or SocketException) { tunnelReadAfterSwap = 0; }
        check(tunnelReadAfterSwap == 0, "hot-swapping proxy immediately closes previously established Direct CONNECT tunnel");

        // Send HTTP forward + HTTP CONNECT through gateway -> must use HTTP Proxy A with DPAPI Basic auth and never leak credentials to Origin A.
        var replyAForward = await SendForwardGetAsync(
            gatewayPort,
            $"http://127.0.0.1:{originA.Port}/via-a",
            $"127.0.0.1:{originA.Port}",
            deadline,
            extraHeaders: "Proxy-Authorization: Basic Y2xpZW50LWxlYWs=\r\n");
        var replyAConnect = await SendConnectTunnelGetAsync(gatewayPort, "127.0.0.1", originA.Port, "/tunnel-a", deadline);
        check(replyAForward.Contains("origin-a", StringComparison.Ordinal) &&
              replyAConnect.Contains("origin-a", StringComparison.Ordinal) &&
              httpProxyA.AcceptedAuthCount == 2 &&
              originA.RequestCount == 2 &&
              !originA.SensitiveLeakObserved,
            "DPAPI-protected HTTP Basic credentials authenticate at HTTP Upstream A on forward and CONNECT without leaking to destination");

        // 4. Hot-swap HTTP Proxy A -> Authenticated SOCKS5h Proxy B (with hostname resolution + remote target DNS).
        var configB = liveEditor.Save(
            liveProfile,
            new ProxyDraft(ProxyProtocol.Socks5, "socks-b.local.test", socksProxyB.Port, true, null, "Proxy B", true),
            configA.Revision,
            new ProxyCredentials(userSocksB, passSocksB)).Configuration;
        var httpACountBeforeB = httpProxyA.AcceptedAuthCount;
        var statusB = await gateway.ApplyProfileProxyAsync(
            configB,
            liveProfile.Id,
            vault,
            dnsResolver: (host, _) => Task.FromResult(host == "socks-b.local.test" ? new[] { IPAddress.Loopback } : Array.Empty<IPAddress>()));
        check(statusB.IsActiveProxy && gateway.CurrentProtocol == ProxyProtocol.Socks5 && gateway.CurrentUpstream?.Port == socksProxyB.Port,
            "hot-swap switches gateway in real time from HTTP Proxy A to SOCKS5h Proxy B");

        var replyBForward = await SendForwardGetAsync(
            gatewayPort,
            $"http://remote-socks-target.invalid:{originB.Port}/via-socks",
            $"remote-socks-target.invalid:{originB.Port}",
            deadline,
            extraHeaders: "Proxy-Authorization: Basic Y2xpZW50LWxlYWs=\r\n");
        var replyBConnect = await SendConnectTunnelGetAsync(gatewayPort, "remote-socks-target.invalid", originB.Port, "/tunnel-socks", deadline);
        check(replyBForward.Contains("origin-b", StringComparison.Ordinal) &&
              replyBConnect.Contains("origin-b", StringComparison.Ordinal) &&
              socksProxyB.AcceptedAuthCount == 2 &&
              socksProxyB.DomainTargets.Contains("remote-socks-target.invalid") &&
              httpProxyA.AcceptedAuthCount == httpACountBeforeB &&
              originB.RequestCount == 2 &&
              !originB.SensitiveLeakObserved,
            "DPAPI-protected SOCKS5h credentials authenticate via RFC 1929 and forward remote hostnames without leaking credentials to destination");

        // 5. Hot-swap SOCKS5h Proxy B -> Authenticated HTTP Proxy C.
        var configC = liveEditor.Save(
            liveProfile,
            new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", httpProxyC.Port, true, null, "Proxy C", true),
            configB.Revision,
            new ProxyCredentials(userHttpC, passHttpC)).Configuration;
        var socksBCountBeforeC = socksProxyB.AcceptedAuthCount;
        var statusC = await gateway.ApplyProfileProxyAsync(configC, liveProfile.Id, vault);
        var replyC = await SendForwardGetAsync(gatewayPort, $"http://127.0.0.1:{originC.Port}/via-c", $"127.0.0.1:{originC.Port}", deadline);
        check(statusC.IsActiveProxy && replyC.Contains("origin-c", StringComparison.Ordinal) &&
              httpProxyC.AcceptedAuthCount == 1 && socksProxyB.AcceptedAuthCount == socksBCountBeforeC &&
              !originC.SensitiveLeakObserved,
            "hot-swap switches traffic immediately to HTTP Proxy C without sending further traffic to SOCKS5h Proxy B");

        // 6. Hot-swap to an unresolvable proxy hostname -> fail-closed (no fallback to Direct or previous proxy).
        var configBrokenDns = liveEditor.Save(
            liveProfile,
            new ProxyDraft(ProxyProtocol.Http, "unresolvable-proxy-host.invalid", 19999, false, null, "Broken DNS", true),
            configC.Revision,
            null).Configuration;
        var directBeforeFailClosed = originDirect.RequestCount;
        var originCBeforeFailClosed = originC.RequestCount;
        var failedStatus = await gateway.ApplyProfileProxyAsync(
            configBrokenDns,
            liveProfile.Id,
            vault,
            dnsResolver: (_, _) => throw new SocketException((int)SocketError.HostNotFound));
        check(failedStatus.IsFailClosed && gateway.CurrentMode == GatewayRoutingMode.FailClosed &&
              !string.IsNullOrWhiteSpace(failedStatus.ErrorMessage),
            "DNS failure when applying saved proxy puts gateway into fail-closed mode with a clear error message");

        var blockedReply = await SendForwardGetAsync(gatewayPort, $"http://127.0.0.1:{originDirect.Port}/blocked", $"127.0.0.1:{originDirect.Port}", deadline);
        check(blockedReply.StartsWith("HTTP/1.1 502", StringComparison.Ordinal) &&
              originDirect.RequestCount == directBeforeFailClosed &&
              originC.RequestCount == originCBeforeFailClosed,
            "fail-closed proxy mode returns 502 Bad Gateway and never silently falls back to direct ISP/origin connection");

        // 7. Hot-swap back to Direct mode -> resumes transparent pass-through immediately.
        var configBackToDirect = liveEditor.Save(
            liveProfile,
            new ProxyDraft(ProxyProtocol.Direct, "", 0, false, null, "", false),
            configBrokenDns.Revision,
            null).Configuration;
        var resumedDirectStatus = await gateway.ApplyProfileProxyAsync(configBackToDirect, liveProfile.Id, vault);
        var resumedReply = await SendForwardGetAsync(gatewayPort, $"http://127.0.0.1:{originDirect.Port}/resumed", $"127.0.0.1:{originDirect.Port}", deadline);
        check(resumedDirectStatus.Mode == GatewayRoutingMode.Direct &&
              resumedReply.Contains("direct-origin", StringComparison.Ordinal) &&
              originDirect.RequestCount == directBeforeFailClosed + 1,
            "switching back to No saved proxy (browser defaults) immediately restores Direct pass-through");
    }

    private static async Task VerifyTransportTesterAndGuiRealTimeUpdatesAsync(string root, Action<bool, string> check)
    {
        await using var ipOrigin = new StandardOriginFixture("{\"ip\":\"203.0.113.77\"}");
        await using var authHttpProxy = new StandardHttpProxyFixture(ipOrigin.Port, "test-user:test-pass");
        await using var authSocksProxy = new StandardSocks5hFixture(ipOrigin.Port, "socks-u", "socks-p", "127.0.0.1");

        var tester = new ProxyTransportTester(TimeSpan.FromSeconds(5));
        var diagUrl = $"http://127.0.0.1:{ipOrigin.Port}/ip";

        // Exact HTTP 200 OK vs HTTP 407 Proxy Authentication Required.
        var http407 = await tester.TestAsync(
            new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", authHttpProxy.Port, true, Guid.NewGuid(), "", true),
            new ProxyCredentials("test-user", "wrong-pass"),
            diagUrl,
            CancellationToken.None);
        check(http407.Outcome == ProxyTransportOutcome.AuthenticationFailed &&
              http407.Detail.Contains("407 Proxy Authentication Required", StringComparison.Ordinal),
            "ProxyTransportTester reports exact HTTP 407 Proxy Authentication Required status");

        var http200 = await tester.TestAsync(
            new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", authHttpProxy.Port, true, Guid.NewGuid(), "", true),
            new ProxyCredentials("test-user", "test-pass"),
            diagUrl,
            CancellationToken.None);
        check(http200.Outcome == ProxyTransportOutcome.Connected &&
              http200.Detail.Contains("200 OK", StringComparison.Ordinal) &&
              http200.ReportedIp == "203.0.113.77",
            "ProxyTransportTester reports exact HTTP 200 OK status and reported IP");

        // Exact SOCKS5h RFC 1929 auth rejected vs SOCKS5h 0x00 Succeeded + HTTP 200 OK.
        var socksRejected = await tester.TestAsync(
            new ProxyDraft(ProxyProtocol.Socks5, "127.0.0.1", authSocksProxy.Port, true, Guid.NewGuid(), "", true),
            new ProxyCredentials("socks-u", "wrong-pass"),
            diagUrl,
            CancellationToken.None);
        check(socksRejected.Outcome == ProxyTransportOutcome.AuthenticationFailed &&
              socksRejected.Detail.Contains("0x01", StringComparison.Ordinal),
            "ProxyTransportTester reports exact SOCKS5h RFC 1929 0x01 authentication rejection");

        var socksOk = await tester.TestAsync(
            new ProxyDraft(ProxyProtocol.Socks5, "127.0.0.1", authSocksProxy.Port, true, Guid.NewGuid(), "", true),
            new ProxyCredentials("socks-u", "socks-p"),
            diagUrl,
            CancellationToken.None);
        check(socksOk.Outcome == ProxyTransportOutcome.Connected &&
              socksOk.Detail.Contains("SOCKS5h 0x00 Succeeded", StringComparison.Ordinal) &&
              socksOk.Detail.Contains("HTTP 200 OK", StringComparison.Ordinal) &&
              socksOk.ReportedIp == "203.0.113.77",
            "ProxyTransportTester reports exact SOCKS5h 0x00 Succeeded and HTTP 200 OK status");

        // Handshake-only probe when Diagnostic URL is empty.
        var handshakeSocks = await tester.TestProxyHandshakeAsync(
            new ProxyDraft(ProxyProtocol.Socks5, "127.0.0.1", authSocksProxy.Port, true, Guid.NewGuid(), "", true),
            new ProxyCredentials("socks-u", "socks-p"),
            CancellationToken.None);
        check(handshakeSocks.Outcome == ProxyTransportOutcome.Connected &&
              handshakeSocks.Detail.Contains("SOCKS5h 0x00 OK", StringComparison.Ordinal),
            "ProxyTransportTester supports direct SOCKS5h handshake/auth test when Diagnostic URL is blank");

        // Exercise WinForms ProxySettingsForm + live hot-swap callback + DiagnosticsDocument + CLI override precedence on an STA thread.
        var profiles = new ProfileRepository(root);
        var proxyRepo = new ProxyRepository(root);
        var vault = new ProxyCredentialVault(root);
        var guiProfile = profiles.Create("gui-live-profile");
        var guiPath = BrowserPolicy.ProfilePath(root, guiProfile.Slug);
        using var guiLease = new ProfileLease(guiPath);
        var heldEditor = new HeldLeaseProxyConfigurationEditor(proxyRepo, vault, guiLease);

        await using var liveGateway = LoopbackProxyGateway.StartStandardProfile();
        var liveStatus = await liveGateway.ApplyProfileProxyAsync(null, guiProfile.Id, vault);
        check(liveStatus.StatusBarLabel.Contains("Browser defaults", StringComparison.Ordinal),
            "status bar label initially displays Browser defaults when no proxy is configured");

        using var cliSecret = new Socks5FixtureCredentials("test-user"u8.ToArray(), "test-pass"u8.ToArray());
        await using var cliGateway = LoopbackProxyGateway.StartDeveloper(new Uri($"http://127.0.0.1:{authHttpProxy.Port}"), cliSecret);

        await RunOnStaThreadAsync(async () =>
        {
            T FindControl<T>(WinForms.Control parent, string name) where T : WinForms.Control =>
                parent.Controls.Find(name, true).OfType<T>().Single();

            using (var dialog = new ProxySettingsForm(
                editor: heldEditor,
                profile: guiProfile,
                original: null,
                confirm: _ => true,
                transportTester: tester,
                credentialVault: vault,
                isLiveProfile: true,
                hasCliProxyOverride: false,
                activeStatus: liveStatus,
                onSavedLiveAsync: async updated =>
                {
                    liveStatus = await liveGateway.ApplyProfileProxyAsync(updated, guiProfile.Id, vault);
                    return liveStatus;
                }))
            {
                dialog.ShowInTaskbar = false;
                dialog.StartPosition = WinForms.FormStartPosition.Manual;
                dialog.Location = new System.Drawing.Point(-32000, -32000);
                dialog.Show();
                WinForms.Application.DoEvents();
                check(dialog.Text == "Proxy settings — Standard application proxy" &&
                      !dialog.Text.Contains("saved draft", StringComparison.OrdinalIgnoreCase),
                    "ProxySettingsForm replaces 'saved draft' window title with Standard application proxy");

                var bannerText = FindControl<WinForms.Label>(dialog, "ProxyAvailability").Text;
                check(bannerText.Contains("Standard application proxy — no OS kill switch", StringComparison.Ordinal) &&
                      bannerText.Contains("immediately in real time", StringComparison.Ordinal) &&
                      !bannerText.Contains("Proxy networking is not available", StringComparison.Ordinal),
                    "ProxySettingsForm banner shows active Standard application proxy status and real-time behavior");

                // Quick-paste unsaved HTTP proxy directly from dialog controls: 407 Rejected then 200 OK Connected.
                FindControl<WinForms.TextBox>(dialog, "ProxyQuickPaste").Text = $"  127.0.0.1:{authHttpProxy.Port}:test-user:wrong-pass  ";
                FindControl<WinForms.TextBox>(dialog, "ProxyDiagnosticEndpoint").Text = diagUrl;

                var testButton = FindControl<WinForms.Button>(dialog, "TestSavedProxy");
                var testResultLabel = FindControl<WinForms.Label>(dialog, "ProxyTestResult");
                check(testButton.Enabled && testButton.Text == "Test connection",
                    "Test connection button is enabled immediately after Quick paste");

                testButton.PerformClick();
                await WaitUntilAsync(() => testButton.Enabled && testResultLabel.Text.Contains("407 Proxy Authentication Required", StringComparison.Ordinal));
                check(testResultLabel.Text.StartsWith("Rejected by proxy (", StringComparison.Ordinal) &&
                      testResultLabel.Text.Contains("407 Proxy Authentication Required", StringComparison.Ordinal),
                    "dialog Test connection button reports plain-language Rejected by proxy (HTTP 407 Proxy Authentication Required)");

                FindControl<WinForms.TextBox>(dialog, "ProxyPassword").Text = "test-pass";
                testButton.PerformClick();
                await WaitUntilAsync(() => testButton.Enabled && testResultLabel.Text.Contains("200 OK", StringComparison.Ordinal));
                check(testResultLabel.Text.StartsWith("Connected (", StringComparison.Ordinal) &&
                      testResultLabel.Text.Contains("200 OK", StringComparison.Ordinal) &&
                      testResultLabel.Text.Contains("203.0.113.77", StringComparison.Ordinal),
                    "dialog Test connection button reports plain-language Connected (HTTP 200 OK) with reported IP");

                // Save from dialog -> triggers live hot-swap and updates status + diagnostics immediately.
                var feedbackLabel = FindControl<WinForms.Label>(dialog, "ProxyFeedback");
                FindControl<WinForms.Button>(dialog, "SaveProxyDraft").PerformClick();
                await WaitUntilAsync(
                    () => liveStatus.IsActiveProxy && (!dialog.Visible || dialog.IsDisposed),
                    () => $"Visible={dialog.Visible}, Disposed={dialog.IsDisposed}, Active={liveStatus.IsActiveProxy}, Feedback={feedbackLabel.Text}");
            }

            // Verify CLI --dev-proxy-url override dialog banner & gateway immutability.
            var cliImmutable = false;
            try { cliGateway.SwitchToDirect(); }
            catch (InvalidOperationException) { cliImmutable = true; }
            check(cliImmutable && cliGateway.CurrentUpstream?.Port == authHttpProxy.Port,
                "CLI --dev-proxy-url gateway enforces fixed route precedence and rejects hot-swap mutation");

            var savedCurrent = heldEditor.Load(guiProfile)!;
            using (var cliDialog = new ProxySettingsForm(
                editor: heldEditor,
                profile: guiProfile,
                original: savedCurrent,
                confirm: _ => true,
                transportTester: tester,
                credentialVault: vault,
                isLiveProfile: true,
                hasCliProxyOverride: true,
                activeStatus: ProfileProxyStatus.DeveloperCliOverride()))
            {
                _ = cliDialog.Handle;
                var cliBanner = FindControl<WinForms.Label>(cliDialog, "ProxyAvailability").Text;
                check(cliBanner.Contains("--dev-proxy-url", StringComparison.Ordinal) &&
                      cliBanner.Contains("restarting", StringComparison.OrdinalIgnoreCase),
                    "ProxySettingsForm banner explains CLI --dev-proxy-url override precedence and restart requirement");
            }

            // Also run the full ProxySettingsUiVerification suite from AegisBrowser.BrowserTests/ProxySettingsUiTests.cs!
            var uiSuiteRoot = Path.Combine(root, "browser-tests-ui-suite");
            Directory.CreateDirectory(uiSuiteRoot);
            await AegisBrowser.BrowserTests.ProxySettingsUiVerification.RunAllAsync(
                uiSuiteRoot,
                new ProfileRepository(uiSuiteRoot),
                owner: null,
                check: check,
                wait: (cond, desc) => WaitUntilAsync(cond, () => desc));
        });

        check(liveGateway.CurrentMode == GatewayRoutingMode.Upstream &&
              liveGateway.CurrentUpstream?.Port == authHttpProxy.Port &&
              liveStatus.StatusBarLabel.Contains("Standard application proxy — no OS kill switch", StringComparison.Ordinal) &&
              liveStatus.StatusBarLabel.Contains($"127.0.0.1:{authHttpProxy.Port}", StringComparison.Ordinal),
            "saving in ProxySettingsForm immediately updates status bar state and live LoopbackProxyGateway");

        var liveDiagHtml = Encoding.UTF8.GetString(DiagnosticsDocument.RenderWebView2Utf8(
            guiProfile.Slug,
            "158.0.4370.45",
            new PrivacyConfiguration(),
            WebView2TrackingLevel.Balanced,
            false,
            false,
            false,
            liveStatus.ProxyModeText,
            liveStatus.ProxyBoundaryText));
        check(liveDiagHtml.Contains($"Standard application proxy \\u2014 no OS kill switch (HTTP 127.0.0.1:{authHttpProxy.Port})", StringComparison.Ordinal) ||
              liveDiagHtml.Contains($"HTTP 127.0.0.1:{authHttpProxy.Port}", StringComparison.Ordinal),
            "https://aegis-diagnostics.invalid/ document immediately reflects the hot-swapped proxy mode and endpoint");
    }

    public static async Task RunProxySettingsUiOnlyAsync()
    {
        var uiChecks = 0;
        void CheckUi(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("FAILED: " + label);
            uiChecks++;
            Console.WriteLine($"PASS {label} utc={DateTimeOffset.UtcNow:O}");
        }

        var tempRoot = Path.Combine(Path.GetTempPath(), "aegis-proxy-settings-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            await RunOnStaThreadAsync(async () =>
            {
                await AegisBrowser.BrowserTests.ProxySettingsUiVerification.RunAllAsync(
                    tempRoot,
                    new ProfileRepository(tempRoot),
                    owner: null,
                    check: CheckUi,
                    wait: (cond, desc) => WaitUntilAsync(cond, () => desc));
            });
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
        }
        Console.WriteLine($"PROXY_SETTINGS_UI_CHECKS={uiChecks}");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, Func<string>? diagnostic = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(10))
                throw new TimeoutException("Timed out waiting for WinForms async action." + (diagnostic is null ? "" : " " + diagnostic()));
            await Task.Delay(15);
        }
    }

    private static Task RunOnStaThreadAsync(Func<Task> action)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            using var syncCtx = new WinForms.WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(syncCtx);
            using var appContext = new WinForms.ApplicationContext();
            syncCtx.Post(async _ =>
            {
                try
                {
                    await action();
                    tcs.TrySetResult();
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
                finally
                {
                    appContext.ExitThread();
                }
            }, null);
            WinForms.Application.Run(appContext);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return tcs.Task;
    }

    private static async Task<string> SendForwardGetAsync(int gatewayPort, string requestUri, string hostHeader, TimeSpan timeout, string extraHeaders = "")
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, gatewayPort).WaitAsync(timeout);
        var stream = client.GetStream();
        await WriteAsciiAsync(stream, $"GET {requestUri} HTTP/1.1\r\nHost: {hostHeader}\r\n{extraHeaders}Connection: close\r\n\r\n");
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms).WaitAsync(timeout);
        return Encoding.ASCII.GetString(ms.ToArray());
    }

    private static async Task<string> SendConnectTunnelGetAsync(int gatewayPort, string targetHost, int targetPort, string path, TimeSpan timeout)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, gatewayPort).WaitAsync(timeout);
        var stream = client.GetStream();
        await WriteAsciiAsync(stream, $"CONNECT {targetHost}:{targetPort} HTTP/1.1\r\nHost: {targetHost}:{targetPort}\r\nProxy-Authorization: Basic Y2xpZW50LWxlYWs=\r\n\r\n");
        var connectReply = await ReadHttpHeaderAsync(stream, timeout);
        if (!connectReply.StartsWith("HTTP/1.1 200", StringComparison.Ordinal))
            return connectReply;
        await WriteAsciiAsync(stream, $"GET {path} HTTP/1.1\r\nHost: {targetHost}:{targetPort}\r\nConnection: close\r\n\r\n");
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms).WaitAsync(timeout);
        return Encoding.ASCII.GetString(ms.ToArray());
    }

    private static Task WriteAsciiAsync(Stream stream, string value) =>
        stream.WriteAsync(Encoding.ASCII.GetBytes(value)).AsTask();

    private static async Task<string> ReadHttpHeaderAsync(Stream stream, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        var bytes = new List<byte>();
        var b = new byte[1];
        while (bytes.Count < 16384)
        {
            if (await stream.ReadAsync(b, cts.Token) == 0) break;
            bytes.Add(b[0]);
            var n = bytes.Count;
            if (n >= 4 && bytes[n - 4] == 13 && bytes[n - 3] == 10 && bytes[n - 2] == 13 && bytes[n - 1] == 10)
                break;
        }
        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    private sealed class StubLeaseProbe : IProfileLeaseProbe
    {
        public ProfileStatus Inspect(string slug) => new(ProfileActivity.Stopped);
    }

    private sealed class CountingChildStarter : IProfileChildStarter
    {
        public ConcurrentBag<string> LaunchedSlugs { get; } = new();
        public IProfileChild Start(string slug)
        {
            LaunchedSlugs.Add(slug);
            return new CompletedChild();
        }
        private sealed class CompletedChild : IProfileChild
        {
            public bool HasExited => true;
            public int ExitCode => 0;
            public void Dispose() { }
        }
    }

    private sealed class StandardOriginFixture : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private readonly ConcurrentBag<Task> clients = new();
        private readonly ConcurrentBag<TcpClient> sockets = new();
        private readonly string responseBody;
        private readonly string[] forbiddenSubstrings;
        private readonly Task acceptLoop;
        private int requestCount;
        private int sensitiveLeakObserved;

        public int Port { get; }
        public int RequestCount => Volatile.Read(ref requestCount);
        public bool SensitiveLeakObserved => Volatile.Read(ref sensitiveLeakObserved) != 0;

        public StandardOriginFixture(string responseBody, string[]? forbiddenSubstrings = null)
        {
            this.responseBody = responseBody;
            this.forbiddenSubstrings = forbiddenSubstrings ?? [];
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            acceptLoop = AcceptAsync();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var client = await listener.AcceptTcpClientAsync(stop.Token);
                    sockets.Add(client);
                    clients.Add(HandleClientAsync(client));
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var header = await ReadHttpHeaderAsync(stream, TimeSpan.FromSeconds(5));
                    if (string.IsNullOrEmpty(header)) return;
                    if (header.Contains("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase) ||
                        header.Contains("Authorization:", StringComparison.OrdinalIgnoreCase) ||
                        header.Contains("Y2xpZW50LWxlYWs=", StringComparison.Ordinal) ||
                        forbiddenSubstrings.Any(s => header.Contains(s, StringComparison.Ordinal)))
                    {
                        Volatile.Write(ref sensitiveLeakObserved, 1);
                    }
                    Interlocked.Increment(ref requestCount);
                    var bodyBytes = Encoding.UTF8.GetBytes(responseBody);
                    var resp = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(resp, stop.Token);
                    await stream.WriteAsync(bodyBytes, stop.Token);
                }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or TimeoutException) { }
            }
        }

        public async ValueTask DisposeAsync()
        {
            stop.Cancel();
            listener.Stop();
            foreach (var s in sockets) { try { s.Dispose(); } catch { } }
            await acceptLoop;
            await Task.WhenAll(clients.ToArray());
            stop.Dispose();
        }
    }

    private sealed class StandardHttpProxyFixture : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private readonly ConcurrentBag<Task> clients = new();
        private readonly ConcurrentBag<TcpClient> sockets = new();
        private readonly int targetPort;
        private readonly string expectedAuthLine;
        private readonly Task acceptLoop;
        private int acceptedAuthCount;

        public int Port { get; }
        public int AcceptedAuthCount => Volatile.Read(ref acceptedAuthCount);

        public StandardHttpProxyFixture(int targetPort, string expectedUserPass)
        {
            this.targetPort = targetPort;
            expectedAuthLine = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(expectedUserPass));
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            acceptLoop = AcceptAsync();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var client = await listener.AcceptTcpClientAsync(stop.Token);
                    sockets.Add(client);
                    clients.Add(HandleAsync(client));
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var header = await ReadHttpHeaderAsync(stream, TimeSpan.FromSeconds(5));
                    if (string.IsNullOrEmpty(header)) return;
                    var lines = header.Split("\r\n", StringSplitOptions.None);
                    var authHeader = lines.Skip(1)
                        .Where(l => l.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase))
                        .Select(l => l["Proxy-Authorization:".Length..].Trim())
                        .SingleOrDefault();
                    if (!string.Equals(authHeader, expectedAuthLine, StringComparison.Ordinal))
                    {
                        await WriteAsciiAsync(stream, "HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"AegisTest\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                        return;
                    }
                    Interlocked.Increment(ref acceptedAuthCount);
                    var parts = lines[0].Split(' ', 3);
                    using var upstream = new TcpClient();
                    await upstream.ConnectAsync(IPAddress.Loopback, targetPort, stop.Token);
                    if (parts[0] == "CONNECT")
                    {
                        await WriteAsciiAsync(stream, "HTTP/1.1 200 Connection Established\r\n\r\n");
                        using var relayCts = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                        var a = stream.CopyToAsync(upstream.GetStream(), relayCts.Token);
                        var b = upstream.GetStream().CopyToAsync(stream, relayCts.Token);
                        await Task.WhenAny(a, b);
                        relayCts.Cancel();
                    }
                    else
                    {
                        var uri = new Uri(parts[1]);
                        var filteredHeaders = string.Concat(lines.Skip(1).Take(lines.Length - 3)
                            .Where(l => !l.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase) &&
                                        !l.StartsWith("Proxy-Connection:", StringComparison.OrdinalIgnoreCase))
                            .Select(l => l + "\r\n"));
                        await WriteAsciiAsync(upstream.GetStream(), $"{parts[0]} {uri.PathAndQuery} HTTP/1.1\r\n{filteredHeaders}\r\n");
                        await upstream.GetStream().CopyToAsync(stream, stop.Token);
                    }
                }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or TimeoutException) { }
            }
        }

        public async ValueTask DisposeAsync()
        {
            stop.Cancel();
            listener.Stop();
            foreach (var s in sockets) { try { s.Dispose(); } catch { } }
            await acceptLoop;
            await Task.WhenAll(clients.ToArray());
            stop.Dispose();
        }
    }

    private sealed class StandardSocks5hFixture : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private readonly ConcurrentBag<Task> clients = new();
        private readonly ConcurrentBag<TcpClient> sockets = new();
        private readonly ConcurrentBag<string> domainTargets = new();
        private readonly int targetPort;
        private readonly byte[] expectedUser;
        private readonly byte[] expectedPass;
        private readonly string allowedDomain;
        private readonly Task acceptLoop;
        private int acceptedAuthCount;

        public int Port { get; }
        public int AcceptedAuthCount => Volatile.Read(ref acceptedAuthCount);
        public string[] DomainTargets => domainTargets.ToArray();

        public StandardSocks5hFixture(int targetPort, string user, string pass, string allowedDomain)
        {
            this.targetPort = targetPort;
            expectedUser = Encoding.UTF8.GetBytes(user);
            expectedPass = Encoding.UTF8.GetBytes(pass);
            this.allowedDomain = allowedDomain;
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            acceptLoop = AcceptAsync();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var client = await listener.AcceptTcpClientAsync(stop.Token);
                    sockets.Add(client);
                    clients.Add(HandleAsync(client));
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var greetingHead = new byte[2];
                    await stream.ReadExactlyAsync(greetingHead, stop.Token);
                    if (greetingHead[0] != 5 || greetingHead[1] < 1) return;
                    var methods = new byte[greetingHead[1]];
                    await stream.ReadExactlyAsync(methods, stop.Token);
                    if (!methods.Contains((byte)2))
                    {
                        await stream.WriteAsync(new byte[] { 5, 0xFF }, stop.Token);
                        return;
                    }
                    await stream.WriteAsync(new byte[] { 5, 2 }, stop.Token);

                    var authVerLen = new byte[2];
                    await stream.ReadExactlyAsync(authVerLen, stop.Token);
                    if (authVerLen[0] != 1) return;
                    var user = new byte[authVerLen[1]];
                    await stream.ReadExactlyAsync(user, stop.Token);
                    var passLen = new byte[1];
                    await stream.ReadExactlyAsync(passLen, stop.Token);
                    var pass = new byte[passLen[0]];
                    await stream.ReadExactlyAsync(pass, stop.Token);

                    if (!user.AsSpan().SequenceEqual(expectedUser) || !pass.AsSpan().SequenceEqual(expectedPass))
                    {
                        await stream.WriteAsync(new byte[] { 1, 1 }, stop.Token);
                        return;
                    }
                    await stream.WriteAsync(new byte[] { 1, 0 }, stop.Token);
                    Interlocked.Increment(ref acceptedAuthCount);

                    // Handshake-only probe may close immediately after auth succeeds.
                    var reqHead = new byte[4];
                    var firstRead = await stream.ReadAsync(reqHead.AsMemory(0, 1), stop.Token);
                    if (firstRead == 0) return;
                    await stream.ReadExactlyAsync(reqHead.AsMemory(1, 3), stop.Token);
                    if (reqHead[0] != 5 || reqHead[1] != 1) return;

                    if (reqHead[3] == 1)
                    {
                        var ipv4 = new byte[4];
                        await stream.ReadExactlyAsync(ipv4, stop.Token);
                    }
                    else if (reqHead[3] == 3)
                    {
                        var domLen = new byte[1];
                        await stream.ReadExactlyAsync(domLen, stop.Token);
                        var domBytes = new byte[domLen[0]];
                        await stream.ReadExactlyAsync(domBytes, stop.Token);
                        var domain = Encoding.ASCII.GetString(domBytes);
                        domainTargets.Add(domain);
                        if (!string.Equals(domain, allowedDomain, StringComparison.OrdinalIgnoreCase) && domain != "127.0.0.1")
                        {
                            await stream.WriteAsync(new byte[] { 5, 4, 0, 1, 0, 0, 0, 0, 0, 0 }, stop.Token);
                            return;
                        }
                    }
                    else return;

                    var portBytes = new byte[2];
                    await stream.ReadExactlyAsync(portBytes, stop.Token);
                    var requestedPort = (portBytes[0] << 8) | portBytes[1];
                    if (requestedPort != targetPort)
                    {
                        await stream.WriteAsync(new byte[] { 5, 5, 0, 1, 0, 0, 0, 0, 0, 0 }, stop.Token);
                        return;
                    }

                    using var upstream = new TcpClient();
                    await upstream.ConnectAsync(IPAddress.Loopback, targetPort, stop.Token);
                    await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 0 }, stop.Token);
                    using var relayCts = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    var a = stream.CopyToAsync(upstream.GetStream(), relayCts.Token);
                    var b = upstream.GetStream().CopyToAsync(stream, relayCts.Token);
                    await Task.WhenAny(a, b);
                    relayCts.Cancel();
                }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException) { }
            }
        }

        public async ValueTask DisposeAsync()
        {
            stop.Cancel();
            listener.Stop();
            foreach (var s in sockets) { try { s.Dispose(); } catch { } }
            await acceptLoop;
            await Task.WhenAll(clients.ToArray());
            stop.Dispose();
        }
    }
}
