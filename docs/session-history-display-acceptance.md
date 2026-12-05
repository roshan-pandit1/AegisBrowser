# Session history: Windows 11 display acceptance handoff

**Status: NOT_RUN** at 100%, 125%, 150% and 200%. This is an offline,
source-reviewed handoff; no guest run is represented here. The existing 225%
observation is separate evidence and must be retained. At that observation the
helper reported monitor scale 225 and window DPI 216; the active-state screenshot
has SHA-256 `06A10AD5C1FB1A1968D43425E09CF043FB4C74540DDED65D39F901E633485F24`.
Do not relabel it as evidence for another scale.

## Preconditions

- Complete provisioning and isolation verification for `AegisBrowser-X64-Lab`.
  Obtain the operator's separate authorization to run the application and the
  loopback-only fixture. Work in an interactive, unlocked desktop on **native x64
  Windows 11**; an inactive, locked or disconnected desktop can invalidate focus,
  keyboard and screenshot observations.
- Use the isolated session-history checkout at commit
  `8304e6fe78a94a7a8ea8a8055145f0ff15866ddf`, with base
  `36748360cb4c38a56fa300755b3295ec03ae1b46`; do not use a personal profile.
  Use the repository-pinned .NET SDK 10.0.404. Transfer the source and fixture
  through an approved evidence-transfer method.
- The operator may choose the scale in Windows Settings **after authorization**.
  Use actual display scaling; a fake environment variable, fabricated evidence,
  or DPI simulation is not acceptable. Follow any Windows instruction to sign
  out/in before testing. Keep the mouse pointer and History window on the monitor
  whose scale is being measured. Repeat in a fresh fixture process for each scale.
- If execution policy blocks the existing helper, stop and record the blocker;
  this handoff does not authorize changing execution policy. The fixture invokes
  Windows PowerShell with `-NoProfile -NonInteractive -File`, without bypassing
  policy.

The commands below are **not executed by this handoff**. The operator must review
and run them only after the authorization and environmental prerequisites above
are met. The fixture starts a real CEF browser and a loopback HTTP listener; its
profiles live in the unique scratch directory passed to the executable.

## Source and build preparation

From the guest's isolated checkout, record these read-only checks and require the
expected SHA and base ancestor. A dirty checkout or SDK mismatch is a blocker.

```powershell
git rev-parse HEAD
git merge-base HEAD 36748360cb4c38a56fa300755b3295ec03ae1b46
git status --porcelain
dotnet --version
[Environment]::Is64BitOperatingSystem
[Environment]::Is64BitProcess
Get-CimInstance Win32_OperatingSystem | Select-Object Caption, Version, OSArchitecture
```

Only after confirming the above, build the existing fixture:

```powershell
dotnet build AegisBrowser.BrowserTests -c Release -r win-x64 -p:SelfContained=true
if ($LASTEXITCODE -ne 0) { throw 'Fixture build failed.' }
```

The source has been inspected, but these guest commands are not yet verified by
execution in that environment. Preserve the build log and fixture binary hash.

## Per-scale fixture

Set Windows display scaling to one of the four values and put the pointer on that
display. In a fresh PowerShell session at the checkout root, set `$targetScale`
to that value before running the following block. Select a fresh, test-owned
`$evidenceRoot` inside the disposable guest; do not use an existing user profile.
The block creates a unique test-owned profile root and screenshot directory under
it, records the fixture output with URLs redacted, and does not delete artifacts.

```powershell
$targetScale = 100 # Operator changes this to 125, 150 or 200 on subsequent runs.
$evidenceRoot = 'C:\AegisHistoryEvidence' # Approved disposable-guest scratch directory.
if ($targetScale -notin @(100, 125, 150, 200)) { throw 'Unexpected scale.' }
$runId = [guid]::NewGuid().ToString('N')
$runRoot = Join-Path $evidenceRoot ("scale-$targetScale-$runId")
$fixtureRoot = Join-Path $runRoot 'fixture'
$screenshots = Join-Path $runRoot 'screenshots'
New-Item -ItemType Directory -Path $screenshots -Force | Out-Null
$exe = (Resolve-Path '.\AegisBrowser.BrowserTests\bin\Release\net10.0-windows\win-x64\AegisBrowser.BrowserTests.exe').Path
$env:AEGIS_HISTORY_LIFECYCLE_ONLY = '0'
$env:AEGIS_HISTORY_UIA_HELPER = (Resolve-Path '.\tests\acceptance\session-history-accessibility.ps1').Path
$env:AEGIS_HISTORY_UIA_EVIDENCE = $screenshots
$output = & $exe history-ui $fixtureRoot 2>&1
$exitCode = $LASTEXITCODE
$text = ($output | ForEach-Object { [regex]::Replace([string]$_, 'https?://\S+', '[redacted]') }) -join "`n"
[IO.File]::WriteAllText((Join-Path $runRoot 'fixture-redacted.log'), $text)
$matches = [regex]::Matches($text, 'HISTORY_ACCESSIBILITY_EVIDENCE: monitor_scale=(\d+) window_dpi=(\d+) width=(\d+) height=(\d+)')
$actualScale = $null; $actualDpi = $null
if ($matches.Count -eq 1) {
    $actualScale = [int]$matches[0].Groups[1].Value
    $actualDpi = [int]$matches[0].Groups[2].Value
}
$pngs = @(Get-ChildItem -LiteralPath $screenshots -Filter '*.png' -File)
$record = [ordered]@{
    sourceSha = (git rev-parse HEAD)
    requestedScale = $targetScale; observedMonitorScale = $actualScale
    observedWindowDpi = $actualDpi; expectedWindowDpi = ($targetScale * 96 / 100)
    exitCode = $exitCode; screenshotCount = $pngs.Count
    screenshotSha256 = @($pngs | ForEach-Object { (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash })
    fixtureSha256 = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    recordedUtc = [DateTime]::UtcNow.ToString('o')
    acceptance = 'INCONCLUSIVE: operator inspection and checklist required'
}
$record | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $runRoot 'evidence.json') -Encoding UTF8
if ($exitCode -ne 0 -or $text -match 'Check failed:|FATAL:|ASSERTION FAILED|NOT_RUN:') { throw 'Fixture failed or skipped a required observation; retain evidence.' }
if ($actualScale -ne $targetScale -or $actualDpi -ne ($targetScale * 96 / 100)) { throw 'Observed scale/DPI differs from the requested physical display setting.' }
if ($pngs.Count -ne 1 -or $text -notmatch 'PASS: UI Automation observed 9 named, enabled and onscreen history controls in the active state' -or
    $text -notmatch 'PASS: UI Automation observed 2 named, enabled and onscreen history controls in the paused state' -or
    $text -notmatch 'PASS: CEF shutdown completed \(history\)') { throw 'Required UI Automation, screenshot or shutdown evidence is absent.' }
Write-Output "Fixture evidence collected at $runRoot; operator review remains required."
```

Expected `monitor_scale` / `window_dpi`: 100 / 96, 125 / 120, 150 / 144,
200 / 192. The helper calls `GetScaleFactorForMonitor` and `GetDpiForWindow` on
the live History window and captures it with `PrintWindow`; its success is not
proof of text legibility or complete keyboard accessibility. If either observed
value differs, mark that configuration INCONCLUSIVE and investigate the actual
monitor and process DPI awareness; do not replace the value with the requested one.

## Operator inspection and structured decision

For each configuration, inspect the screenshot at native size and retain it with
the redacted log and JSON. Record the operator, UTC time, guest identity, Windows
build, display resolution, observed scale/DPI, source SHA, screenshot hash and
method. Record PASS, FAILED or NOT_RUN separately for:

1. Text and control bounds: no clipped text, overlap, hidden actions or needless
   horizontal scrolling; record the window and display size. Inspect the privacy
   notice and list columns as well as the action row.
2. History behavior: entries and search, delete, open current/new tab, pause and
   resume, clear confirmation and the visible recording state. The fixture checks
   these programmatically; visual observations must be recorded separately.
3. Keyboard and focus: `Ctrl+H` with address/toolbar focus and Chromium web
   content focus; web-page handler precedence; existing `Ctrl+L`, `Ctrl+T`,
   `Ctrl+W`, `Ctrl+Tab`; History `Ctrl+F`, Enter, Delete and Escape. Preserve each
   fixture PASS/NOT_RUN line. Check tab order and visible focus independently.
4. Accessibility: active and paused names/states, all controls reachable by
   keyboard, and meaningful screen-reader/UI Automation properties. The helper
   checks nine active and two paused named, enabled, onscreen elements; it does
   not by itself validate all descriptions, focus order or a screen reader.
5. Resizing, minimum usable size and a small-screen configuration, with explicit
   visible observations and screenshots. Mark unobserved cases NOT_RUN.

The automated fixture drives and closes the History window; it does not pause for
manual interaction. A static screenshot cannot establish behavior or focus order.
If the operator cannot inspect those during an authorized interactive run, use a
separately authorized manual/UI Automation session with an isolated profile and
record it, or mark those individual cases NOT_RUN. Never infer a PASS from the
fixture exit code or the screenshot alone. Record problems and next tests, and
retain both failing and passing evidence.
