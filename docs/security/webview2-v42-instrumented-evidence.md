# V4.2 instrumented scenario evidence

**Runtime acceptance is NOT_RUN; production readiness is NO_GO.** The commands
below are for a separately authorized disposable native-x64 Windows VM only.
Do not launch the browser on the development laptop, change execution policy,
modify certificate trust, use personal profiles, or force-kill processes.
The evaluator is an offline console tool, not a browser fixture.

Before a run, verify the candidate archive, manifest and every extracted file
against independently supplied hashes. Record the exact application executable,
managed assembly and manifest hashes, machine identity, isolation, operator,
authorization and runtime versions. A locally generated hash is an integrity
observation, not a publisher or security attestation. The earlier V4.1 verifier
has hardcoded V4.1 identities and cannot verify the new candidate.

The actual parser accepts the following exact arguments, in this order:

```text
AegisBrowser.exe --engine=webview2 --qualification-profile=<GUID> --lifecycle-scenario=<SCENARIO>
```

Replace `<GUID>` with a fresh synthetic GUID. `<SCENARIO>` is case-sensitive:
`Normal`, `OnePending`, `BothPending`, `RepeatedClose`,
`PartialInitializationFailure`, or `DrainTimeout`. These options are confined to
the `webview2` qualification shell, not `webview2-main` or production
profiles. The first five scenarios create two controls; failure injection is
explicitly recorded. DrainTimeout intentionally leaves tracked work and the
profile reservation held, reports INCOMPLETE and needs explicit operator
release followed by a close; its timeout is never a successful shutdown.

The example below uses interactive PowerShell commands, avoiding `.ps1` script
execution and any execution-policy changes. Paths must refer to the verified
candidate and a new empty evidence directory. Run only after separate approval.

```powershell
$app = 'C:\path-to-verified-candidate\AegisBrowser.exe'
$tool = 'C:\path-to-verified-candidate\tools\EvidenceEvaluator\EvidenceEvaluator.dll'
$evidence = 'C:\path-to-new-empty-evidence-directory'
$scenario = 'Normal'
$id = [Guid]::NewGuid()
$stdout = Join-Path $evidence 'stdout.txt'
$stderr = Join-Path $evidence 'stderr.txt'
$observerFile = Join-Path $evidence 'observer.json'
$bundleFile = Join-Path $evidence 'observations.json'
if ((Test-Path $stdout) -or (Test-Path $stderr) -or (Test-Path $observerFile) -or (Test-Path $bundleFile)) { throw 'Evidence paths must be new.' }
$appHash = (Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash
# Set to true only after the complete candidate manifest is independently verified.
$manifestVerified = $false
$p = Start-Process -FilePath $app -WorkingDirectory (Split-Path $app) -ArgumentList @('--engine=webview2', "--qualification-profile=$id", "--lifecycle-scenario=$scenario") -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
$target = Get-Process -Id $p.Id -ErrorAction Stop
$identityVerified = [string]::Equals($target.Path, $app, [StringComparison]::OrdinalIgnoreCase)
$startUtc = $target.StartTime.ToUniversalTime().ToString('o')
$exited = $p.WaitForExit(30000)
$code = $null
if ($exited) { try { $code = $p.ExitCode } catch { } }
```

If identity or start time is unavailable, stop and report INCONCLUSIVE; do not
invent either. If the wait expires, do not force termination. A still-running
process, unavailable exit code, incomplete or truncated capture, or retained
barrier is not a successful shutdown. For DrainTimeout preserve the process,
profile and output; the explicit release control is only for separately
authorized continuation. Record any manual close, termination or uncertainty.

After a naturally exited run, independently confirm the stdout capture is
complete and untruncated. The following writes a **new** UTF-8 observer record
and collected evidence file. It defaults to `captureComplete=$false`; set it
true only after confirming a complete capture. The facts in this record are
operator observations; the evaluator does not authenticate them.

```powershell
function Write-NewUtf8([string]$path, [string]$text) {
    $f = [IO.File]::Open($path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try { $w = [IO.StreamWriter]::new($f, [Text.UTF8Encoding]::new($false)); try { $w.Write($text) } finally { $w.Dispose() } } finally { $f.Dispose() }
}
$captureComplete = $false
$observer = [ordered]@{ attempted=$true; blocked=$false; failed=$false;
    captureComplete=$captureComplete; forcedTermination=$false; manifestVerified=$manifestVerified;
    process=[ordered]@{ identityVerified=$identityVerified; started=$true; exited=$exited;
        exitCode=$code; pid=$p.Id; startTimeUtc=$startUtc; executableSha256=$appHash; profileId=$id.ToString('D') } }
Write-NewUtf8 $observerFile ($observer | ConvertTo-Json -Depth 5)
$dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
$json = & $dotnet $tool --collect $stdout $observerFile
if ($LASTEXITCODE -ne 0) { throw 'Capture could not be collected; result is INCONCLUSIVE.' }
Write-NewUtf8 $bundleFile $json
& $dotnet $tool $bundleFile
```

The collector retains only typed allowlisted scenario and diagnostic fields;
it rejects malformed, oversized or duplicate summaries and fields. Keep the
original stdout and observer record as evidence. The evaluator distinguishes
`PASS`, `FAIL`, `INCONCLUSIVE`, `NOT_RUN` and `BLOCKED`. PASS means only the
supplied observations are consistent with the expected application-owned
sequence and an independently reported zero process exit. It requires the
scenario's stated preconditions, identity-bound, contiguous and monotonic
records, owning STA/thread observations, two per-control drain/disposal
sequences, sequential disposal, form closure, message-loop return and process
exit intent. It does not authenticate the observer or prove native quiescence.

For storage, the parser additionally accepts `--storage-qualification=true`;
`--storage-inprivate=true` is only accepted alongside that flag. Both are
qualification-only. The existing runtime acceptance helper has a `storage`
mode and uses the explicit storage flag, two fresh profiles and positive
controls. An unsupported service worker is INCONCLUSIVE; process reopening is
not an operating-system restart. Runtime behavior, actual HttpOnly semantics,
InPrivate behavior and isolation remain NOT_RUN until separately executed.
