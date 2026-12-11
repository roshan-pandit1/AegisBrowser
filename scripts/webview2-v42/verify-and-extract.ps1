[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$ZipPath,
    [string]$Destination,
    [switch]$VerifyOnly
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zipHash = 'FF32E4AD5AA6F5FA1838BA1C76211A25063C47095DDE61296E0CB7FF57A70FD9'
$manifestHash = 'C73A846B838D32686776D2A0254E46A2D242850D9A42AF41D2112A372C737715'
$exeHash = '774BB495B545D4B65266E4485B1FA44DC7872457B733E37039043D4295F0F94C'
function Check-Chain([string]$path) {
    $item = Get-Item -LiteralPath $path -Force
    while ($null -ne $item) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Reparse point in existing path chain.' }
        $item = $item.Parent
    }
}
function Hash-Stream([IO.Stream]$stream) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-', '') } finally { $sha.Dispose() }
}
function Check-Name([string]$name) {
    if ($name -notmatch '^[A-Za-z0-9_.+ -]+(/[A-Za-z0-9_.+ -]+)*$') { throw "Unsafe archive path: $name" }
    foreach ($part in $name.Split('/')) {
        if ($part -eq '.' -or $part -eq '..' -or $part.EndsWith('.') -or $part.EndsWith(' ') -or
            $part -match '^(?i:con|prn|aux|nul|com[1-9]|lpt[1-9])(\.|$)') { throw "Unsafe path component: $name" }
    }
}
$zipItem = Get-Item -LiteralPath $ZipPath -Force
Check-Chain $zipItem.DirectoryName
if (($zipItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $zipItem.Length -ne 207737169 -or
    (Get-FileHash -LiteralPath $zipItem.FullName -Algorithm SHA256).Hash -ne $zipHash) { throw 'ZIP identity mismatch.' }
if (-not $VerifyOnly) {
    if ([string]::IsNullOrWhiteSpace($Destination)) { throw 'Destination is required unless VerifyOnly is set.' }
    $Destination = [IO.Path]::GetFullPath($Destination)
    if (Test-Path -LiteralPath $Destination) { throw 'Destination must not already exist.' }
    $parent = [IO.Path]::GetDirectoryName($Destination)
    Check-Chain $parent
}
$archive = [IO.Compression.ZipFile]::OpenRead($zipItem.FullName)
try {
    if ($archive.Entries.Count -ne 274) { throw 'Unexpected ZIP entry count.' }
    $entries = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $archive.Entries) {
        Check-Name $entry.FullName
        if ($entries.ContainsKey($entry.FullName)) { throw 'Duplicate archive path.' }
        # Reject Unix symlink entries and Windows reparse attributes.
        $attrs = [long]$entry.ExternalAttributes -band 0xffffffffL
        if ((($attrs -shr 16) -band 0xf000) -eq 0xa000 -or ($attrs -band 0x400) -ne 0) { throw 'Linked ZIP entry.' }
        $entries.Add($entry.FullName, $entry)
    }
    if (-not $entries.ContainsKey('ARTIFACT-MANIFEST.json')) { throw 'Manifest missing.' }
    $entry = $entries['ARTIFACT-MANIFEST.json']
    if ($entry.Length -gt 1048576) { throw 'Oversized manifest.' }
    $s = $entry.Open(); $memory = [IO.MemoryStream]::new()
    try { $s.CopyTo($memory); $bytes = $memory.ToArray() } finally { $s.Dispose(); $memory.Dispose() }
    $ms = [IO.MemoryStream]::new($bytes)
    try { if ((Hash-Stream $ms) -ne $manifestHash) { throw 'Manifest identity mismatch.' } } finally { $ms.Dispose() }
    $text = [Text.Encoding]::UTF8.GetString($bytes).TrimStart([char]0xfeff)
    $manifest = $text | ConvertFrom-Json
    if ($manifest.schema -ne 'aegisbrowser-v41-candidate-v1' -or @($manifest.files).Count -ne 273) { throw 'Manifest schema or count mismatch.' }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($item in $manifest.files) {
        $name = [string]$item.path; Check-Name $name
        if (-not $seen.Add($name) -or $name -ieq 'ARTIFACT-MANIFEST.json' -or -not $entries.ContainsKey($name)) { throw 'Duplicate or missing manifest entry.' }
        $e = $entries[$name]
        if ($e.Length -ne [long]$item.bytes -or $e.Length -lt 0) { throw "Length mismatch: $name" }
        $s = $e.Open(); try { $hash = Hash-Stream $s } finally { $s.Dispose() }
        if ($hash -ne $item.sha256) { throw "Hash mismatch: $name" }
        if ($name -ceq 'AegisBrowser.exe' -and $hash -ne $exeHash) { throw 'Executable identity mismatch.' }
    }
    if (-not $seen.Contains('AegisBrowser.exe')) { throw 'Executable missing.' }
    if (-not $VerifyOnly) {
        [void][IO.Directory]::CreateDirectory($Destination)
        Check-Chain $Destination
        foreach ($e in $archive.Entries) {
            $relative = $e.FullName.Replace('/', [IO.Path]::DirectorySeparatorChar)
            $target = [IO.Path]::GetFullPath([IO.Path]::Combine($Destination, $relative))
            if (-not $target.StartsWith($Destination.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Extraction escaped destination.' }
            $dir = [IO.Path]::GetDirectoryName($target)
            [void][IO.Directory]::CreateDirectory($dir); Check-Chain $dir
            $inputStream = $e.Open()
            try { $outputStream = [IO.File]::Open($target, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
                try { $inputStream.CopyTo($outputStream) } finally { $outputStream.Dispose() }
            } finally { $inputStream.Dispose() }
        }
        $actual = @(Get-ChildItem -LiteralPath $Destination -Recurse -Force -File)
        if ($actual.Count -ne 274) { throw 'Extracted file count mismatch.' }
        foreach ($item in $manifest.files) {
            $file = Join-Path $Destination $item.path.Replace('/', '\')
            if ((Get-Item -LiteralPath $file -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Extracted reparse point.' }
            if ((Get-Item -LiteralPath $file).Length -ne [long]$item.bytes -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $item.sha256) { throw "Extracted mismatch: $($item.path)" }
        }
        if ((Get-FileHash -LiteralPath (Join-Path $Destination 'ARTIFACT-MANIFEST.json') -Algorithm SHA256).Hash -ne $manifestHash) { throw 'Extracted manifest mismatch.' }
    }
    Write-Output "PASS: 273 payload files and manifest verified; executable SHA-256 $exeHash. VerifyOnly=$VerifyOnly"
} finally { $archive.Dispose() }
