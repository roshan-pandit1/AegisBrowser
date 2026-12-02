# V4.4B development candidate and evidence

This candidate does **not** establish a Windows-enforced browser kill switch.
Protected proxy profiles remain blocked; Release A and Release B remain NO_GO.
No WFP filter, service or driver was activated or installed for this work.

The reviewed V4.4A.3 checkpoint is local commit
`b887d7e8cd3c422127420308543da4ba2746b7a8`. The V4.4B source changes are
additional uncommitted work. Earlier archives and evidence remain preserved.

`artifacts/AegisBrowser-V44B-development-20261201r1.zip` is 211,406,248
bytes and has SHA-256
`6E0A074A76AC5456AB8B0D2DC02E8B861269C08DF0268A67A9C3DEE99C63D9E9`.
Its embedded manifest SHA-256 is
`0E07236DF8EC336C7E587EBCBC5A6BB43E38456F359FFBA63BE84EA69BDC24AB`.
The application apphost SHA-256 is
`2B578B8DCC61FC257CFEFDBDEF68C354954EA7F2F95673B3917B0DA1680BF27A`.
The managed application SHA-256 is
`073A5C6EDFD67F7D5A053E181422D2B3C92AC6BD73F6D5A76EDC25B78E7589AC`.
The managed core SHA-256 is
`72F509C58F8099030F5981D842DAF2752FCFCE5D39E2F533EF017BD63F1F9BB4`.
All 317 payload entries were independently checked in both the ZIP and the
extracted app, and all 104 recorded source identities were rechecked. The
verification checked duplicate, unsafe, special-file and reparse paths.
The candidate includes the actual application and a dormant synthetic gateway
helper. Its native WFP research source has not been compiled. Package integrity
is not publisher authentication, functional acceptance or security qualification.

The application and synthetic gateway helper built offline with zero warnings
and errors, as did the network mock, boundary and gateway protocol test
projects. The earlier model revision passed 63 mock checks, but its source and
binary hashes were not captured; the final model adds review fixes and its
rebuilt runner was blocked before execution by Windows Application Control.
Three new assertions and the final mock suite are NOT_RUN. Ten boundary checks
passed before the final core revision; final boundary and gateway protocol
execution is BLOCKED. See `tests/network-enforcement-mock/EXECUTION-EVIDENCE.md`
and `webview2-v44b-application-control-investigation.md`.

On 2026-12-01 the existing transferred, lifecycle, V4.1 and proxy-state
regression executables were each attempted in the restricted context. Each
was blocked before test code ran with `An Application Control policy has
blocked this file` and exit code 1. Previous V4.4A.3 results remain historical;
they are not a passing V4.4B rerun. No alternate launcher or policy change was
used. Native WFP self-tests are NOT_RUN because no C++ compiler is installed.

Browser-level SOCKS5 and IPv6, authenticated two-profile credential
separation, stronger pre-exit lease-release evidence, service-worker positive
controls and trusted HTTPS upstream/destination TLS remain unqualified. Scoped
A-to-B switching and a degraded-health status were observed in the prior
V4.4A.3 candidate only; the request association was temporal rather than
authenticated. A periodic health status is not network containment. Real
activation requires a separate, concrete approval in an authorized disposable
environment; `webview2-v44b-network-enforcement.md` describes its required
scope, independent controls, recovery and connectivity risks.

For a future *first deny-only fixture test*, the proposed narrow scope is one
freshly created synthetic AppContainer package SID and its retained fixture
process/job, with four test-owned persistent blocks at AUTH_CONNECT for that
SID: IPv4 TCP, IPv4 UDP, IPv6 TCP and IPv6 UDP. These proposed blocks deny
those protocols to **all** destinations for that SID, including loopback;
they do not authorize a gateway. Proposed receivers are `127.0.0.1:49751`
for TCP and `[::1]:49752` for UDP, with a separate unrestricted positive-control
process. Preflight must show those ports are available and record their actual
listeners. The normal browser, existing WebView2 processes, other AppContainer
SIDs, services, firewall rules and Codex are outside the intended scope.

This is not yet an actionable activation request: the dormant class has no
activation entry point, its native controller has not been compiled or signed,
and the disposable VM identity, new package SID, controller/fixture hashes,
provider/sublayer/filter GUIDs, recovery operator and rollback evidence do not
exist yet. Once those exact values and preflight results are available, present
them for separate approval before installing any filter. Use an out-of-band VM
console and snapshot, retain the exact owned-key
ledger, stop the fixture and confirm its job is empty before verified deletion,
and leave uncertain objects untouched for authorized recovery. Even this
SID-scoped plan could disrupt connectivity if identity or rule scope is wrong.
