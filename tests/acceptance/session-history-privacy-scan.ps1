# Functions shared by the disposable browser fixture and the offline scanner test.
# This is a byte-pattern scan, not an assertion that no other representation exists.
function Get-HistoryCanaryPatterns([string] $Canary) {
    if ($Canary -cnotmatch '^[0-9a-f]{32}$') { throw 'Expected a generated 32-character hexadecimal canary.' }
    $patterns = [ordered]@{}
    foreach ($case in @('lower', 'upper')) {
        $value = if ($case -eq 'lower') { $Canary } else { $Canary.ToUpperInvariant() }
        $patterns["utf8-$case"] = [Text.Encoding]::UTF8.GetBytes($value)
        $patterns["utf16le-$case"] = [Text.Encoding]::Unicode.GetBytes($value)
        $patterns["utf16be-$case"] = [Text.Encoding]::BigEndianUnicode.GetBytes($value)
        $encoded = [Text.Encoding]::UTF8.GetBytes($value)
        $patterns["percent-$case"] = [Text.Encoding]::ASCII.GetBytes((($encoded | ForEach-Object { '%{0:x2}' -f $_ }) -join ''))
        $patterns["json-unicode-$case"] = [Text.Encoding]::ASCII.GetBytes((($encoded | ForEach-Object { '\u{0:x4}' -f $_ }) -join ''))
        $patterns["base64-utf8-$case"] = [Text.Encoding]::ASCII.GetBytes([Convert]::ToBase64String($encoded))
        $patterns["base64-utf16le-$case"] = [Text.Encoding]::ASCII.GetBytes([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($value)))
    }
    return $patterns
}

function Find-HistoryCanaryBytes([byte[]] $Bytes, $Patterns) {
    # Latin-1 maps each byte to one character, allowing binary-safe ordinal search.
    $latin1 = [Text.Encoding]::GetEncoding(28591)
    $data = $latin1.GetString($Bytes)
    foreach ($name in $Patterns.Keys) {
        if ($data.IndexOf($latin1.GetString($Patterns[$name]), [StringComparison]::OrdinalIgnoreCase) -ge 0) { return $name }
    }
    return $null
}

function Get-HistoryScanCategory([string] $RelativePath) {
    $path = $RelativePath.Replace('/', '\')
    if ($path -match '(?i)(^|\\)(session[-_ ]?history|history\.(json|db))(\.|\\|$)') { return 'Application-managed history' }
    if ($path -match '(?i)(^|\\)(crashpad|crash reports|crashes|dumps|diagnostics?|logs?)(\\|$)|\.(dmp|mdmp|log|etl)$|(^|\\)(stdout|stderr)(\.|$)') { return 'Diagnostic or crash artifacts' }
    if ($path -match '(?i)^profile\\(Default\\(History(-wal|-shm)?$|Cache\\|Code Cache\\|GPUCache\\|Service Worker\\|IndexedDB\\|Local Storage\\|Session Storage\\|Network\\|Storage\\|WebStorage\\)|segmentation_platform\\|CrashpadMetrics-active\.pma$|Local State$)') { return 'Browser-engine-managed storage' }
    return 'Unclassified traces'
}

function Get-HistoryFixtureFiles([string] $Root) {
    $item = Get-Item -LiteralPath $Root -Force
    if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Fixture root must be a non-reparse directory.' }
    if ($item.Name -notmatch '^aegis-history-privacy-[0-9a-f]{32}$') { throw 'Refusing a root without the disposable fixture name.' }
    $sentinel = Join-Path $item.FullName '.aegis-history-fixture-owned'
    $sentinelInfo = Get-Item -LiteralPath $sentinel -Force
    if ($sentinelInfo.PSIsContainer -or ($sentinelInfo.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $sentinelInfo.Length -gt 64 -or [IO.File]::ReadAllText($sentinel) -cne 'aegis-history-fixture-v1') { throw 'Refusing a root without its fixture ownership sentinel.' }
    $stack = New-Object 'System.Collections.Generic.Stack[System.IO.DirectoryInfo]'
    $stack.Push($item)
    $count = 0
    while ($stack.Count -gt 0) {
        $directory = $stack.Pop()
        foreach ($child in @(Get-ChildItem -LiteralPath $directory.FullName -Force)) {
            $count++
            if ($count -gt 20000) { throw 'Fixture scan exceeds the item limit.' }
            if ($child.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Refusing to traverse a reparse point in the fixture.' }
            if ($child.PSIsContainer) { $stack.Push($child) } else { $child }
        }
    }
}

function Invoke-HistoryCanaryScan([string] $Root, [string] $Canary) {
    $patterns = Get-HistoryCanaryPatterns $Canary
    try { $files = @(Get-HistoryFixtureFiles $Root) }
    catch { throw 'INCOMPLETE: fixture root or directory traversal was rejected or unreadable.' }
    $hits = @()
    $total = 0L
    foreach ($file in $files) {
        if ($file.Length -gt 128MB) { throw 'INCOMPLETE: a fixture file exceeds the 128 MiB scan limit.' }
        $total += $file.Length
        if ($total -gt 1GB) { throw 'INCOMPLETE: fixture scan exceeds the 1 GiB total byte limit.' }
        try { $data = [IO.File]::ReadAllBytes($file.FullName) }
        catch { throw 'INCOMPLETE: a fixture file could not be read.' }
        $encoding = Find-HistoryCanaryBytes $data $patterns
        if ($null -ne $encoding) {
            $relative = $file.FullName.Substring((Get-Item -LiteralPath $Root).FullName.TrimEnd('\').Length + 1)
            # Never disclose the marker if it appears in a fixture-owned filename.
            foreach ($p in $patterns.Values) {
                $value = [Text.Encoding]::ASCII.GetString($p)
                if ($value.Length -gt 0 -and $value -notmatch '[^\x20-\x7e]') { $relative = $relative.Replace($value, '[redacted]') }
            }
            $hits += [pscustomobject]@{ Category = Get-HistoryScanCategory $relative; RelativePath = $relative; Encoding = $encoding }
        }
    }
    return [pscustomobject]@{ Files = $files; Hits = $hits; BytesScanned = $total }
}
