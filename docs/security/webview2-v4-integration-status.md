# WebView2 V4: development status and acceptance gates

Historical V4.0 record: superseded for implementation status by
[`webview2-v41-candidate.md`](webview2-v41-candidate.md). Production status remains NO GO.

At the end of V4.0: **INCOMPLETE / NO GO**. The application still starts CefSharp, and
there is no WebView2 engine selector or integrated WebView2 browser. The
new `WebView2Lifecycle` is an unintegrated, UI-free coordination primitive,
not a browser implementation. The existing production and test authorization
guards remain in place.

## Transfer and local checks

On the native Windows workspace, branch `feature/webview2-v4-integration`
was clean at `beafd5456afab2bea025dfd7016d3d079cd24eb4` before import. The
ZIP length and SHA-256, manifest SHA-256, 65 listed paths, file lengths and
SHA-256 values matched the handoff. A traversal checked the staging tree and
its ancestors for reparse points, unexpected files and directories, duplicate
case-insensitive manifest paths and unsafe path components. This is an
observation, not an atomic defense against same-user filesystem replacement.
The frozen staging tree was not modified. The imported test closure lives
under `tests/webview2-v4-transfer`; it is separate from the existing
`experiments/webview2-feasibility` implementation. In particular the exported
coordinator and profile tests differ from existing files, so they were not
overwritten. The remaining experimental fixtures and evidence remain in the
verified staging tree and were not imported.

The transferred UI-free suite ran offline with a cleared NuGet source list:
OBSERVATION 90, LIFECYCLE 44, PROFILE 27, NAVIGATION 55, JOURNAL 33,
OUTCOME 9, SCENARIO 79: **337 checks**. The new UI-free lifecycle suite
reported 41 checks. These tests do not start WebView2 and cannot establish
native behavior. The existing AegisBrowser Release build succeeded offline
with zero warnings and errors; it is a CefSharp build, not a V4 candidate.
The broader existing core test entry point refused the undeclared run before
starting tests. Its legacy suite requires an isolated environment and a trusted
authorization verifier; neither guard was changed.

The WebView2 package bytes match the manifest SHA-256
`1C0DACAC84B70109B3FD42F90C53A0BA942ABC3A87590D7A4E0CCD86E4A06CF4`.
Its nuspec identifies Microsoft.Web.WebView2 1.0.4370.26, and it contains a
NuGet signature and license. The export reports earlier signature verification;
publisher chain, revocation and timestamp freshness were not independently
revalidated here. Package build targets were inspected but not executed and
the package was not added as an application dependency.

Operator-supplied observations: single-control normal and close-before-start
passed; V1 BothPending passed in three reported runs; V2 Normal and OnePending
passed, with actual exit code zero in the operator's original PowerShell
transcripts. These are not independently reproduced here. V2 BothPending was
not run. VM isolation and execution authorization were incompletely documented;
the original V3 shutdown cause remains inconclusive.

## Required implementation and release gates

| Gate | Status | Evidence or remaining work |
| --- | --- | --- |
| Engine integration | NOT IMPLEMENTED | Explicit development-only selector, WebView2 host and environment; preserve CefSharp default and all startup guards. |
| Lifecycle | PARTIAL | Primitive has independent operation and deferral leases, close/drain/disposal phases and an observation count; a separate bounded allowlisted journal is not wired to a host. Add owning-STA enforcement, host wiring, sequential control disposal, timeout UX and native execution tests. A drained managed count is not proof of native quiescence. Navigation observations do not authenticate dispatch ownership. |
| Privacy and proxy | BLOCKED | Map and enforce existing privacy/filter/permission/download policies. Required-proxy profiles must remain blocked until independently verified containment exists; do not fall back to direct networking. |
| Storage isolation | PARTIAL | Unintegrated path helpers calculate GUID folders, reject lexical collisions and overlapping paths, and inspect existing ancestors for reparse points. These checks are non-atomic and do not establish filesystem containment. Integrate profile-bound ownership, race-resistant protection and independently verified environments. |
| Storage qualification | NOT RUN | Implement and execute the synthetic scenarios below in an authorized disposable environment. |
| Runtime security | NOT RUN | Complete the native-x64 qualification procedure below with independent evidence. |
| Supply chain | PARTIAL | Verify package signatures and freshness in an approved connected environment; inventory application, SDK, loader, runtime and native dependencies; generate and validate a complete SBOM. |
| Runtime patch policy | NOT ESTABLISHED | Set an owner, supported runtime version floor, advisory monitoring, update deadline, emergency disable and rollback procedure; verify installed runtime version before release. |
| Installation and rollback | NOT RUN | Verify signed installer identity, clean install, upgrade, repair, uninstall and rollback on disposable machines; retain signed previous artifacts and verify profile compatibility. |
| Release acceptance | NO GO | Actual evidence, independent review, security qualification, signed artifacts and explicit release authorization are missing. |

## Storage qualification design

Use only newly created synthetic profiles under a test-owned root on a
separately authorized disposable native-x64 machine. Reject personal profile
paths, collisions, ancestor or leaf reparse points and paths outside the root.
Use a unique run identifier; retain profiles after the run until a separately
authorized cleanup. Establish two distinct canonical folders and environments,
and verify their actual runtime identities. Filesystem checks alone do not
prove race-free containment.

For each of cookies (including HttpOnly, observed through a controlled server),
localStorage, sessionStorage, IndexedDB, Cache Storage, service workers where
supported, and permission state: write a random A-only marker, prove A can read
it as a positive control, then verify B cannot. Repeat symmetrically with a
different B-only marker. Include negative controls for the harness and verify
the intended origin and profile identity independently. Distinguish unsupported
features from passes. Reopen persistent profiles and repeat after full browser
process exit and machine restart. For ephemeral profiles, verify the specified
session behavior and absence after reopening using a fresh profile; test
sessionStorage separately because its lifetime differs from persistent storage.
Capture only sanitized markers and results. These scenarios are a specification,
not an implemented automated harness or executed qualification.

## Native-x64 security qualification procedure

Before any test, obtain separate authorization identifying the disposable
native-x64 host, operator, exact binaries and hashes, isolated network, test
scope, evidence destination and expiry. Record hardware, Windows build,
runtime and WebView2 runtime versions and signatures. Confirm isolation with
an independent observer and positive network controls. Do not perform
adversarial checks on the everyday installation.

On the authorized host, separately evaluate renderer sandbox and process token
restrictions, child-process coverage across restarts, protected filesystem
boundaries, permissions, downloads and runtime security updates. Exercise
network containment and proxy enforcement against owned controlled endpoints
with independent packet/receiver observation and positive controls, covering
IPv4/IPv6, DNS, TCP/UDP, WebRTC, proxy failure and process replacement. Check
that policy loss blocks browsing and that required-proxy profiles never fall
back to direct traffic. Record exact configuration, sanitized evidence,
negative cases and inconclusive outcomes. A local event count, PID or
application-reported status is not independent proof of containment or native
quiescence. Do not turn any gate green without reviewed evidence.
