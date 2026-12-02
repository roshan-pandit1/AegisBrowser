param([Parameter(Mandatory=$true)][string]$BrowserTestsExe)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'session-history-privacy-scan.ps1')
$scanRoot = Join-Path ([IO.Path]::GetTempPath()) ('aegis-history-privacy-' + [guid]::NewGuid().ToString('N'))
$tempDir = Join-Path $scanRoot 'temp'
$profileDir = Join-Path $scanRoot 'profile'
New-Item -ItemType Directory -Path $tempDir,$profileDir | Out-Null
[IO.File]::WriteAllText((Join-Path $scanRoot '.aegis-history-fixture-owned'), 'aegis-history-fixture-v1')
$before = @(Get-ChildItem -LiteralPath $scanRoot -File -Recurse | ForEach-Object FullName)
$marker = [guid]::NewGuid().ToString('N')
$oldTemp = $env:TEMP; $oldTmp = $env:TMP
try {
    $env:TEMP = $tempDir; $env:TMP = $tempDir
    foreach ($phase in @('history-privacy-write', 'history-privacy-read')) {
        $output = & $BrowserTestsExe $phase $profileDir $marker 2>&1
        $code = $LASTEXITCODE
        $text = $output -join "`n"
        if ($null -ne (Find-HistoryCanaryBytes ([Text.Encoding]::UTF8.GetBytes($text)) (Get-HistoryCanaryPatterns $marker))) { throw 'The canary appeared in fixture stdout or stderr.' }
        if ($code -ne 0 -or $text -match 'Check failed:|FATAL:|ASSERTION FAILED') { throw "Privacy phase failed: $phase; exit code $code." }
        $output | Where-Object { $_ -match '^PASS:' }
    }
    $scan = Invoke-HistoryCanaryScan $scanRoot $marker
    $files = @($scan.Files)
    $chromiumHits = @($scan.Hits | Where-Object Category -eq 'Browser-engine-managed storage').Count
    $unclassifiedHits = @($scan.Hits | Where-Object Category -eq 'Unclassified traces').Count
    $applicationHits = @($scan.Hits | Where-Object Category -eq 'Application-managed history').Count
    $diagnosticHits = @($scan.Hits | Where-Object Category -eq 'Diagnostic or crash artifacts').Count
    # Descriptive path classification is tentative. Preserve the original, narrower
    # CI exception: other engine-looking paths still fail pending investigation.
    $outsideOriginalAllowlist = @($scan.Hits | Where-Object { $_.RelativePath -notmatch '(?i)^profile\\(Default\\History(-wal|-shm)?|Default\\Cache\\Cache_Data\\.+|segmentation_platform\\ukm_db(-wal|-shm)?)$' }).Count
    foreach ($hit in $scan.Hits) { Write-Output ('CANARY_OBSERVATION: ' + ($hit | ConvertTo-Json -Compress)) }
    $added = @($files | Where-Object { $_.FullName -notin $before })
    $featureFiles = @($added | Where-Object { $_.Name -match '(?i)session[-_ ]?history' })
    Write-Output "SCAN_RESULT files=$($files.Count) added=$($added.Count) bytes=$($scan.BytesScanned) chromium_matches=$chromiumHits application_matches=$applicationHits diagnostic_matches=$diagnosticHits unclassified_matches=$unclassifiedHits"
    Write-Output "Disposable scan root: $scanRoot"
    if ($unclassifiedHits -ne 0) { throw 'A canary was found in an unclassified file.' }
    if ($applicationHits -ne 0) { throw 'A canary was found in application-managed history.' }
    if ($diagnosticHits -ne 0) { throw 'A canary was found in a diagnostic or crash artifact.' }
    if ($outsideOriginalAllowlist -ne 0) { throw 'A canary was found outside the original narrowly scoped Chromium allowlist.' }
    if ($featureFiles.Count -ne 0) { throw 'A session-history-named file appeared in the fixture.' }
    Write-Output 'PASS: no session-history-named file appeared in the fixture'
    Write-Output 'PASS: no canary in fixture stdout, stderr, or unclassified scanned files'
} finally { $env:TEMP = $oldTemp; $env:TMP = $oldTmp }
