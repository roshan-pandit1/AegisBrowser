# V4.3 local functional observations

These are development observations on the authorized Windows x64 laptop, not
security qualification or a production-readiness decision. The synthetic profile
is separate from normal browser profiles. Release A and Release B remain NO_GO.

The V4.2 source checkpoint is `a98e88908f7717a5d7e0d8594ef2419aa1cf89ff`.
The V4.3 development package was built offline from that checkpoint plus the
uncommitted V4.3 working tree. Its manifest contains 260 files and independent
verification found 260 files and zero mismatches. SHA-256 values:

- Manifest: `D217F9E3773371BC2FB4F7D2B1CEDBBBFC89F02535CB9B89C439ED4852090817`.
- Executable: `82E4345F20DB22FC5656718AD235CA7C62A25153989EA9A89F69F77030EA3592`.
- Managed application: `4395F3153988B2FF7D4C8801F842C181E6422E4D5EACA0247D067C99574598F3`.
- Core assembly: `F93BA305827CBAE39BBC5DDBCFF787B7ABC9A864B1A4F76CEDFBCE4591F3BF85`.

The packaged MainForm run on 2026-11-30 UTC used a new synthetic profile and
UI Automation. It observed startup, the two permitted synthetic pages, UI
rejection of an unapproved address, back, forward, Home, tab creation and tab
closure. Toolbar-driven F11 entered and exited fullscreen, zoom status changed
and reset, Ctrl+F opened find, and native find started; rendered zoom and find
match counts were not independently checked. The application exited with code 0,
the profile lock could be opened exclusively afterwards, and all six captured
WebView2 child identities had exited at the post-exit observation. A snapshot
cannot establish complete process-tree quiescence. The sanitized event record is
`artifacts/webview2-v43-packaged-runtime.jsonl`.

An earlier run with the same executable and managed hashes observed Ctrl+L with
the WebView document focused. The packaged run's focus attempt selected a pane,
so its content shortcut result is INCONCLUSIVE; the next test is a repeatable
native focus mechanism with explicit focus identity. Rejected-address network
silence is INCONCLUSIVE because this fixture has no independent network observer.
It is not a containment test.

Regression checks observed: transferred checks 337; lifecycle primitives 49;
integrated policy 49; storage helper 12; strict loopback 14; and the JavaScript
mock check passed. The qualification shell's controlled HTTP and rejected TLS
fixture completed with application exit code 0 and released its profile lease.
TLS validation remained enabled. One test-created CNG key identity was visible
while its fixture was active and absent after disposal; this is not a claim about
other keys or secure erasure.

The default CEF path has not been migrated to the adapter and its guarded native
regression suite was not run. MainForm held-deferral close, crash/recovery,
additional keyboard shortcuts, actual CEF and WebView policy equivalence, and
independent proxy/no-direct-fallback verification remain NOT_RUN or BLOCKED as
detailed in the parity and capability matrices. No trust store or machine network
policy was changed.
