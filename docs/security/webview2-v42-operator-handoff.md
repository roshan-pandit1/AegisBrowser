# Integrated WebView2 V4.2 runtime acceptance handoff

> **Historical preparation:** the operator subsequently authorized ordinary
> functional testing on the dedicated Windows development laptop. The prior
> VM-only directions below describe the original plan, not that revised
> authorization. See [local functional observations](webview2-v42-local-functional-results.md)
> for actual runs and limitations. Formal security qualification remains separate.

**Integrated runtime acceptance: NOT_RUN. Production readiness: NO_GO.** This
handoff targets the existing V4.1 application package. Its scripts and storage
probe are separate preparation artifacts; they do not change that candidate.
Do not run a browser on the development laptop. Obtain separate, explicit
authorization for this exact candidate, operator, disposable native-x64 VM,
test scope, isolation, evidence destination and time window before live tests.
Do not run adversarial tests under this handoff.

## Exact candidate and prerequisites

- ZIP: `AegisBrowser-WebView2-V41-dev-candidate-20261129-r2.zip`, 207,737,169
  bytes, SHA-256 `FF32E4AD5AA6F5FA1838BA1C76211A25063C47095DDE61296E0CB7FF57A70FD9`.
- Manifest SHA-256: `C73A846B838D32686776D2A0254E46A2D242850D9A42AF41D2112A372C737715`.
- Application: `AegisBrowser.exe`, SHA-256
  `774BB495B545D4B65266E4485B1FA44DC7872457B733E37039043D4295F0F94C`.
  The executable hash alone does not bind the dependent DLLs; verify all files.
- Framework-dependent Windows x64 application: .NET 10 x64 runtime and Windows
  Desktop runtime. Its runtimeconfig requests `Microsoft.NETCore.App 10.0.0`
  and `Microsoft.WindowsDesktop.App 10.0.0`; actual resolved patch versions
  must be recorded. It needs a separately installed compatible WebView2 Runtime;
  the SDK and loader in the package are not the runtime. Version compatibility
  and runtime identity have not been established by execution.
- A pre-provisioned, isolated, disposable VM with a standard, non-elevated user,
  an interactive desktop, user-writable local working/evidence folders, no
  personal data or existing AegisBrowser profiles, and sufficient disk space
  for the 208 MB archive, approximately 439 MB extracted files and evidence.
  Establish isolation independently; event handlers are not an OS network boundary.

`A hypervisor has been detected` is a host observation only: it does not prove
the current machine is a disposable VM, that the guest is native x64, that
networking is isolated, or that execution is authorized. Record the VM provider,
machine identity and pre-provisioned network controls independently. A check
such as the following reports architecture and CPU, not isolation:

```powershell
[System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture
[Environment]::Is64BitOperatingSystem
Get-CimInstance Win32_ComputerSystem | Select-Object Manufacturer,Model
Get-CimInstance Win32_Processor | Select-Object Name
& "$env:ProgramFiles\dotnet\dotnet.exe" --list-runtimes
```

Record the WebView2 Runtime installation/version from the VM's trusted software
inventory. During a separately authorized run, executable path/version of the
actual browser process needs independent confirmation; a registry entry alone
does not identify the loaded runtime. Do not install, update, uninstall or
change the runtime, certificates, firewall or execution policy during this run.

## Standard-user preparation and 273-file verification

The operator transfers the ZIP and the reviewed `scripts/webview2-v42` folder
to the authorized VM using its approved transfer process. Use an existing
user-writable folder with a trusted non-reparse ancestor chain. This example
assumes a new `$lab` and a separately copied `$kit`; neither is created by
the candidate. Ensure the VM's preconfigured PowerShell policy permits the
reviewed scripts. If it does not, stop and arrange an approved execution
mechanism; do not bypass or change the policy as part of this procedure.

```powershell
$lab = Join-Path $env:USERPROFILE 'Documents\AegisV42'
$kit = Join-Path $lab 'tooling'
$zip = Join-Path $lab 'AegisBrowser-WebView2-V41-dev-candidate-20261129-r2.zip'
$dest = Join-Path $lab 'App'
& "$kit\verify-and-extract.ps1" -ZipPath $zip -VerifyOnly
& "$kit\verify-and-extract.ps1" -ZipPath $zip -Destination $dest
```

`App` must not exist before extraction. The script checks the fixed ZIP size and
hash, manifest hash and 273-file inventory, names, duplicate paths, archive
links, sizes and hashes before extraction. It then writes new files only and
rehashes every extracted payload and the manifest. It leaves partial output in
place on failure; do not run the candidate or delete evidence automatically.
Checks are not atomic against a malicious same-user process or filesystem races.
Review destination permissions and ownership separately. No test should be
called PASS based only on extraction success.

The qualification profile root is
`%LOCALAPPDATA%\AegisBrowser-WebView2-Qualification`. Each nonempty synthetic
GUID maps to one directory named with its 32 lowercase hexadecimal digits. Use
new GUIDs, do not select existing application profiles, and preserve directories
and evidence on failure. The application refuses `WEBVIEW2_` environment
variables. Ensure none are present; do not remove machine settings in this
procedure. The app has an in-memory, per-tab journal shown by **Diagnostics**;
it does not write a diagnostic file. Prepare a separate empty, user-writable
evidence directory; save only synthetic run identifiers and sanitized records.

## Launch and evidence collection

The parser requires exactly these two arguments, in this order; it rejects
combining `--profile` with WebView2 selection. The example creates a fresh
qualification GUID; the process is visible for the operator to control.

```powershell
$id = [Guid]::NewGuid()
$exe = Join-Path $dest 'AegisBrowser.exe'
$evidence = Join-Path $lab 'Evidence'
New-Item -ItemType Directory -Path $evidence -ErrorAction Stop | Out-Null
$p = Start-Process -FilePath $exe -WorkingDirectory $dest -ArgumentList @('--engine=webview2', "--qualification-profile=$id") -PassThru
$p.Id
$p.StartTime.ToUniversalTime().ToString('o')
```

Expected: a window titled `Aegis Browser — WebView2 synthetic qualification
only`, a tab initially titled `Qualification one`, synthetic page one, and a
status ending `Synthetic pages only; no network containment claim.` A failed
initialization should show `WebView2 initialization failed. Check the installed
runtime and qualification profile.` There is no silent CefSharp fallback. Allow
up to 60 seconds for initial display, then record FAIL or INCONCLUSIVE and stop;
do not retry indefinitely. Use an independently pre-provisioned VM image
without a runtime for the initialization-failure scenario; do not uninstall a
runtime or change security configuration to induce the failure.

In another standard-user PowerShell window, attach to the already-started PID.
These tools verify the executable hash and PID/path before acting; they never
launch, close or kill the process. A PID can be reused, so compare the process
start time and keep the recorded process handle. UI Automation provider calls
can block: if a call fails or remains unresponsive, stop that observation,
record INCONCLUSIVE and do not infer browser or native process completion.

```powershell
$kit = Join-Path $env:USERPROFILE 'Documents\AegisV42\tooling'
$lab = Join-Path $env:USERPROFILE 'Documents\AegisV42'
$exe = Join-Path $lab 'App\AegisBrowser.exe'
$evidence = Join-Path $lab 'Evidence'
$targetPid = 1234 # replace with the PID shown by the launch command
& "$kit\ui-snapshot.ps1" -ProcessId $targetPid -Executable $exe -EvidenceFile "$evidence\01-start.json"
& "$kit\ui-action.ps1" -ProcessId $targetPid -Executable $exe -Action Page2
# Observe the UI, then capture a new file; an Invoke result is not a PASS.
& "$kit\ui-snapshot.ps1" -ProcessId $targetPid -Executable $exe -EvidenceFile "$evidence\02-page2.json"
```

For the offline snapshot interpreter, continue with `Back`, `Forward`,
`NewTab`, and `CloseTab`, saving snapshots respectively as `03-back.json`,
`04-forward.json`, `05-new-tab.json`, and `06-close-tab.json`. After the
process observer has written `process-exit.json`, run:

```powershell
& "$kit\evaluate-snapshots.ps1" -EvidenceDirectory $evidence -OutputFile "$evidence\interpretation.json"
```

It compares process identity, allowlisted UI names, tab counts and the process
observer record. It labels observations, not acceptance PASS; it cannot verify
page content, lifecycle draining or native quiescence. Missing snapshots are
NOT_RUN and absent expected UI names are INCONCLUSIVE.

Actions accepted by `ui-action.ps1`: `Page1`, `Page2`, `Back`, `Forward`,
`Reload`, `Stop`, `NewTab`, `CloseTab`, `Diagnostics`. After each action allow
up to 15 seconds, observe the result, and write a uniquely named snapshot.
UI Automation may omit controls or page text; absence is INCONCLUSIVE, not a
failure or proof. Capture only allowlisted UI names; screenshots or notes must
contain synthetic data only. Record OS UTC timestamps, test case and operator
verdict separately. `Diagnostics` is modal and must be closed by the operator.

Start `observe-existing-process.ps1` in another terminal **before** closing the
window. It retains a process handle, waits at most the requested number of
seconds and writes a new JSON file; it neither starts nor ends the process.

```powershell
& "$kit\observe-existing-process.ps1" -ProcessId $targetPid -Executable $exe -EvidenceFile "$evidence\process-exit.json" -DeadlineSeconds 120
```

Close the window normally from the interactive desktop. On timeout the tool
reports `DEADLINE_INCOMPLETE` and exits 2 without killing anything. The host's
drain timeout is 10 seconds; allow at least 20 seconds for its message and
normal UI close, then retain all evidence and report incomplete. Record the
real exit code only if obtained from the original `$p` handle or the observer;
a missing exit code is unavailable, not zero. Do not force-stop a process,
delete a profile or declare native subprocess quiescence from app exit.

## Runtime acceptance cases

| Case | Procedure and pass evidence | Current status |
| --- | --- | --- |
| Startup/runtime | Verify all package bytes, launch explicitly, observe page one and obtain independently identified runtime binary/version and app PID/start time. | NOT_RUN |
| Synthetic navigation | Page 2, Back, Forward, Page 1; record page titles and status after each. Reload and Stop must remain responsive; a fast local page may finish before Stop, so that result is INCONCLUSIVE for cancellation. | NOT_RUN |
| Tabs | New tab twice, verify separately visible tab items; close one then verify remaining tab works. Record snapshots and operator observations. | NOT_RUN |
| Profile binding | Launch two instances with distinct new GUIDs, record paths and application PIDs; a simultaneous second launch of the **same** GUID must be refused by the lease. Verify no existing profile was used. This is not storage isolation proof. | NOT_RUN |
| Initialization failure | On a separately pre-provisioned no-runtime image, record the visible failure, no fallback and actual process outcome. Do not modify the image to cause failure. | NOT_RUN |
| Normal shutdown | On multiple open tabs, request window close, record observed app exit and actual exit code if available. Current journal is per tab and inaccessible after close. | NOT_RUN |
| Pending work / repeated close | Issue repeated close only in a separately authorized interactive run; record any visible incomplete message and actual process exit. Current candidate cannot deterministically hold work or expose its counts, so this cannot prove draining or exactly-once disposal. | NOT_RUN / instrumentation needed |
| Deferrals / STA / partial init | Actual host invokes a deferral and checks the STA, but the journal does not expose deferral completion, owner-thread identity or sequential disposal after close. Deterministic pause/failure injection and observable events require a later reviewed candidate. Synthetic lifecycle tests do not satisfy this case. | NOT_RUN / instrumentation needed |

No navigation ID, URI match, request header, event count or timeout establishes
application-operation ownership or complete native quiescence.

## Storage qualification preparation

`storage-probe.js` is a future integrated-host probe, not a standalone browser
fixture. It writes synthetic GUID markers and checks a positive readback for
script-visible cookies, localStorage, sessionStorage, IndexedDB and Cache
Storage; `inspectForMarker` reports only existence and match booleans. Its
Node mock test checks bookkeeping, not a WebView2 implementation. The shipped
V4.1 CSP blocks scripts, its two hardcoded pages expose no probe endpoint, and
there is no controlled HTTP response interface. Therefore **do not inject or
execute this probe in the candidate**; all storage cases remain NOT_RUN.

A later reviewed development candidate must provide an allowlisted synthetic
origin, a bounded result channel and a controlled server or host response with
Set-Cookie and request observation for HttpOnly cookies. Give each profile a
fresh distinct marker: prove A can write/read its marker for each mechanism;
verify B does not contain A's marker; prove B can write/read its own marker;
verify A does not contain B's marker. Repeat persistent stores after closing
and reopening and after a controlled restart. Test sessionStorage separately
across tabs and sessions; expected lifetime differs from persistent stores.
Treat unsupported APIs or failed positive controls as INCONCLUSIVE, never as
isolation PASS. Service worker and permission-state cases need additional
dedicated controls. Storage separation is not OS-level security isolation.

## Existing core regression authorization

The runner's Profile B `core-suite` includes disposable profiles, junctions,
test-owned files, child-process starts and deliberate child termination, and
loopback fixtures. It requires an existing authorized disposable isolated
Windows machine, scope-specific human authorization, and trusted verification
bound to machine, scope and expiry. No such verifier, trust anchor or actual
Profile B execution path is configured; `AllowLegacyExecution` unconditionally
denies the suite. There is no setup command or approval token that currently
enables it. A reviewed verifier and per-operation classifications must be
implemented before a separately approved run can proceed.

Inspection only, from the repository with dependencies already available:

```powershell
dotnet run --project AegisBrowser.Tests -c Release --no-restore -- --governance-dry-run B core-suite
```

`--governance-run B core-suite` is explicitly refused today. Only the fixed
Profile A governance self-test may run after its inventory binding validates;
the existing guards must not be bypassed or weakened.

## Preparation verification

The candidate ZIP hash and executable manifest identity were independently
rechecked. The five PowerShell scripts passed parser syntax checks only; the
laptop's effective execution policy is Restricted, and the scripts were not
executed or policy changed. The storage probe passed its Node mock bookkeeping
test; no browser or real storage was accessed. Review and execute the verifier,
UI tooling and storage instrumentation in an appropriately authorized VM before
treating them as qualified tooling.
