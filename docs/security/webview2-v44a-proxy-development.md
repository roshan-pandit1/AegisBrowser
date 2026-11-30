# V4.4A experimental proxy development

This is a development-only loopback experiment. It neither authorizes protected
profiles nor establishes an operating-system network boundary. Release A and
Release B remain NO_GO.

## Existing implementation

| Area | Existing implementation and scope |
| --- | --- |
| Configuration | `ProxyDraft` and `ProxyValidation` validate saved intent; `ProxyRepository` associates revisions with a leased profile. A non-Direct draft requires proxy use. |
| Credentials | `ProxyCredentialVault` uses Windows DPAPI for profile/credential identifiers. Its encryption is not itself bound to an upstream host and port; endpoint association must be enforced by a caller. |
| CEF | Fixture-level Chromium preferences cover HTTP and unauthenticated SOCKS5. The HTTP Basic challenge handler is experimental and single-attempt. These do not authorize production startup. |
| Startup | `ProxyRepository.EnsureRuntimeReady` continues to reject required or interrupted proxy profiles. `ProtectedProxyPreparation.CanStartProtectedBrowsing` remains false. |
| WFP | The existing supervisor targets a synthetic AppContainer identity and IPv4/TCP fixture. It is not a verified WebView2 process-tree boundary or production service. No policy is installed here. |

## Gateway and WebView2 fixture

`LoopbackProxyGateway` is an isolated experimental listener with an explicit
allowlist of literal loopback destinations. It is not a general proxy: only its
documented and tested modes are supported. Local processes that can connect to
the listener can use its approved destinations; loopback does not provide client
identity or protection from the same user. No proxy credential is put in a URL,
command line or diagnostic. Never use it to authorize a protected profile.

The fixture implements HTTP forward and CONNECT over an unauthenticated HTTP
upstream, and SOCKS5 upstream routing with no authentication or synthetic
username/password credentials. Its accepted HTTP requests are limited to GET,
HEAD and CONNECT; it strips client headers and does not support general request
bodies. Hostname targets and external addresses are rejected. HTTPS upstream
transport uses `SslStream` with the default certificate and identity checks;
only rejection of an untrusted upstream has been observed. A successful trusted
HTTPS upstream is NOT_RUN, pending separate trust authorization. HTTP proxy
authentication and credential-vault binding are not implemented in this gateway.

The standalone loopback fixture passed 19 checks, including independent matching
upstream and destination observations for HTTP, CONNECT, unauthenticated SOCKS5
and synthetic authenticated SOCKS5. Rejected authentication, a malformed SOCKS
reply and an unavailable HTTP upstream produced no destination receipt by the
observed request completion. A direct positive canary established that the
destination observer could see direct connections. These cases do not verify
hostname DNS behavior, TLS destination validation through CONNECT, IPv6 routing,
all timeout and shutdown races, or anything outside their observation window.
The HTTPS-upstream negative fixture passed eight checks, including rejection of
an untrusted certificate with no trust-store change and malformed CONNECT replies.

At 03:43 UTC on 2026-11-30, a synthetic MainForm run observed an HTTP request
at both the HTTP upstream and destination, with matching source-port evidence;
the independent direct canary was observed and the app exited with code zero.
The sanitized trace is `artifacts/webview2-v44a-proxy-mainform.jsonl`. This is
one route through a fixture, not a general proxy or containment result.
At 03:48 UTC a second run observed the positive route, then stopped the test-owned
upstream and received an explicit HTTP failure. The destination observed no new
receipt through completion of that navigation; the application exited with code
zero and its synthetic lease could be reopened. The earlier offline-test attempt
failed in its UI Automation observer with a stale element before the upstream was
stopped. Both traces are preserved as `artifacts/webview2-v44a-proxy-mainform-offline.jsonl`
and `artifacts/webview2-v44a-proxy-mainform-offline-r2.jsonl`. The observer was
corrected to handle stale elements; the first run is not counted as a route result.
The extracted development candidate repeated the positive route, stopped-upstream
failure and normal lease-releasing shutdown successfully; its sanitized trace is
`artifacts/webview2-v44a-proxy-packaged-offline.jsonl`.

The explicitly selected WebView2 synthetic main window can opt into the fixture
by setting both `AEGIS_EXPERIMENTAL_PROXY_UPSTREAM_PORT` and
`AEGIS_EXPERIMENTAL_PROXY_DESTINATION_PORT` to distinct numeric ports. The
application creates a gateway bound to IPv4 loopback, with a single approved
IPv4 loopback destination and an unauthenticated IPv4 loopback HTTP upstream.
The More menu exposes a test of that exact destination. Normal profile selection
is still rejected, and this option is unavailable in the default CEF path.

The pinned SDK exposes `AdditionalBrowserArguments`, a generic switch facility,
not a typed, independently enforced proxy API. Its documentation allows policy
or environment overrides, and the same user-data folder shares a browser process;
different environment options can conflict. The fixture uses an experimental
proxy switch and loopback-bypass override, but their effect must be established
at the upstream and destination for each tested run. A listener-ready state is
not a successful route, and neither is proof about background connections,
DNS, UDP or other processes. Changing a proxy requires closing the old browser
environment and creating another; live switching is not implemented.

The state tracker records observations with profile and generation identities.
It does not authorize networking; stale callbacks cannot turn a replacement
gateway into a connected state. The main-window fixture refuses application
navigation when its tracked listener has stopped. It cannot guarantee that a
browser or operating-system process makes no other connection.

## Qualification still required

Before protected-proxy activation, independently bind the actual WebView2 browser,
renderer and network-service identities to an enforced boundary; test IPv4 and
IPv6, TCP and UDP/QUIC, DNS and encrypted DNS, WebRTC/STUN, background requests,
filter installation, teardown and crash/recovery. Verify fail-closed behavior
with endpoint observations and unaffected positive controls. Do not install WFP
policy or change firewall settings on the development laptop for this work.
