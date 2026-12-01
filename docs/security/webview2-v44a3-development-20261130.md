# V4.4A.3 development observations

This development build preserves the V4.4A.2 loopback gateway and restricts
destinations to the controlled qualification fixture. Protected-proxy profiles
remain blocked. Release A and Release B remain NO_GO. Nothing here establishes
DNS, UDP, QUIC, WebRTC, browser subprocess or background-traffic containment.

## Changes carried into the MainForm

The synthetic MainForm now holds the retained-handle profile reservation and
its lease until browser controls have drained and the exits of known browser
process generations have been observed. A missing exit observation or partial
initialization can leave the reservation and route blocked; a future recovery
must independently establish the relevant process state. This observation is
not proof of complete native quiescence. Diagnostics include bounded,
sanitized process-exit and form-lifecycle records.

Proxy startup, managed apply and fixture switching block application navigation
until a bounded local fixture response is received and the specific replacement
WebView2 host is ready. Failed probes or initialization remain blocked. The
periodic monitor uses single-flight, bounded loopback checks, tags observations
by route generation, ignores stale observations and latches a failed check
until explicit reconfiguration. It waits for actual monitor completion on
shutdown. A fixture response can be synthesized by an intermediary and is not
independent proof of destination receipt or network containment. The gate
controls application-dispatched navigation; it cannot revoke existing native
browser traffic.

HTTP 407 is recorded as an observation without attributing its source. A valid
SOCKS5 authentication-stage failure is distinguishable from malformed protocol
data, but the shared gateway diagnostic cannot attribute a concurrent request
to a specific probe. See `webview2-v44a3-proxy-health-observations.md`.

## Offline candidate and checks

`artifacts/AegisBrowser-V44A3-development-20261130r1.zip` contains the actual
development application and dependencies. Its build from the dirty working
tree used HEAD `1ce0dae039b462e9f207314dd9ae900813b75811` plus the source
inventory in the manifest, and reported zero warnings and errors. The archive
is 193,532,182 bytes, SHA-256
`814EC6DC8540BC89A218A6B424E7ACA62BDE37888611A94D654B1F4C016D8B54`;
manifest SHA-256
`FD5DB0366B9BA157D3585A8B0165B6D423B13B7B6A3A90410803F1208FC674F7`;
apphost SHA-256
`92D195D1BC5ACA44906ED93DA5AE34D28A0F38E7FAFAC81C16FFF83A6784A061`.
Managed application SHA-256
`A2469CD1B1A2EE27918983EBF4B8D52C0492F8CE3D80BDB4BB897A581E407076`.
The apphost alone does not identify the managed application; use the complete
manifest and archive identity. The 272 payloads and 90 source entries were
independently rechecked against the ZIP and extracted directory, including
unexpected, duplicate, unsafe and reparse paths. The archive is a development candidate, not a release or security
qualification.

Current-source offline checks: 337 transferred synthetic checks, 49 lifecycle,
49 V4.1 integration, 241 proxy state, 62 loopback gateway, 14 monitor and 11
health checks. The profile-reservation suite reported 15 checks; symbolic-link
creation remained NOT_RUN because the needed privilege was unavailable. The
loopback tests include independent controlled proxy and destination
observations; they are not browser-level or network-containment evidence.

The separate V4.2 runtime observations are in
`webview2-v42-targeted-runtime-20261130.md`. They do not automatically apply
to this newer application build.

The first packaged MainForm settings attempt used a fresh synthetic profile but
did not reach the MainForm: the observer timed out and a read-only UI
inspection found the startup error “A qualification directory could not be
reserved.” Its process, PID 10496, was left running. The sandbox context and
cause require separate investigation; this is not proxy functional acceptance.
Evidence is `artifacts/v44a3-settings-3b150de7049a4c08897bf49f0d25af4b.log`.

A second fresh-profile run with authorized access outside the filesystem
sandbox reached the packaged MainForm and proxy settings. The scoped test
observed a direct-route positive control, saved synthetic HTTP credentials,
Test and Apply, upstream and destination receipts associated in time with
browser navigation, Disconnect, and natural application exit code
zero. Both profile lock files were available after exit. Since Windows also
releases process handles at exit, this is not independent proof that the
application released its lease before process exit. Evidence is
`artifacts/v44a3-settings-77871b82cb2c40cbb1fbc7fb23062768.log`.

The first A-to-B observer saw a successful direct-route positive control,
startup health request and browser route at the controlled upstream and
destination. It then failed before switching because it searched for the
original synthetic document after navigation to the fixture. The observer left
PID 16200 running; no switch result follows from this attempt. Evidence is
`artifacts/v44a3-switch-6c416fea512d4a63be3f0c5a3b6669e8.log`.
After the observer stopped its fixtures, a timestamped read-only UI Automation
observation of that retained application displayed “Fixture check degraded;
navigation blocked until reapply.” This is a status observation, not proof
that native traffic was contained. See
`artifacts/v44a3-switch-uia-observation-58e78ddc700642fab20b45ec1de54b89.txt`.
A retry again observed startup and browser traffic but the transient tab
identity was unavailable; it stopped before switching and retained PID 18144.
Its evidence is `artifacts/v44a3-switch-2a38304e02a54fe1babf22cd3b8f86ef.log`.

A third run successfully observed the packaged MainForm's A-to-B switch:
the controlled A upstream and destination saw the initial browser request,
the replacement B upstream and destination saw a preflight and a subsequent
request temporally coincident with host 2 navigation, and the synthetic page
reappeared. The latter request's attribution to that navigation is an
inference; the observer did not capture a per-response marker and cannot
authenticate dispatch ownership. It also observed
an active-B outage and visible navigation failure with no destination receipt
through that navigation; it did not test switching to an unavailable
replacement. The run ended with natural process exit zero and a profile lock
available after exit. The latter does not distinguish deliberate lease release
from Windows handle release. Evidence is
`artifacts/v44a3-switch-8027328b14014db99773b36041f887f9.log`.

On 2026-12-01, a separate packaged MainForm test switched from fixture A to a
replacement B whose loopback port had been independently observed refusing
connections. The application showed a blocked status and no synthetic
document; an attempted navigation produced no observed A or destination
receipt during the following two-second window. It then exited with code zero;
the profile lock was available after exit. This is bounded application-level
evidence, not proof of native network containment. The observer's initial A
receipt count could include a health probe, so that initial count is not proof
of browser request ownership. Evidence:
`artifacts/v44a3-unavailable-5b7456ef886343ff84aaf38c7ccd7194.log`.

A separate two-profile HTTP loopback run used distinct fresh synthetic profiles,
independent proxies and origins, and direct-origin positive controls. Each
application displayed a fresh destination response marker correlated by socket
observations to its own proxy and origin; the other route had no observation
during that scoped check. Both applications and the observer exited zero, and
profile locks were available after process exit. These markers correlate the
observations without authenticating request ownership. This unauthenticated
fixture does not establish credential separation, browser-process isolation or
general traffic containment. Evidence:
`artifacts/v44a3-two-profile-1df96d4c60dc4007ba2ba168922f1852.log`.
Its SHA-256 is
`831A362365C3888E0376EBFBD8D5FE07138E59057553D6DE22721A22FB49C444`.
The executed helper's source SHA-256 is
`EDC94A2B08DBC9066176BAEB25661FA077A86963B51F3778D62AC0616B8C7DBD`
and managed DLL SHA-256 is
`791039FF365AC4AEEE579D11F6C5AEE806B1198F1BF426A165474B0C2581A153`.
The prior observer invocation failed argument validation before fixtures or
browser processes were created; its exact validation cause is unknown. It is
retained in `artifacts/v44a3-two-profile-0fdf2aa78faf4bb78760c3705841cb17.log`.

The new browser-level authenticated SOCKS5 observer and synthetic invalid
credential and destination self-checks compile, but Windows Application Control
blocked its updated helper before those checks ran. No alternate launcher or
policy change was used. See `webview2-v44a3-socks-test-blocker.md` for the
command, hashes and scope. Browser-level SOCKS5, browser-level IPv6, and
trusted-HTTPS upstream/destination qualification remain unqualified.
The prepared `--settings-ipv6` observer builds offline and uses an
authenticated IPv6-only `::1` upstream with an IPv4 loopback destination and
fresh response-marker correlation. It has not been executed; it would not test
an IPv6 destination or browser-to-gateway IPv6. Its invocation and limits are
documented in `tests/proxy-gateway-loopback/README.md`.

At 2026-12-01 06:41 +05:30, the earlier retained PIDs 10496, 16200 and
18144 were no longer present in the process list. Later records in the two
switch logs include message-loop return and exit intent, but no independent
OS exit code was captured for those attempts. Their disappearance does not
establish how they exited and does not turn either failed observer into PASS.
