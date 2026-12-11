$ErrorActionPreference = 'Stop'
$root = 'C:\Users\rosha\Documents\AegisBrowser-V4-Staging-20261128-224326'
$zip = 'C:\Users\rosha\Downloads\AegisBrowser-V4-Source-Transfer.zip'
if ((Get-Item -LiteralPath $zip).Length -ne 9813589 -or (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne 'D444911554CC5B341C1A33DA53836C1DABCEDF903E78F60F2E321DFECBEC8969') { throw 'ZIP identity mismatch' }
$manifestPath = Join-Path $root 'TRANSFER-MANIFEST.json'
if ((Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash -ne '5F8EDB63FC3487D2C8E5C8C3F388CBB01463A10A3EE47ECFE4CFB8611F31DA53') { throw 'Manifest identity mismatch' }
$m = Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
if ($m.schema -ne 'aegisbrowser-v4-source-transfer-v1' -or $m.source_base -ne 'beafd5456afab2bea025dfd7016d3d079cd24eb4' -or $m.source_head -ne 'c30d8403d72d54b5df1d59c7a1ef2631a68386de' -or @($m.files).Count -ne 65) { throw 'Manifest identity/count mismatch' }
$expected = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
$dirs = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($entry in $m.files) {
  $p = [string]$entry.path
  if ($p -notmatch '^[A-Za-z0-9_.-]+(/[A-Za-z0-9_.-]+)*$' -or @($p.Split('/') | Where-Object { $_ -eq '.' -or $_ -eq '..' -or $_.EndsWith('.') -or $_ -match '^(?i:con|prn|aux|nul|com[1-9]|lpt[1-9])(\.|$)' }).Count -ne 0) { throw "Unsafe path: $p" }
  if ($expected.ContainsKey($p) -or $p -ieq 'TRANSFER-MANIFEST.json') { throw "Duplicate path: $p" }
  $expected.Add($p,$entry)
  $parts = $p.Split('/')
  for ($i=1; $i -lt $parts.Length; $i++) { [void]$dirs.Add(($parts[0..($i-1)] -join '/')) }
}
$ancestor = Get-Item -LiteralPath $root -Force
while ($null -ne $ancestor) { if ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse ancestor: $($ancestor.FullName)" }; $ancestor = $ancestor.Parent }
$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$pending = [Collections.Generic.Stack[object]]::new()
$pending.Push((Get-Item -LiteralPath $root -Force))
while ($pending.Count -gt 0) {
  $dir = $pending.Pop()
  foreach ($item in Get-ChildItem -LiteralPath $dir.FullName -Force) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse point: $($item.FullName)" }
    $rel = $item.FullName.Substring($root.Length + 1).Replace('\','/')
    if ($item.PSIsContainer) { if (-not $dirs.Contains($rel)) { throw "Unexpected directory: $rel" }; $pending.Push($item); continue }
    if ($rel -ieq 'TRANSFER-MANIFEST.json') { continue }
    if (-not $expected.ContainsKey($rel) -or -not $seen.Add($rel)) { throw "Unexpected/duplicate file: $rel" }
    $entry = $expected[$rel]
    if ($item.Length -ne [long]$entry.bytes -or (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash -ne $entry.sha256) { throw "File mismatch: $rel" }
  }
}
if ($seen.Count -ne 65) { throw 'Missing files' }
Write-Output 'PASS: ZIP and manifest identities; 65 payload paths, lengths and SHA-256 hashes; no unexpected paths or reparse points observed.'
