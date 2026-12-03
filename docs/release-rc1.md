# AegisBrowser RC1

> **Historical document for RC1 commit `e610ac5b837093975e54457b0808f561046302cb`.** Its .NET 8 build instructions, observations and acceptance claims do not describe a later candidate. For the current package, read `VERSION.txt` and `PORTABLE-CANDIDATE.md` and consult the matching build's evidence.

RC1 is a Windows x64, .NET 8 and CefSharp 154 release candidate. It is not a claim of anonymity, complete fingerprint resistance or network containment.

## Included and deferred

| Feature | Origin | Decision and limits |
| --- | --- | --- |
| Profiles, leases, navigation, filtering, permissions and native popups | Existing `main` | Included; profiles remain separate and a lease prevents concurrent use of one profile. |
| Third-party cookie blocking | #59 | Included as an opt-in profile setting; embedded sign-in and other content may break. |
| WebGL and remote-font restrictions | #64 | Included as separate opt-in settings. WebGL restriction covers tested HTMLCanvas contexts, not OffscreenCanvas in pages or workers; remote-font blocking does not hide installed fonts. |
| WebRTC UDP preference | #66 | Included as an opt-in setting; it can break calls and does not provide network containment. |
| Viewport letterboxing and zoom-aware layout | #63, #71, #72 | Included as opt-in. Exact CSS buckets, scrollbars, display scaling and mixed-DPI behavior have limits; screen properties remain visible. |
| SOCKS test outcome hardening | #73 | Included as test-only coverage. The intermittent stopped-listener timeout remains unresolved. |
| Clear current-profile cookies | #74 | Deferred: safe finite shutdown with a missing CEF callback has not been established. |
| Chromium OffscreenCanvas prototype and custom engine | #69, #70 | Experimental; excluded. Production uses the pinned CefSharp packages. |

On a local Windows ARM64 host using x64 emulation, one viewport restart test failed its initial centered-geometry assertion; the actual and expected bounds were not captured, and the cause is unconfirmed. A later disposable-profile run passed 158 write and 119 restart checks with normal CEF shutdown; this does not establish the cause of the original failure. The assertion now reports the relevant bounds and zoom on failure. Hosted Windows x64 results must be assessed independently.

Privacy settings are profile-local and relevant Chromium settings require a profile restart. Filtering and cookie protection can affect embedded authentication; no automatic exceptions are added.

## Starting and using RC1

Extract the complete portable ZIP to a writable directory and run `AegisBrowser.exe`. Use `--profile=NAME` for a named profile or `--profiles` for the profile manager. Profiles are stored separately under `%LOCALAPPDATA%\AegisBrowser\Profiles`, not inside the portable folder. Open **Privacy** from the browser toolbar to configure the available controls.

Normal Chromium certificate validation remains in effect. **The pinned CefSharp binding configures CEF with `no_sandbox = true` by default, and this application does not override it.** Do not rely on the Chromium renderer sandbox as a security boundary in this build; production release requires a supported, independently verified sandboxed configuration. Profiles requiring proxy containment remain blocked by `ProxyRepository.EnsureRuntimeReady`; the test fixtures do not prove system-wide containment. WebGL workers and other graphics, Canvas, audio, font, screen and network surfaces remain observable. Compatibility with every website is not established.

## Build and verification

Build on Windows x64 with the .NET 8 SDK and the repository's pinned CefSharp dependencies. The Windows workflow publishes a self-contained application, packages it, verifies the archive contents and runs the extracted-browser smoke test. Its run records and the generated SHA-256 sidecar provide the actual final-commit package provenance; consult the release PR for the completed run URLs and hash. Package creation alone is not proof of HTTPS navigation or all privacy functionality. Manual and automated results must be reported with their actual scope.

---

## Day 3 Checklist: Dropping Legacy `CefSharp.WinForms.NETCore` (Post-Day-2 VM Sign-Off)

During Day 2 verification, `CefSharp.WinForms.NETCore` (`154.0.340`) remains compiled only behind explicit `--engine=cef-legacy` while standard profile launches (`AegisBrowser.exe` and `AegisBrowser.exe --profile=<Name>`) run Microsoft Edge WebView2 (`Microsoft.Web.WebView2` `1.0.4370.26`). Once Day 2 disposable Windows 11 VM evidence (`verify-release-a-vm.ps1`) passes, remove the ~200 MB unpatched `libcef.dll` payload cleanly on Day 3 as follows:

1. **Project References (`.csproj`):**
   - `AegisBrowser/AegisBrowser.csproj`: Remove `<PackageReference Include="CefSharp.WinForms.NETCore" Version="154.0.340" />`.
   - Archive or conditionally exclude the legacy CEF-only test harnesses (`AegisBrowser.BrowserTests/AegisBrowser.BrowserTests.csproj` and `AegisBrowser.FilteringTests/AegisBrowser.FilteringTests.csproj`) in favor of WebView2 acceptance and `ReleaseAParityTests`.
2. **Application & Core Source Files:**
   - `AegisBrowser.Core/BrowserEngineSelection.cs` & `ExperimentalProxyCapabilities.cs`: Remove `--engine=cef-legacy` / `BrowserEngine.CefSharp` so only `BrowserEngine.WebView2` (and synthetic qualification modes, if retained) remain.
   - `AegisBrowser/Program.cs` & `AegisBrowser/MainForm.cs`: Remove the `CefSettings` / `Cef.Initialize` / `Cef.Shutdown` legacy fallback branch and CEF-only fields (`ChromiumWebBrowser? Current`, `letterboxZoomTimer`, `BrowserKeys`).
   - Delete CEF-only wrapper files in `AegisBrowser/`: `BrowserView.cs`, `CefBrowserTab` in `IBrowserTab.cs`, `ChromiumProxyInstaller.cs`, `FilteringResourceHandler.cs`, `FingerprintSurfacePolicy.cs`, `HistoryNavigationTracker.cs`, `ProxyAuthenticationSession.cs`, `SecurityHandlers.cs`, `ThirdPartyCookiePolicy.cs`, and `WebRtcPrivacyPolicy.cs`.
3. **Redistribution Notices & Packaging Scripts:**
   - `third-party-licenses/`: Remove `CefSharp-LICENSE.txt`, `CEF-LICENSE.txt`, `CEF-CREDITS.html`, and `CEF-RUNTIME-HASHES.json`; update `third-party-licenses/README.md` and `.gitattributes` so only `.NET 10.0.15`, `Microsoft.Web.WebView2 1.0.4370.26`, and `SQLitePCLRaw 2.1.13` notices remain.
   - `tests/acceptance/verify-published-runtime.ps1` & `scripts/package-portable.ps1`: Remove checks for `libcef.dll`, `CefSharp.BrowserSubprocess.exe`, `CefSharp.BrowserSubprocess.Core.dll`, `verify-cef-runtime-manifest.ps1`, and `verify-cef-notices.ps1`.
   - `AegisBrowser/PreviewStatus.cs` & `docs/release-blockers.json`: Update `A_core` blockers (`A-SANDBOX-01`, `A-ENGINE-01`, `A-VIEWPORT-01`, `A-SHUTDOWN-01`, `A-RUNTIME-01`, `A-RELEASE-01`) with the recorded Day 2/3 Windows 11 VM hashes and remove `[DEVELOPMENT PREVIEW]` labels for the signed Release A tag.
