# Development proxy health observations

The periodic monitor performs a bounded, single-flight HTTP probe through the
selected loopback gateway to an approved loopback fixture. Its observations are
tagged with the route generation and a monotonic sequence and timestamp. A
response labeled reachable is only a response from that path: an intermediary
can synthesize it. An independently observed fixture receipt is required to
establish the controlled route. Neither observation proves network containment.

Probe results must not be combined with the gateway's shared `LastFailure` to
attribute a failure to a particular request. Concurrent browser requests and
probes can change that value. The current probe has no per-connection result
channel, so an authentication failure for a specific probe is **not established**.
A future channel would need bounded registration, cancellation and lifetime
handling for the accepted local connection; a local endpoint correlation would
still not authenticate the connecting process or the upstream peer.

The gateway records an HTTP 407 as `Http407Observed`, and returns a closed
failure response. A forwarded 407 can originate at the destination or an
intermediary. The loopback regression sends an actual destination-generated
407 through an independent forwarding proxy to test this distinction. A 407
before CONNECT tunnel establishment is likewise only a challenge observed on
the configured connection, not authenticated proof of its source. SOCKS5
`AuthenticationRejected` now means that a valid-version username/password
authentication response carried a failure status. The shared diagnostic
cannot attribute that exchange to a particular probe, authenticate the remote
process, or prove why the exchange failed. Unexpected method selection and
malformed response versions are not classified as credential rejection.

The monitor is stopped and awaited when its route is closed; a cancellation
request alone is not completion. The consumer must reject stale generations,
marshal observations to the owning UI thread, and keep navigation blocked
after unsuccessful health checks until an explicit successful reconfiguration.
These development observations do not qualify protected-proxy profiles.

## Packaged MainForm observations, 2026-11-30

The separate V4.4A.3 development archive
`artifacts/AegisBrowser-V44A3-development-20261130r1.zip` has SHA-256
`814EC6DC8540BC89A218A6B424E7ACA62BDE37888611A94D654B1F4C016D8B54`.
Its manifest SHA-256 is
`FD5DB0366B9BA157D3585A8B0165B6D423B13B7B6A3A90410803F1208FC674F7`.
The offline build had zero warnings and errors; all 272 payload members were
reopened and hashed, and 90 source identities are recorded in the manifest.

One packaged settings run with a fresh synthetic profile independently
observed the direct-route positive control, authenticated proxy Test, Apply,
browser navigation, and destination receipts. Disconnect removed the browser
controls; the application and observer exited with code zero. Both profile
lock files were available after process exit, which does not distinguish orderly
application release from Windows closing process handles. Evidence:
`artifacts/v44a3-settings-77871b82cb2c40cbb1fbc7fb23062768.log`.

One packaged A-to-B run independently observed startup and browser traffic via
A, then the replacement preflight and a second request via B with destination
receipt temporally coincident with host 2 navigation. Attribution of that
request to the navigation is an inference: the observer recorded no unique
response marker or authenticated dispatch identity. Lifecycle records report host 1 disposal and observed
browser-process exit before host 2 initialization; both controls report STA
ownership. Stopping the active B fixture then produced a visible navigation
failure with no destination receipt through that request. This is an active
upstream outage, not a test of switching to an unavailable replacement. The
application and observer exited zero; the profile lock was available after
process exit, subject to the same limitation above. Evidence:
`artifacts/v44a3-switch-8027328b14014db99773b36041f887f9.log`.

Preserved non-passing observations include a sandboxed startup that could not
reserve a qualification directory (PID 10496, retained), and two switch
observers that stopped before switching because their UI Automation assumptions
about a document or tab identity were false (PIDs 16200 and 18144, retained).
Their logs begin `v44a3-settings-3b150de`, `v44a3-switch-6c416fea`, and
`v44a3-switch-2a38304e`. After its observer exited and stopped its fixtures,
PID 16200 displayed a degraded fixture health status and blocked navigation;
the read-only UI Automation capture is
`artifacts/v44a3-switch-uia-observation-58e78ddc700642fab20b45ec1de54b89.txt`.
No retained process was terminated by the tests. The successful runs used an
approved execution context outside the filesystem sandbox so qualification
profile reservation could access its directory ancestors.
