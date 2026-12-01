# V4.2 targeted runtime observations — 2026-11-30

These are development-laptop functional observations, authorized for this
run. They do not qualify a disposable security test environment, protected
proxy routing, native containment, or later V4.4A.3 binaries. Release A and
Release B remain NO_GO.

## Candidate integrity

The V4.2 archive was independently checked against the supplied identities:
208,118,581 bytes; archive SHA-256
`EE52698DEE413C6F97CC81A4DEA257D2A0B53A7878752C052CAC621D0D768810`;
manifest SHA-256
`DAA2B9235A2FB08C2F6D4F07CF63FB43B1C85C02E163A149BA09D9D3561CD737`;
application executable SHA-256
`92D195D1BC5ACA44906ED93DA5AE34D28A0F38E7FAFAC81C16FFF83A6784A061`.
All 286 archive payloads and all 286 extracted payloads matched the manifest;
unsafe or duplicate paths, unexpected files and reparse points were checked.
The local integrity record is `artifacts/v42-independent-verification-20261130.json`.
This is not publisher authentication or protection from same-user races.

## Lifecycle observations

Evidence is under `artifacts/v42-targeted-runtime-6cf09b04ff4e466b96cb90a3bfc8bcc6/`.
Normal, OnePending, BothPending, RepeatedClose and the injected
PartialInitializationFailure reported the requested scenario, verified
preconditions and completed outcome. Their process observers recorded natural
exit code zero. The structured records show tracked operations and resource
deferrals completing where acquired, followed by ordered disposal; the
injected-failure control did not acquire a deferral. These records do not
establish complete native quiescence. Some observers did not retain the
process-path observation. The formal packaged evaluator returns INCONCLUSIVE
for all five because independently recorded capture EOF is absent; those
results must not be promoted to formal PASS.

An initial OnePending command omitted the engine selector and exited before
the requested scenario ran. That attempt is retained as NOT_RUN; its corrected
retry is recorded separately. The DrainTimeout run recorded its verified
precondition, an outstanding application operation and INCOMPLETE shutdown.
At observation, the synthetic profile reservation was still exclusively held
and application PID 16224 had not exited. No termination or cleanup was
attempted. A timeout is not successful shutdown.

## Controlled storage observations

Fresh profile A and B each produced positive controls and bidirectional
nonmatching observations for script-visible cookies, HttpOnly cookies,
localStorage, sessionStorage, IndexedDB and Cache Storage. Service-worker
positive controls returned ERROR in both profiles, so the apparent absence of
the other profile's marker is INCONCLUSIVE for service workers. The helper
returned INCONCLUSIVE and left application PIDs 7136 and 17440 running. An
independent InPrivate run observed positive controls for those six mechanisms
and the same service-worker ERROR; PID 18964 was left running. These are
synthetic origin results, not evidence of OS-level isolation or absence of
disk traces. The modified helper and its source are preserved alongside the
evidence; the packaged candidate and its original helper were not modified.

A separate six-mechanism scope retained the service-worker ERROR as an explicit
exclusion rather than treating it as a positive control. Both profiles again
passed their positive controls and bidirectional isolation observations. After
successful scoped phases, four application processes naturally exited with
code zero; reopening the application with the same profile observed cookie,
HttpOnly, localStorage, IndexedDB and Cache Storage persistence, and the
expected absence of sessionStorage. This is process-reopen persistence, not an
OS restart. See `storage-scoped.stdout.log`. The scoped helper source SHA-256 is
`C10CBEA266CD1B145B303691BFCA520E5FD29C0246D86FEA8EDDC2F1030D26D6` and
its managed DLL SHA-256 is
`308F12B063071C6A05A5266C200857EDC0F45C45B453D61A7C47F2F57A8797AF`.

A separate scoped InPrivate test observed positive controls for those six
mechanisms and no matching prior marker in a new InPrivate application
process. Both processes exited naturally with code zero and profile locks were
observed while live. The service-worker result remains INCONCLUSIVE and was
excluded from this scope. Evidence is `storage-inprivate-scoped.stdout.log`;
helper source SHA-256 is
`9120AA8F8913596B46636D4277333E1D589A98741F685A848D20EF71BA29E779`
and managed DLL SHA-256 is
`B7A69DAE60E1883CF17932FE6660B4A95A5813D6332148307A520C87D84538D3`.
This observation does not establish secure erasure or absence of disk traces.

Actual OS restart persistence and symbolic-link privilege-dependent tests have
not been run. Profile data is not deleted. The surviving processes above must
not be assumed to have exited or released their reservations without a fresh
independent observation and separate authorization for any termination.

On 2026-12-01 at 06:41 +05:30, PIDs 16224, 7136, 17440 and 18964 were no
longer present in the process list. No independently captured OS exit status
or cause is available for these processes; their disappearance does not make
the incomplete shutdown or service-worker observations successful.
