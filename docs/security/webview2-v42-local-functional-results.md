# WebView2 V4.2 local functional observations

This records synthetic functional observations on the dedicated native-x64
Windows development laptop. It is not sandbox, proxy containment, privacy or
production qualification. The qualification shell remains separate from
normal CefSharp browsing, denies downloads and permissions, and supports only
its two synthetic navigation targets. Required-proxy authorization is unchanged.

Source work is uncommitted on `feature/webview2-v4-integration`, based on
`beafd5456afab2bea025dfd7016d3d079cd24eb4`. The tested application host EXE
SHA-256 was `774BB495B545D4B65266E4485B1FA44DC7872457B733E37039043D4295F0F94C`;
the apphost hash alone does not identify managed assemblies. For these runs,
`AegisBrowser.dll` SHA-256 was
`C325B6628E76DA963646763D5BA09C2AB099A74EFA6F943B7952BA17F05EE112` and
`AegisBrowser.Core.dll` SHA-256 was
`6591F0968E78A2E9AE0CFF27D01D0DCAB8D4EE9F0CDF23735FD32D7CC62494D0`.
For the later held-deferral and restart tests the rebuilt managed assemblies
were `BA34BB3635A2B39B89F87033A6A1D160F9F6F429515ABA2AA4E20F485C0BAADE`
and `118918D88FD7402E91058C6DF3ACD15A1FD350BD2FAFC13918E9E34641A808F0`,
respectively. The same apphost hash does not by itself bind either build.
The Windows Desktop runtime was 10.0.15 and the installed WebView2 Runtime
directory was 158.0.4370.45; the loaded runtime process identity was not
independently qualified. Tests used fresh qualification GUIDs and did not use
existing browser profiles.

## Results observed 2026-11-29 UTC

- PASS: Offline Release application build with the pinned SDK 10.0.404,
  `--no-restore`: exit 0, zero warnings and errors.
- PASS: UI-free lifecycle suite: 49 checks, exit 0. The storage helper suite:
  12 checks, exit 0. The JS probe's Node mock also passed; it is not native
  storage evidence.
- PASS: At 09:24:17–09:24:26, PID 17808 showed page one, navigated to page
  two, went back and forward, opened and closed a second tab, and exited with
  code 0 after normal close. The native tab count and UIA document title were
  independently observed at each stage. The captured journal contained 34
  bounded events, including deferral acquisition/completion and control
  disposal on the owning managed thread. It does not prove native quiescence.
- PASS: At 09:25:42–09:25:55, two simultaneous processes and distinct synthetic
  profiles each wrote and read their own marker; neither saw the other profile's
  marker for script-visible cookies, localStorage, sessionStorage, IndexedDB or
  Cache Storage. Both processes exited with code 0 and the existing lock files
  could be opened exclusively afterward. This is a local functional observation,
  not a claim of OS-level or adversarial isolation.
- PASS: At 09:29:39–09:29:44, a real acquired WebView2 resource deferral was
  held, tab close remained pending with one tab, and explicit release allowed
  deferral completion and tab disposal. The same-host event sequence recorded
  held, close, drain, release, resume, deferral completion and disposal, with
  one tracked deferral during drain and zero at disposal. PID 7352 exited 0;
  the existing test lock was exclusively available afterward. This does not
  establish native process-tree quiescence or cover every close race.
- PASS: At 14:56:39–14:56:41, PID 5568 remained open after application-window
  close while a real resource deferral was held. After explicit release, the
  journal recorded the same ordered drain and disposal sequence, exit code 0,
  and an available post-exit test-profile lock.
- PASS: At 15:01:04–15:01:08, after the disposal-failure reporting change,
  PID 14864 repeated the application-close hold and release test with the same
  observed event ordering and exited 0. The existing test lock was available.
- PASS: At 15:01:46–15:01:49, a second process using the first process's new
  synthetic profile showed a sharing-conflict startup dialog and exited 1 after
  normal dismissal. The first remained ready, exited 0 after normal close, and
  its test lock was available.
- FAILED: At 15:23:18–15:23:20, integrated loopback HTTP navigation reached
  the fixture once and completed, but the HTTPS test did not report the
  expected certificate-invalid status. The server independently recorded four
  TCP accepts, zero completed TLS handshakes, four failed handshakes and zero
  HTTP requests; the app exited 0 and its profile lock was available. The
  original result did not retain the exact WebView2 error or TLS exception,
  so the cause is unestablished; capture those values before proposing a fix.
- FAILED: At 15:33:00, a discriminating browser rerun reported WebView2
  `Unknown` (code 0), while each of four server-side TLS attempts failed in
  Schannel with native code `0x8009030E` (`SEC_E_NO_CREDENTIALS`). No HTTPS
  request arrived. The stricter standalone test independently found that its
  client certificate-validation callback was never reached. These observations
  identify fixture server credential setup as the immediate failure; they do
  not establish browser certificate rejection.
- PASS: On 2026-11-30 at 02:48 UTC, importing the fixture's generated server
  certificate using the established user-keyset pattern resolved the Schannel
  credential failure. The standalone fixture passed 14 checks, including an
  observed chain-validation error under a callback that accepts only
  `SslPolicyErrors.None`. In the integrated browser, the HTTP listener recorded
  one request and no unexpected request; WebView2 reported
  `CertificateIsInvalid` for the untrusted HTTPS endpoint, which recorded two
  accepted connections and no HTTP requests. The app exited 0 and its test
  profile lock was available. No trust store or browser certificate-validation
  setting was changed. The user-keyset certificate is disposed; independent
  proof that no OS key-container residue remains was not available then. A
  later V4.3 test on 2026-11-30 at 03:06 UTC queried only the same fixture's
  generated CNG key identity: it existed while the fixture was live and was
  absent from that provider after disposal. Other providers or copies were not
  examined, so this is not proof of universal key-material erasure.
- PASS: At 09:29:55–09:30:10, a new two-profile run repeated the reciprocal
  controls, closed both processes, and reopened the same test-owned profiles.
  Each profile retained its own script-visible cookie, localStorage, IndexedDB
  and Cache Storage markers; sessionStorage did not retain the marker. Live
  locks were exclusive; all four process exits were 0 and post-exit locks were
  available. This does not establish isolation against another OS user.
- INCONCLUSIVE: Earlier UIA runs at 09:14 and 09:17 did not complete: one hit
  a stale UI element and one expected UIA TabItem elements absent on this host.
  The windows were verified responsive and closed normally. A native tab-count
  observer corrected the test mechanism; those incomplete runs remain recorded.

## Remaining work

Native process-tree quiescence, storage behavior across
tabs, HttpOnly cookies, other application-close races, WebView2
crash/failure recovery, external HTTPS, privacy enforcement, proxy routing and
containment remain unverified. A successful callback, test page or local run is
not proof of a security boundary. Preserve the existing startup guard and do not
enable protected proxy browsing on the strength of these observations. No
production readiness claim follows; Release A and Release B remain NO_GO.

The default browser remains CefSharp. The WebView2 shell is still limited to
synthetic qualification pages and cannot yet replace the ordinary browser.
The existing request filter has permissive timeout and pause behaviors; mapping
WebView2 requests, frames, redirects, service workers and profile policy needs
separate implementation and endpoint-observed tests before it can be called
privacy enforcement. Proxy routing and no-direct-fallback need independent
fixtures and OS-level containment evidence. These remain engineering work,
not tasks that a passing synthetic storage test completes.

The framework-dependent local development publish is in
`artifacts/webview2-v42-local-dev`; its separately stored SHA-256 manifest
inventories 260 files and was verified against the published directory. The
manifest SHA-256 is
`B944A9869658D5B1A0590E86B4B08646A7B758F0ECED9110B5AF546035DE84F0`.
The publish includes the same managed assembly hashes as the later tests, but
this is a development artifact, not a signed or production-qualified package.
At 14:57:54–14:58:04, PID 5436 launched directly from this published directory,
passed the same synthetic navigation and tab checks, exited 0, and left its
test-profile lock available.

After the disposal-reporting fix, a second 260-file development publish at
`artifacts/webview2-v42-local-dev-r2` was verified against
`artifacts/webview2-v42-local-dev-r2.manifest.json`, SHA-256
`6B4F005CFA52047BBC0A63FF8953A540D82C4DEF5BC3836A6789A1E8094E873E`.
Its app and core managed assembly hashes are respectively
`AC919620C7E8AE609DABE837A2607CAE15BEA6672DB66840681DAFA57D0C3A8F`
and `46787338332CEBA788A4F0C542FA515BCADDF10C8968637AB4AAAE8EF6D2B5F6`.
At 15:13:04–15:13:16, PID 1888 launched from that publish, passed synthetic
navigation and tab checks, exited 0, and left its test lock available. This
package is also unsigned and not production-qualified.

The later local publish `artifacts/webview2-v42-local-dev-r3` includes the
corrected loopback fixture. Its 260-file verified manifest
`artifacts/webview2-v42-local-dev-r3.manifest.json` has SHA-256
`70A30724E612B6EF6106D7160CF1CAC934C8287548AC8B3401F96B4F8430FF28`.
Its app and core managed assembly hashes are
`94D5A140C06FC21915C8C56109A83BBF3D21F56C4E8090B6CFCAA6B2B2E7D457` and
`46787338332CEBA788A4F0C542FA515BCADDF10C8968637AB4AAAE8EF6D2B5F6`.
At 02:50:15–02:50:22 on 2026-11-30, PID 5360 launched from that publish,
delivered the controlled HTTP request, rejected the untrusted HTTPS certificate,
exited 0 and left its test lock available. This is an unsigned development
artifact, not a production release. A separate r3 navigation/tab regression
run at 02:51:22–02:51:29 exited 0.
