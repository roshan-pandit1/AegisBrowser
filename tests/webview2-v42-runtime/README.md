# V4.2 integrated application UI observation

This candidate harness launches the supplied, hash-checked `AegisBrowser.exe`
with a newly generated WebView2 qualification profile GUID. It records its PID,
creation time and sanitized UI observations, then requests a normal window
close and reports the actual application exit code. The profile directory is
retained. It does not kill processes, change certificate trust, or perform
network I/O itself. WebView2 runtime behavior is a separate observation; UI
request interception does not establish an OS network boundary.

The executable must be a reviewed build from this workspace with all runtime
dependencies present. The application creates its synthetic profile under
`%LOCALAPPDATA%\AegisBrowser-WebView2-Qualification`. Use only a dedicated
development account and confirm the path is appropriate before launching.
The application rejects `WEBVIEW2_` environment overrides.

Run only after the project has been built using locally available dependencies:

```powershell
$app = (Resolve-Path '.\AegisBrowser\bin\Release\net10.0-windows\win-x64\AegisBrowser.exe').Path
$sha256 = (Get-FileHash -LiteralPath $app -Algorithm SHA256).Hash
& .\tests\webview2-v42-runtime\bin\Release\net10.0-windows\RuntimeAcceptance.exe $app $sha256
$LASTEXITCODE
```

The hash must be independently compared with the reviewed candidate before
execution; merely calculating it immediately before launch only binds the
process to those bytes and does not establish provenance of its dependencies.
The expected result is JSON lines for each observed step and an actual exit
code. Exit code 2 means incomplete or unavailable observation. A blocked or
timed-out UI Automation provider call can still be active after its deadline;
the harness makes no further UIA calls in that case and does not end the app.
If the app remains open, preserve the PID and evidence and close it normally
only after the operator has reviewed its state. UI Automation event delivery
and visible behavior are not guaranteed by merely invoking a control.

Appending `storage` after the hash selects the experimental two-process test.
It uses two fresh qualification profiles and markers, checks each profile's
positive writes and opposite-profile reads, then cleanly closes and reopens those
same test-owned profiles to inspect persistence and session-only storage. It
records per-mechanism verdicts and checks profile locks while running and after
exit. Test markers and profile GUIDs stay in harness memory and are not logged.
It identifies the result label using UIA, then reads only that label's visible
text with bounded `WM_GETTEXT` because its accessible name is fixed. Missing
controls, unsupported APIs, error results, or unavailable messages remain
inconclusive. The restart extension has not yet been run.

Appending `held-resource` selects a separate qualification that arms and holds
one native resource deferral, observes tab close waiting for release, then
releases it and checks the captured same-host lifecycle ordering. This mode has
not yet been run; it requires the corresponding instrumented app build.

For read-only diagnosis of an already running test process, use:

```powershell
& .\tests\webview2-v42-runtime\bin\Release\net10.0-windows\RuntimeAcceptance.exe observe <PID> $app <creation-time-UTC>
```

Replace `<PID>` and `<creation-time-UTC>` with the recorded process identity.
The path and creation time may be omitted; if omitted, they are reported as
unverified. Observation enumerates windows without changing or closing the
target. A desktop that denies enumeration yields INCONCLUSIVE.

This test does not establish native child-process quiescence, complete storage
isolation across restarts or mechanisms, sandbox enforcement, network containment,
TLS behavior, or production readiness. The project compiled with the local SDK and locally restored assets;
the UI harness has not yet been executed. Missing build assets must not cause a
network restore.
