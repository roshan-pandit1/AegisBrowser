[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][int]$ProcessId,
    [Parameter(Mandatory=$true)][string]$Executable,
    [Parameter(Mandatory=$true)][string]$EvidenceFile,
    [ValidateRange(1,900)][int]$DeadlineSeconds = 120
)
# Attach only: this script never starts, closes, kills or changes a process.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$expected = '774BB495B545D4B65266E4485B1FA44DC7872457B733E37039043D4295F0F94C'
$executable = (Get-Item -LiteralPath $Executable -Force).FullName
if ((Get-FileHash -LiteralPath $executable -Algorithm SHA256).Hash -ne $expected) { throw 'Executable hash mismatch.' }
$process = [Diagnostics.Process]::GetProcessById($ProcessId)
if (-not [string]::Equals($process.MainModule.FileName, $executable, [StringComparison]::OrdinalIgnoreCase)) { throw 'PID does not identify the supplied executable.' }
$startTime = $process.StartTime.ToUniversalTime().ToString('o')
$until = [Diagnostics.Stopwatch]::StartNew()
while (-not $process.HasExited -and $until.Elapsed.TotalSeconds -lt $DeadlineSeconds) { Start-Sleep -Milliseconds 250; $process.Refresh() }
$exited = $process.HasExited
$exitCode = $null
if ($exited) { try { $exitCode = $process.ExitCode } catch { } }
$record = [ordered]@{
    evidence_kind = 'observed-existing-process'; executable_sha256 = $expected
    process_id = $ProcessId; process_start_utc = $startTime
    observed_at_utc = [DateTime]::UtcNow.ToString('o'); deadline_seconds = $DeadlineSeconds
    exited = $exited; exit_code = $exitCode
    result = if ($exited) { 'EXIT_OBSERVED' } else { 'DEADLINE_INCOMPLETE' }
    interpretation = 'An observed exit does not prove native subprocess quiescence; null exit code is unavailable, not zero.'
}
$json = $record | ConvertTo-Json -Depth 4
$file = [IO.File]::Open([IO.Path]::GetFullPath($EvidenceFile), [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
try { $writer = [IO.StreamWriter]::new($file, [Text.UTF8Encoding]::new($false)); try { $writer.Write($json) } finally { $writer.Dispose() } } finally { $file.Dispose() }
Write-Output $record.result
if (-not $exited) { exit 2 }
