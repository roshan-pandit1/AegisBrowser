$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'session-history-privacy-scan.ps1')

# Purely synthetic bytes and a test-owned disposable directory. No browser runs.
$root = Join-Path ([IO.Path]::GetTempPath()) ('aegis-history-privacy-' + [guid]::NewGuid().ToString('N'))
$canary = [guid]::NewGuid().ToString('N')
$checks = 0
try {
    New-Item -ItemType Directory -Path (Join-Path $root 'profile\Default\Cache'), (Join-Path $root 'temp\Crashpad'), (Join-Path $root 'profile\app') -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $root '.aegis-history-fixture-owned'), 'aegis-history-fixture-v1')
    $patterns = Get-HistoryCanaryPatterns $canary
    foreach ($entry in $patterns.GetEnumerator()) {
        if ($null -eq (Find-HistoryCanaryBytes $entry.Value $patterns)) { throw "Did not detect synthetic encoding $($entry.Key)." }
        $checks++
    }
    if ($null -ne (Find-HistoryCanaryBytes ([Text.Encoding]::UTF8.GetBytes('no synthetic marker here')) $patterns)) { throw 'Unexpected marker match.' }
    $checks++
    [IO.File]::WriteAllBytes((Join-Path $root 'profile\Default\History'), $patterns['utf8-lower'])
    [IO.File]::WriteAllBytes((Join-Path $root 'profile\Default\Cache\data_1'), $patterns['utf16be-lower'])
    [IO.File]::WriteAllBytes((Join-Path $root 'temp\Crashpad\report.dmp'), $patterns['base64-utf8-lower'])
    [IO.File]::WriteAllBytes((Join-Path $root 'profile\app\session-history.json'), $patterns['json-unicode-lower'])
    [IO.File]::WriteAllBytes((Join-Path $root 'temp\unknown.bin'), $patterns['percent-lower'])
    $result = Invoke-HistoryCanaryScan $root $canary
    foreach ($expected in @(@('Browser-engine-managed storage', 2), @('Diagnostic or crash artifacts', 1), @('Application-managed history', 1), @('Unclassified traces', 1))) {
        if (@($result.Hits | Where-Object Category -eq $expected[0]).Count -ne $expected[1]) { throw "Incorrect classification for $($expected[0])." }
        $checks++
    }
    if (($result.Hits | ConvertTo-Json -Compress).Contains($canary)) { throw 'Output leaked the synthetic canary.' }
    $checks++
    $refused = $false
    try { Get-HistoryFixtureFiles (Join-Path $root 'profile') | Out-Null } catch { $refused = $true }
    if (-not $refused) { throw 'Scanner accepted a directory without the fixture root name.' }
    $checks++
    Write-Output "PASS: $checks offline synthetic scanner checks"
} finally {
    if (Test-Path -LiteralPath $root) {
        $resolved = (Resolve-Path -LiteralPath $root).Path
        $tempRoot = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path.TrimEnd('\')
        if (-not $resolved.StartsWith($tempRoot + '\', [StringComparison]::OrdinalIgnoreCase) -or (Split-Path -Leaf $resolved) -notmatch '^aegis-history-privacy-[0-9a-f]{32}$') { throw 'Refusing fixture cleanup outside its owned temporary root.' }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
