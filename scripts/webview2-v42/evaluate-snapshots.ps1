[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$EvidenceDirectory,
    [Parameter(Mandatory=$true)][string]$OutputFile
)
# Offline interpretation of allowlisted snapshots only; no process or UI access.
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$files = @('01-start.json','02-page2.json','03-back.json','04-forward.json','05-new-tab.json','06-close-tab.json','process-exit.json')
$records = @{}
foreach ($name in $files) {
    $path = Join-Path $EvidenceDirectory $name
    if (Test-Path -LiteralPath $path -PathType Leaf) { $records[$name] = Get-Content -Raw -LiteralPath $path | ConvertFrom-Json }
}
$expected = '774BB495B545D4B65266E4485B1FA44DC7872457B733E37039043D4295F0F94C'
$identity = $null
foreach ($record in $records.Values) {
    if ($record.executable_sha256 -ne $expected) { throw 'Evidence has unexpected executable identity.' }
    $key = "$($record.process_id)|$($record.process_start_utc)"
    if ($null -eq $identity) { $identity = $key } elseif ($identity -ne $key) { throw 'Evidence mixes process instances.' }
}
function Title-Outcome([string]$file, [string]$title) {
    if (-not $records.ContainsKey($file)) { return 'NOT_RUN' }
    $value = $records[$file].names.PSObject.Properties[$title]
    if ($null -eq $value -or [int]$value.Value -lt 1) { return 'INCONCLUSIVE' }
    return 'OBSERVED_IN_UI_AUTOMATION'
}
$tabOutcome = 'NOT_RUN'
if ($records.ContainsKey('05-new-tab.json') -and $records.ContainsKey('06-close-tab.json')) {
    $before = [int]$records['05-new-tab.json'].tab_items
    $after = [int]$records['06-close-tab.json'].tab_items
    $tabOutcome = if ($before -ge 2 -and $after -eq ($before - 1)) { 'OBSERVED_IN_UI_AUTOMATION' } else { 'INCONCLUSIVE' }
}
$exitOutcome='NOT_RUN'; $exitCode=$null
if ($records.ContainsKey('process-exit.json')) {
    $exitRecord=$records['process-exit.json']; $exitCode=$exitRecord.exit_code
    $exitOutcome = if ($exitRecord.exited -eq $true) { 'EXIT_OBSERVED' } else { 'DEADLINE_INCOMPLETE' }
}
$result=[ordered]@{ evidence_kind='snapshot-interpretation'; process_identity=$identity;
    startup_title=(Title-Outcome '01-start.json' 'Qualification one');
    page2_title=(Title-Outcome '02-page2.json' 'Qualification two');
    back_title=(Title-Outcome '03-back.json' 'Qualification one');
    forward_title=(Title-Outcome '04-forward.json' 'Qualification two');
    tab_count_change=$tabOutcome; process_exit=$exitOutcome; exit_code=$exitCode;
    limitations='UI names and tab counts are observations, not proof of document contents, lifecycle drain, or native quiescence.' }
$file=[IO.File]::Open([IO.Path]::GetFullPath($OutputFile),[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
try { $writer=[IO.StreamWriter]::new($file,[Text.UTF8Encoding]::new($false)); try { $writer.Write(($result | ConvertTo-Json -Depth 5)) } finally { $writer.Dispose() } } finally { $file.Dispose() }
Write-Output 'INTERPRETATION_WRITTEN'
