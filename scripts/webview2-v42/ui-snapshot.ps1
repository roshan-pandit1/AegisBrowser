[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][int]$ProcessId,
    [Parameter(Mandatory=$true)][string]$Executable,
    [Parameter(Mandatory=$true)][string]$EvidenceFile
)
# Read-only UI Automation snapshot of allowlisted names in the target process.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$expected = '774BB495B545D4B65266E4485B1FA44DC7872457B733E37039043D4295F0F94C'
$exe = (Get-Item -LiteralPath $Executable -Force).FullName
if ((Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -ne $expected) { throw 'Executable hash mismatch.' }
$process = [Diagnostics.Process]::GetProcessById($ProcessId)
if (-not [string]::Equals($process.MainModule.FileName, $exe, [StringComparison]::OrdinalIgnoreCase)) { throw 'PID does not identify the supplied executable.' }
$root = [Windows.Automation.AutomationElement]::RootElement
$condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $ProcessId)
$window = $root.FindFirst([Windows.Automation.TreeScope]::Children, $condition)
if ($null -eq $window) { throw 'Application window not found.' }
$elements = $window.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition)
if ($elements.Count -gt 2048) { throw 'UI tree exceeds snapshot limit.' }
$allowed = @('Qualification','Qualification one','Qualification two','Initializing','Ready | Synthetic pages only; no network containment claim.','Loading synthetic content | Synthetic pages only; no network containment claim.','No tab')
$counts = [ordered]@{}
foreach ($name in $allowed) { $counts[$name] = 0 }
$tabs = 0
foreach ($element in $elements) {
    $current = $element.Current
    if ($current.ControlType -eq [Windows.Automation.ControlType]::TabItem) { $tabs++ }
    if ($null -ne $current.Name -and $counts.Contains($current.Name)) { $counts[$current.Name]++ }
}
$record = [ordered]@{ evidence_kind='allowlisted-ui-snapshot'; executable_sha256=$expected; process_id=$ProcessId;
    process_start_utc=$process.StartTime.ToUniversalTime().ToString('o'); observed_utc=[DateTime]::UtcNow.ToString('o');
    tab_items=$tabs; names=$counts; interpretation='Absence from UI Automation is inconclusive; no lifecycle or native quiescence claim.' }
$file = [IO.File]::Open([IO.Path]::GetFullPath($EvidenceFile), [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
try { $writer=[IO.StreamWriter]::new($file,[Text.UTF8Encoding]::new($false)); try { $writer.Write(($record | ConvertTo-Json -Depth 5)) } finally { $writer.Dispose() } } finally { $file.Dispose() }
Write-Output 'SNAPSHOT_WRITTEN'
