# V4.4B.3 synthetic socket fixture

This fixture is a preparation artifact, not a completed WFP experiment. It
does not create security identities or install/remove WFP filters. No active
socket mode was executed during this preparation. An additional suspended
launcher primitive has been compiled but never launched or integrated; it
does not establish independent process-bound ownership. The approval mechanism
and authorized isolated test environment are **NOT ESTABLISHED**. See
`webview2-v44b3-launcher-primitive.md` for its exact limitations.
Consequently there is no actionable activation or cleanup command in this
document, and the real enforcement experiment remains BLOCKED.

The previous r2 executable is
`artifacts/v44b3-fixture-20261202-r2/WfpV44b3Fixture.exe`, SHA-256
`50D6BC178CA3C89184605F0CA40419D4E1DE30AA97FE00A78A8C83FE636BD700`.
Its source at that build had SHA-256
`273E009D82904654DC57D53FA84B6424915A1AC4EDC132BD4F2AE8B3881C6E1C`.
The current r3 executable is
`artifacts/v44b3-fixture-20261202-r3/WfpV44b3Fixture.exe`, SHA-256
`1379B568523EA27F836CE8C9BDACFEC3277F793D45A19C5B2BD651A67BD750A5`.
Its current source `tests/containment/WfpV44b3Fixture.cpp` has SHA-256
`556F1E8E299DEE93E011EAAC7D3E7E8D15352DE7F2C212D0A55BBD542460D042`.
R3 puts the negative-phase filter lookups in a bounded read-only transaction,
and treats transaction or engine-close failure as BLOCKED. Its self-test,
plan and identity-plan commands exited zero; no socket or filter was opened.
MSVC 19.52.37029 x64 and Windows SDK 10.0.26100.0 built it with `/W4` and no
warnings. The following preparation commands performed no socket or WFP
operations:

```powershell
.\artifacts\v44b3-fixture-20261202-r2\WfpV44b3Fixture.exe --self-test
.\artifacts\v44b3-fixture-20261202-r2\WfpV44b3Fixture.exe --plan
.\artifacts\v44b3-fixture-20261202-r2\WfpV44b3Fixture.exe --identity-plan
.\artifacts\v44b3-fixture-20261202-r3\WfpV44b3Fixture.exe --self-test
.\artifacts\v44b3-fixture-20261202-r3\WfpV44b3Fixture.exe --plan
.\artifacts\v44b3-fixture-20261202-r3\WfpV44b3Fixture.exe --identity-plan
```

`--self-test` passed its in-memory parsing checks. An invocation of
`--receive --acknowledge-isolated-fixture` with the disposable-host opt-in
absent exited 2 and opened no socket. `--identity-plan` derives, but does not
create or prove the freshness of, these two distinct AppContainer identities:

| Role | AppContainer name | Derived SID |
| --- | --- | --- |
| Scoped fixture | `AegisV44B3.Test.ac0971a243c94870b6caed9a84bcca56` | `S-1-15-2-3836372719-3576064815-3769352614-1239168640-3392673048-1510698627-1281591310` |
| Independent control | `AegisV44B3.Control.ac0971a243c94870b6caed9a84bcca56` | `S-1-15-2-3064994356-1637436606-4133341021-2682934354-1892289288-2233306231-2389217173` |

The fixed receiver endpoints are IPv4 TCP `127.0.0.1:49751`, IPv6 TCP
`[::1]:49752`, IPv4 UDP `127.0.0.1:49753`, and IPv6 UDP `[::1]:49754`.
The listener uses exclusive bind and IPv6-only mode. Its 120-second window
prints UTC, observer PID, protocol and a validated phase/32-hex synthetic
marker. The probe checks its actual token against the role's derived package
SID before opening sockets. The exact argument vectors intended for a future,
separately authorized supervisor are:

```text
WfpV44b3Fixture.exe --receive --acknowledge-isolated-fixture
WfpV44b3Fixture.exe --probe scope before 0123456789abcdef0123456789abcdef --acknowledge-isolated-fixture
WfpV44b3Fixture.exe --probe scope during 123456789abcdef0123456789abcdef0 --acknowledge-isolated-fixture
WfpV44b3Fixture.exe --probe control control 23456789abcdef0123456789abcdef01 --acknowledge-isolated-fixture
WfpV44b3Fixture.exe --probe scope after 3456789abcdef0123456789abcdef012 --acknowledge-isolated-fixture
```

These are argument specifications, not authorized instructions to launch the
experiment. An authorized isolated-host supervisor must set
`AEGIS_DISPOSABLE_VM_NETWORK_TEST=I_UNDERSTAND` only in the test process and
verify the executable/hash, actual process token, process lifetime and intended
SID before resuming each probe. The environment flag and acknowledgement do
not themselves prove authorization or isolation. The normal Windows account and
unrelated applications must not match the scoped SID; this has not been
verified. A fresh identity name must also be proved unused before installing
any WFP object.

For the `during` probe, the fixture additionally performs read-only BFE
lookups for the fixed planned provider, sublayer and four SID/protocol filter
keys and checks their selected fields in a single read-only transaction before
opening a socket. A denied or
unavailable BFE readback is BLOCKED and must not be bypassed. The runtime IDs
are read from those objects, not independently established by this fixture.
Consequently the runtime-ID comparison is not proof of ownership. Object
readback is not evidence of a packet-level WFP decision.

The receiver and scoped/control probe need separate process identities and
independent evidence collection. Positive `before`, unrelated `control`, and
restored `after` receipts are essential. A missing `during` receipt, TCP error
or UDP local send result alone is inconclusive; independent policy/packet
evidence and healthy positive controls are required. Source markers correlate
the synthetic attempts and are not authenticated process ownership. A normal
Windows AppContainer may not be allowed to reach loopback even without these
filters; if any baseline fails, mark the experiment BLOCKED/INCONCLUSIVE rather
than modify a loopback exemption, firewall, privilege or security policy.
