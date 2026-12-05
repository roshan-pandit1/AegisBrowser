[CmdletBinding()]
param([Parameter(Mandatory)][string]$PublishDirectory)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$verifier = Join-Path $PSScriptRoot 'verify-webview2-notices.ps1'
$notices = Join-Path $PSScriptRoot '../../third-party-licenses'
$tempRoot = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
$root = Join-Path $tempRoot ('aegis-webview2-notice-controls-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root -ErrorAction Stop | Out-Null
$wrongCore = Join-Path $root 'Microsoft.Web.WebView2.Core.dll'
$noticeFile = Join-Path $root 'WEBVIEW2-SDK-LICENSE.txt'
[IO.File]::WriteAllText($wrongCore, 'not a webview2 sdk binary')
[IO.File]::WriteAllText($noticeFile, 'not a webview2 sdk license')
try {
    & $verifier -PublishDirectory $PublishDirectory -NoticeDirectory $notices
    foreach ($case in @(
        @{ publish=$root; notices=$notices; expected='WEBVIEW2_NOTICES_MISMATCH: Microsoft.Web.WebView2.Core.dll' },
        @{ publish=$PublishDirectory; notices=$root; expected='WEBVIEW2_NOTICES_MISMATCH: WEBVIEW2-SDK-LICENSE.txt' }
    )) {
        $rejected = $false
        try { & $verifier -PublishDirectory $case.publish -NoticeDirectory $case.notices }
        catch {
            if ($_.Exception.Message -ceq $case.expected) { $rejected = $true } else { throw }
        }
        if (-not $rejected) { throw 'Invalid WebView2 notice control unexpectedly passed.' }
    }
    [IO.File]::Delete($noticeFile)
    $rejected = $false
    try { & $verifier -PublishDirectory $PublishDirectory -NoticeDirectory $root }
    catch {
        if ($_.Exception.Message -ceq 'WEBVIEW2_NOTICES_MISSING: WEBVIEW2-SDK-LICENSE.txt') { $rejected = $true } else { throw }
    }
    if (-not $rejected) { throw 'Missing WebView2 notice control unexpectedly passed.' }
    Write-Output 'PASS: matching WebView2 SDK notices accepted; wrong binary, wrong notice and missing notice rejected'
} finally {
    foreach ($file in @($wrongCore, $noticeFile)) {
        if ([IO.File]::Exists($file)) { [IO.File]::Delete($file) }
    }
    if ([IO.Directory]::Exists($root)) { [IO.Directory]::Delete($root, $false) }
}
