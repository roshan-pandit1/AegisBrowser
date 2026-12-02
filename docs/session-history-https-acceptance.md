# Session history: HTTPS acceptance preparation

Status: **BLOCKED for the proposed Windows 11 guest**. This is an offline
handoff, not a record of a test in that guest. No certificate, trust store,
network configuration, workflow or browser was changed while preparing it.
An authorized operator must separately approve guest execution and temporary
certificate trust. A disposable guest alone does not satisfy the existing
fixture's hosted-runner safety gate.

## Existing fixture and exact boundary

At source `8304e6fe78a94a7a8ea8a8055145f0ff15866ddf`, the focused workflow
builds `AegisBrowser.BrowserTests` for `win-x64` and invokes its `history-https`
mode. `HistoryHttpsProbe` calls `DisposableRunnerTrust.RequireHostedRunner`
**before** creating a profile or installing trust. That guard requires Windows
and the GitHub-hosted runner environment (`GITHUB_ACTIONS=true`, `CI=true`, and
`RUNNER_ENVIRONMENT=github-hosted`); the profile and existing trust manifest
directory must be below `RUNNER_TEMP`. The independent
`tests/acceptance/p403-cleanup-test-ca.ps1` script applies the same hosted-runner
restriction. Neither piece authorizes a Hyper-V guest merely because it is
disposable. Do not set or forge those environment variables to get around the
guard. Do not remove the guard or substitute a certificate-validation bypass.

The existing test's commands in `.github/workflows/session-history-focused.yml`
are valid only in that actual hosted environment and are included here to make
the fixture contract reviewable, **not as an instruction to run it now**:

```powershell
# Actual disposable GitHub-hosted runner only; separate execution and temporary
# CurrentUser trust authorization required. Never execute this on the guest.
$exe = './AegisBrowser.BrowserTests/bin/Release/net10.0-windows/win-x64/AegisBrowser.BrowserTests.exe'
$profile = Join-Path $env:RUNNER_TEMP ('aegis-history-https-' + [guid]::NewGuid().ToString('N'))
$trust = Join-Path $env:RUNNER_TEMP ('aegis-history-trust-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $trust -ErrorAction Stop | Out-Null
try {
    & $exe history-https $profile $trust
    $fixtureExit = $LASTEXITCODE
    if ($fixtureExit -ne 0) { throw "HTTPS fixture failed: exit $fixtureExit" }
}
finally {
    & ./tests/acceptance/p403-cleanup-test-ca.ps1 -TrustDirectory $trust
}
```

The workflow itself additionally checks the fixture's success and root-removal
markers and runs independent cleanup in an `always()` step. If the command
above is adapted for actual hosted use, save and check the output markers as the
workflow does; exit code alone is insufficient. A failed cleanup is a failure
even if navigation passed. Do not dispatch the workflow without separate
authorization.

## Intended scenarios and identity

The fixture creates a new RSA test root per process, subject
`CN=AegisBrowser P403 Disposable Test CA <32-lowercase-hex-id>`, valid from five
minutes before creation to two hours after creation. Its signed server leaf is
`CN=localhost`, with SANs `localhost`, `127.0.0.1`, and `::1`, server-auth EKU,
and a one-hour validity. The rejected scenario uses a different, self-signed
`CN=localhost` certificate with DNS SAN `localhost`; it is **not** installed as
a root. The fixture also constructs a wrong-host leaf, but `history-https` does
not exercise a hostname-mismatch case. Do not report mismatch rejection as
observed by this test.

Two independent TLS servers listen on ephemeral ports, bound only to IPv4 and
IPv6 loopback. The browser is sent `https://localhost:<trusted-port>/history-fixture`
and `https://localhost:<untrusted-port>/history-untrusted`. For the trusted page,
the test waits for a loaded page and one history entry; for the untrusted page,
it requires the main-frame `CertAuthorityInvalid` load error and checks that the
history count remains one. Normal CEF certificate validation remains enabled.
The history probe does not independently assert server request counters, and it
does not establish network containment or transmit/absence claims.

The root is installed only in the current user's `Root` store via the fixture;
the public DER manifest is written before installation to a unique
`p403-ca-<id>.cer` in the trust directory. The root subject, SHA-256 of that
public DER and its thumbprint should be recorded as test evidence; never export
or copy a private key. Leaf keys are imported using `UserKeySet`: disposing the
certificate objects is not, by itself, evidence that every OS key-container
artifact is absent. The fixture's recorded success line refers to removal of
the **test trust root**, not deletion of the profile directory.

## Guest authorization and preparation required

1. Confirm `AegisBrowser-X64-Lab` is the named, native-x64 Windows 11 guest,
   disposable and snapshot-restorable, with isolation and an authorized owner
   verified independently. Verify SDK `10.0.404`, exact source SHA, fixture
   build provenance and that the test profile, temp and evidence directories
   are new, test-owned guest paths. Do not use a personal profile.
2. Obtain written, separate approval for (a) running the native fixture, (b)
   temporary installation of the unique public test root in the specified guest
   user's `CurrentUser\Root`, and (c) exact-identity removal and post-test
   verification. No machine-wide trust or guest network changes are implied.
3. Before guest execution can be offered, an independently reviewed fixture
   adaptation must explicitly authenticate an approved disposable guest and
   retain the existing hosted-runner gate for hosted runs. The paired recovery
   cleanup must cover the same guest and survive failure during construction,
   interruption after installation, and test failure. It must bind removal to
   the manifest's exact certificate bytes and identity, never a broad subject
   match. Verify this adaptation separately; it does not yet exist here.
4. The operator must have an independently verified recovery plan for an
   interrupted guest (including restoring the snapshot if exact cleanup cannot
   be established). The fixture and independently invoked cleanup must be run
   under a finally/always guard; retain the public manifest until exact store
   removal is verified. Check the post-run store and the manifest directory and
   confirm the root and public manifest are gone. Inventory test-owned key
   material and establish its cleanup separately; do not delete unrelated keys.
5. Under that approved and qualified path only, execute both cases in the real
   guest, retain timestamped test-owned output, root identity, ephemeral endpoint,
   navigation/error and history assertions, fixture and cleanup exit codes, and
   independent post-cleanup checks. Treat a missing error, missing cleanup proof,
   or interruption as FAILED/INCONCLUSIVE as appropriate, not a pass.

**Next discriminating test:** after review and explicit authorization, first
demonstrate that a genuinely approved guest is accepted by a revised guard and
an unapproved environment is rejected before trust changes, including
interrupted-install cleanup. Then run the trusted and untrusted navigation
tests with normal TLS validation and verify exact cleanup. Until that evidence
exists, both proposed guest scenarios are **NOT_RUN**, and guest execution is
**BLOCKED**. A previous hosted-runner pass remains evidence for that hosted
environment only.
