# V4.4B.3 development candidate and current evidence

This is not an operational native enforcement controller or a qualified kill
switch. The reviewed V4.4B.2 checkpoint is commit
`17c6029585a32b0988d98fb8a7ddcaeb271f1b20`; V4.4B.3 changes are uncommitted.
No WFP filters, firewall rules, services, drivers or security settings were
installed or activated. Protected-proxy profiles remain blocked. Release A
and Release B remain NO_GO.

`artifacts/AegisBrowser-V44B3-development-20261202r1.zip` is 211,857,291
bytes; SHA-256
`A6DAE593783DDAD3315190E121C2DF8E6CE1A27D9FC1BE6058A7C146C864257A`.
Embedded manifest SHA-256:
`FB4DDA35CC4F47688F3272735431264CF9D6DE38A81BB8E7C6A70E7FB5ACB197`.
Managed application SHA-256:
`CD783D3E337992DC4DCAA07E05E1450BB54900810B615AC8906AE678F90F7A36`;
core SHA-256:
`0E5F495E16CFBD4DA1F5261C34883F890A0E0679B33124C9410CF4E2F7CEF1E3`.
The application and gateway helper built offline with zero warnings and
errors. Independent verification matched all 346 payload files in both the ZIP
and extracted directory and all 137 inventoried source identities; it checked
duplicate, unsafe, special-file and reparse paths. This is local integrity,
not publisher authentication or protection against same-user replacement.

The native controller and fixture compiled with MSVC x64 and their non-network
self-tests passed. Their exact artifact identities and proposal are in
`webview2-v44b3-native-controller.md`, `webview2-v44b3-native-fixture.md` and
`webview2-v44b3-activation-request.md`. The controller has no CLI route to its
retained native WFP mutation routines. Its read-only WFP transaction returned
access denied; the result is INCONCLUSIVE. Installation, post-install
verification, privileged authorization and safe rollback commands remain NOT
IMPLEMENTED. The separate fixture has no verified suspended launcher. This is
not an actionable authorization request or an independently verified rollback.

The packaged application ran an explicit synthetic IPv6 gateway-and-destination
test: the IPv6-only loopback gateway and IPv6 destination were selected; a
fresh response displayed in the app matched the controlled upstream and origin
observations; Disconnect, application exit zero and observer exit zero were
reported. The browser-side socket family was not independently captured, so
the hop's family is inferred from the IPv6-only listener configuration and
correlated response. Markers are not authenticated dispatch ownership. The log
`artifacts/v44b3-ipv6-all-20261202-attempt1.log` SHA-256 is
`A64C4468F5CA489B302899CBCE6C836D589750D0AFEEFA19FBC2DA2327C3251C`.
OS handle release after process exit prevents treating the file-lock check as
proof of deliberate pre-exit lease release.

An authenticated two-profile test passed on the prior V4.4B.2 candidate, not
this candidate: `webview2-v44b3-two-profile-auth.md` records its independent
fixture observations, synthetic credential controls and scope. The original
service-worker failure remains INCONCLUSIVE; the new bounded diagnostics are
preparation for a future runtime observation, not a fix or a claim about the
earlier error. See `webview2-v44b3-storage-investigation.md`.

Offline tests after the relevant changes reported 75 gateway, 52 lifecycle,
49 V4.1 integration, 40 storage-helper, 43 journal, 26 simulated recovery and
10 guarded-path checks, plus Node storage-probe tests. These are development
checks, not WFP packet decisions. The existing Profile B trusted-verifier guard
was not bypassed.
