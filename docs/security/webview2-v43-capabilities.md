# WebView2 privacy and proxy capability inventory

This inventory describes the V4.2 qualification baseline and requirements for
the V4.3 experimental main-window work. It is not a statement that a new
adapter has passed native tests, that traffic is contained, or that WebView2 is
production-ready. The qualification shell has only fixed synthetic pages and
fixture-generated loopback document URLs. Normal CefSharp browsing remains the
default. Release A and Release B remain **NO_GO**.

Statuses below describe implementation in the qualification baseline, not
general browser support. `DENIED` means the handler intends to deny the named
operation; it does not by itself prove that every engine-originated event or
network path is covered. `UNVERIFIED` means the indicated coverage has not been
established for WebView2. Native findings are limited to the fixtures and builds
identified in [the V4.2 result record](webview2-v42-local-functional-results.md).

## Privacy and profile policy

| Capability | Existing CefSharp path | WebView2 qualification baseline / needed qualification |
| --- | --- | --- |
| Navigation | Main-frame `BrowserPolicy.IsWebUrl` rejects unsupported schemes and embedded credentials; `about:blank` is separately permitted. | **LIMITED:** qualification controls dispatch exact synthetic or fixture-generated loopback URLs and reject other observed navigations. Validate address input *before* dispatch: WebView2 documents that an HTTP GET can occur while a cancellation handler is responding. Test redirects, frames and unexpected requests independently. |
| Network rule lists and exceptions | `PrivacySession` and `FilteringResourceHandler` apply the saved mode, lists, exceptions, domain and resource-type rules to observed CEF requests. | **UNVERIFIED:** no transfer of the profile's CEF request-filter behavior is established. The existing filter permits main-frame navigation and permits requests on regex/budget exhaustion; pause also allows. It is not a fail-closed or OS-level network boundary. Map request type, initiator and top-level identity before applying it to real WebView2 requests. |
| Request interception coverage | CEF request-handler coverage is specific to its handlers and request contexts. | **UNVERIFIED:** the qualification host uses the deprecated two-argument `AddWebResourceRequestedFilter`; the pinned SDK explicitly warns it behaves unexpectedly for iframes. The source-kind overload has separate shared/service-worker ownership requirements. Neither proves interception of all engine, worker, resolver or OS traffic. |
| Tracking prevention | Aegis rule lists are explicit and separate from Chromium's other policies. | **UNVERIFIED:** the pinned WebView2 SDK exposes `EnableTrackingPrevention` and `CoreWebView2Profile.PreferredTrackingPreventionLevel`; the qualification host does not map Aegis Standard/Strict/Custom modes to them. Edge tracking prevention is not equivalent to Aegis lists or third-party-cookie blocking. |
| Third-party cookies | `ThirdPartyCookiePolicy` applies and reads back a CEF preference; if the user requested blocking and it is unavailable, `MainForm` prevents tab creation. | **UNVERIFIED:** a WebView2 `CookieManager` exists, but its presence does not establish an equivalent third-party-cookie blocking policy. Do not silently permit a profile requiring that policy. Test same-site, third-party, redirects, partitioning and persistence with independent endpoints before claiming support. |
| WebRTC non-proxied UDP | `WebRtcPrivacyPolicy` applies/readbacks the opt-in CEF preference and blocks tab creation if requested and unavailable. It does not claim containment. | **UNVERIFIED:** no equivalent WebView2 restriction is established. A requested restriction cannot be treated as active from a generic proxy setting. Independent UDP, ICE/STUN, IPv4/IPv6 and DNS observations are required. |
| Permissions and media | `OriginPermissions` permits only supported, origin-checked native prompts; other requests are denied. | **DENIED in qualification handler:** permission requests are denied. This differs from CEF's supported prompt behavior. WebView2 documents that permission decisions are persisted by default unless `SavesInProfile` is disabled; check prior decisions and persistence semantics before exposing a real profile. |
| Popups and external protocols | `SafePopups` permits limited user-gesture web popups and tracks their native lifetime; unsupported external navigation is blocked. | **DENIED in qualification handlers:** `NewWindowRequested` is handled without creating a window; external URI scheme launch is canceled. Popup parity, opener semantics and late-callback shutdown require separate implementation and native tests. |
| Downloads | `DenyDownloads` rejects downloads. | **DENIED in qualification handler:** `DownloadStarting` is canceled and handled. Retain denial in experimental main-window mode until a separate download implementation is qualified. |
| Storage and cookies | Existing profile data belongs to the leased CEF profile; backup/export restrictions remain unchanged. | **LIMITED:** V4.2 fixture observations covered two synthetic user-data folders for script-visible cookies, localStorage, sessionStorage, IndexedDB and Cache Storage, including restart. This does not establish OS isolation, HttpOnly-cookie parity, service-worker coverage or compatibility with an existing CEF profile. Never reuse or migrate CEF storage implicitly. |
| Profile and persistence | Profile metadata, privacy settings and proxy settings are associated with the active lease. | **LIMITED:** qualification uses fresh GUIDs, separate user-data folders and the existing lease. Reusing an ordinary profile requires explicit profile identity, lease lifetime and compatibility checks; do not infer them from a folder name. |
| Diagnostics and crash data | CEF privacy/session diagnostics expose bounded origin-only observations; application log behavior depends on the path. | **UNVERIFIED:** qualification journal emits bounded enum/counter events. Pinned WebView2 documentation says custom crash reporting defaults to false and Windows consent applies. Do not infer absence of vendor or OS diagnostics, and never log full URLs, headers, cookies or credentials. |
| Letterboxing, WebGL and remote fonts | Profile settings can enable these existing CEF-specific features; documented coverage is limited. | **UNVERIFIED:** no matching behavior is established. A profile requiring unsupported security-sensitive settings must not be advertised as protected or silently run without the requested policy. |
| TLS and certificate errors | CEF certificate errors are not overridden to allow a bad certificate. | **LIMITED:** the V4.2 loopback negative test observed `CertificateIsInvalid` with normal WebView2 validation and no trust change. This tests one untrusted-certificate case, not full TLS or all certificate decisions. |

## Proxy and authentication

| Capability | Current behavior and boundary |
| --- | --- |
| Saved configuration | `ProxyValidation` validates protocol, endpoint and authentication reference; a configured non-Direct proxy must have `RequireProxy=true`. Configuration is saved intent, not running enforcement. |
| Profile association | The proxy repository requires the matching live profile lease. Preserve that binding and the profile revision when preparing an engine environment; do not reuse an environment configured for another profile. |
| Startup authorization | `Program` calls `ProxyRepository.EnsureRuntimeReady` for regular CEF profiles; that method rejects a non-Direct configuration or interrupted marker. `ProtectedProxyPreparation.CanStartProtectedBrowsing` remains false. No WebView2 result, UI selection or proxy preference may override either gate. |
| HTTP/SOCKS/HTTPS routing | The repository includes controlled CEF routing research. Those results do not establish WebView2 support. The pinned WebView2 environment exposes `AdditionalBrowserArguments`, but its SDK documentation warns about overrides and ignored malformed switches; a set argument is not evidence of proxy receipt, routing, DNS behavior or no direct fallback. Do not interpret an argument as a supported profile-bound security API. |
| Credentials | Existing CEF `ProxyAuthenticationSession` is an explicitly experimental, isolated, single-attempt Basic HTTP proxy handler, not general production authentication. The WebView2 `BasicAuthenticationRequested` event covers site and proxy challenges. Proxy-only identity, credentials, lifetime, retries and concurrent challenges need separate tests before credentials can be supplied; never supply a proxy credential to a site. |
| Failure and recreation | **UNVERIFIED:** WebView2 initialization failure, proxy loss, authentication failure, environment reuse/recreation and profile changes have not been shown to prevent direct traffic. Failure to establish the required policy must leave protected browsing blocked. |
| OS containment | **NOT IMPLEMENTED:** browser settings do not prove containment. Independent OS-level evidence must cover the actual browser and child identities, IPv4/IPv6, TCP/UDP, DNS, WebRTC, service/policy loss and cleanup before protected-proxy activation. No firewall, WFP or host network changes are implied by this document. |

## Source and next tests

Application code: `AegisBrowser/Program.cs`, `SecurityHandlers.cs`,
`FilteringResourceHandler.cs`, `ThirdPartyCookiePolicy.cs`,
`WebRtcPrivacyPolicy.cs`, and `WebView2QualificationHost.cs`; core policy:
`PrivacySession.cs`, `PrivacyConfiguration.cs`, `NetworkFilters.cs`,
`ProxyConfiguration.cs`, `ProxyRepository.cs`, and `ProtectedProxyStartup.cs`.
The pinned package is Microsoft.Web.WebView2 `1.0.4370.26`; its local
`Microsoft.Web.WebView2.Core.xml` documents the environment, authentication,
interception and tracking APIs discussed above.

Next discriminating tests should use distinct disposable profile roots and
loopback endpoints: observed positive and negative request delivery for each
implemented rule and source kind; permission and popup decisions with a live
profile; and, separately, any proxy experiment with independent proxy and
destination counters, unavailable-proxy behavior, credential isolation and
shutdown checks. A passing local fixture does not demonstrate containment or
authorize protected startup.
