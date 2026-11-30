[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][int]$ProcessId,
    [Parameter(Mandatory=$true)][string]$Executable,
    [Parameter(Mandatory=$true)][ValidateSet('Page1','Page2','Back','Forward','Reload','Stop','NewTab','CloseTab','Diagnostics')][string]$Action
)
# Drives one named control in an already running, hash-checked candidate.
# A successful Invoke means only that UI Automation accepted the request.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$expected = '774BB495B545D4B65266E4485B1FA44DC7872457B733E37039043D4295F0F94C'
$exe = (Get-Item -LiteralPath $Executable -Force).FullName
if ((Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -ne $expected) { throw 'Executable hash mismatch.' }
$process = [Diagnostics.Process]::GetProcessById($ProcessId)
if (-not [string]::Equals($process.MainModule.FileName, $exe, [StringComparison]::OrdinalIgnoreCase)) { throw 'PID does not identify the supplied executable.' }
$names = @{Page1='Page 1';Page2='Page 2';Back='Back';Forward='Forward';Reload='Reload';Stop='Stop';NewTab='New tab';CloseTab='Close tab';Diagnostics='Diagnostics'}
$root = [Windows.Automation.AutomationElement]::RootElement
$pidCondition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, $ProcessId)
$window = $root.FindFirst([Windows.Automation.TreeScope]::Children, $pidCondition)
if ($null -eq $window) { throw 'Application window not found.' }
$nameCondition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $names[$Action])
$typeCondition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Button)
$condition = [Windows.Automation.AndCondition]::new($nameCondition, $typeCondition)
$button = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
if ($null -eq $button -or -not $button.Current.IsEnabled) { throw 'Expected enabled button not found.' }
$pattern = $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)
$pattern.Invoke()
Write-Output "INVOKED: $Action. Observe the UI outcome independently."
