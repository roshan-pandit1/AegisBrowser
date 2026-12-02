# Instrumented V4.2 development candidate

**Runtime acceptance: NOT_RUN. Production readiness: NO_GO.** This candidate
is the integrated AegisBrowser application, not a separate browser fixture.
It includes the current, uncommitted V4.4A.2 proxy work as well as the V4.2
qualification changes. CefSharp remains the default and protected-proxy
profiles remain blocked. No live browser was executed for this candidate.

Use only after separate authorization in a verified disposable Windows x64 VM,
with synthetic profiles, an isolated network and no personal data. The package
is framework-dependent and needs the x64 .NET 10 runtime, Windows Desktop
runtime and a separately installed compatible WebView2 Runtime. Its
`AegisBrowser.runtimeconfig.json` requests runtime version 10.0.0; record the
actual resolved versions. WebView2 SDK signature chain, timestamp and revocation
freshness are not independently qualified.

The exact parser syntax is:

```text
AegisBrowser.exe --engine=webview2 --qualification-profile=11111111-1111-1111-1111-111111111111 --lifecycle-scenario=Normal
```

Replace the example with a fresh nonempty synthetic GUID. Accepted,
case-sensitive scenarios are `Normal`, `OnePending`, `BothPending`,
`RepeatedClose`, `PartialInitializationFailure` and `DrainTimeout`. The
scenario flag is available only in the qualification shell, not the main
experimental engine or normal profiles. Each scenario creates two controls;
pending work uses explicit application-owned asynchronous barriers without
blocking the STA. Preconditions and requested/actual scenario are recorded.
Partial initialization injects a managed failure after environment creation
and before controller creation; it is not a genuine native failure. DrainTimeout
is INCOMPLETE, keeps the reservation and requires separately authorized manual
barrier release and close. A timeout or a later retry is not a successful
scenario. The qualification UI also exposes a separate actual-resource hold.

For synthetic storage, append `--storage-qualification=true`; to request a
WebView2 InPrivate controller also append `--storage-inprivate=true`. InPrivate
requires the storage flag. Default content retains its restrictive CSP; the
storage mode admits only fixed synthetic endpoints and packaged probe logic.
Cookies, HttpOnly cookies, localStorage, sessionStorage, IndexedDB, Cache
Storage and service workers have positive controls. Test separate profiles in
both directions, reopen and restart, and test session and InPrivate lifetimes
separately. The WebView2 option creates or opens a profile on disk: it does not
prove deletion or ephemeral behavior. All such runtime storage results are
NOT_RUN, and unsupported mechanisms or missing positive controls cannot pass.

Sanitized bounded records include synthetic profile/control identity, STA and
managed-work observations. A navigation observation is not authenticated
dispatch ownership. Zero tracked work, managed control disposal and process
exit do not prove native subprocess quiescence or network containment.
Qualification profiles are reserved below
`%LOCALAPPDATA%\AegisBrowser-WebView2-Qualification`; incomplete shutdown
retains the in-process reservation. The reservation reduces namespace races but
is not an OS isolation boundary and ends on process exit. See
`webview2-v42-profile-reservation.md` and `webview2-v42-storage-instrumentation.md`.

The package includes `tools/EvidenceEvaluator/EvidenceEvaluator.dll`, its
runtime configuration and dependencies. The interactive PowerShell procedure
and evaluator usage are in `webview2-v42-instrumented-evidence.md`; they do not
require executing a `.ps1` file or changing execution policy. Verify the archive,
manifest and all extracted file hashes before any later authorized run. The
older V4.1 verifier has fixed identities and does not verify this candidate.
The evaluator distinguishes PASS, FAIL, INCONCLUSIVE, NOT_RUN and BLOCKED;
its results describe supplied observations and do not authenticate them.

The existing Profile B test guard is untouched and its legacy path remains
unconditionally blocked pending a reviewed trusted authorization verifier.

## Candidate identity and interactive verification

The archive is `AegisBrowser-WebView2-V42-Instrumented-20261130-v1.zip`,
208,118,581 bytes, SHA-256
`EE52698DEE413C6F97CC81A4DEA257D2A0B53A7878752C052CAC621D0D768810`.
Its embedded `ARTIFACT-MANIFEST.json` SHA-256 is
`DAA2B9235A2FB08C2F6D4F07CF63FB43B1C85C02E163A149BA09D9D3561CD737`.
The archive has 286 payload files plus that manifest. `AegisBrowser.exe`
SHA-256 is `92D195D1BC5ACA44906ED93DA5AE34D28A0F38E7FAFAC81C16FFF83A6784A061`;
`AegisBrowser.dll` is `6680ECE6DAC2D711919C175E0D12E2C7DAE2DC560689D2486772654574276B07`;
`AegisBrowser.Core.dll` is `5E74AD0B76FB42AEB9FD3AD3E9A2003A423DABE02042945A71418F56D61F3067`.
The executable hash alone does not bind the managed assemblies. The package's
copy of this README precedes this identity section because an archive cannot
contain its own final hash.

On an authorized VM, the following commands may be pasted into interactive
PowerShell without changing execution policy. Supply the transferred ZIP path
and a **new**, user-writable destination with an existing trusted parent. The
commands refuse unexpected files and reparse points and verify each payload;
same-user filesystem replacement between checks remains a residual race.
On any failure, leave partial files in place and do not launch the application.

```powershell
$zip = 'C:\path-to-transfer\AegisBrowser-WebView2-V42-Instrumented-20261130-v1.zip'
$dest = [IO.Path]::GetFullPath('C:\path-to-new-candidate-directory').TrimEnd('\')
$zipHash = 'EE52698DEE413C6F97CC81A4DEA257D2A0B53A7878752C052CAC621D0D768810'
$manifestHash = 'DAA2B9235A2FB08C2F6D4F07CF63FB43B1C85C02E163A149BA09D9D3561CD737'
if ((Get-Item -LiteralPath $zip).Length -ne 208118581 -or (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $zipHash) { throw 'ZIP identity mismatch.' }
if (Test-Path -LiteralPath $dest) { throw 'Destination already exists.' }
$parent = Get-Item -LiteralPath (Split-Path -Parent $dest) -Force
while ($null -ne $parent) {
    if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked destination ancestor.' }
    $parent = $parent.Parent
}
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    if ($archive.Entries.Count -ne 287) { throw 'Unexpected archive entry count.' }
    $zipNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $archive.Entries) {
        $name = $entry.FullName
        if ($name -notmatch '^[A-Za-z0-9_.+ -]+(/[A-Za-z0-9_.+ -]+)*$' -or -not $zipNames.Add($name)) { throw 'Unsafe or duplicate archive path.' }
        foreach ($part in $name.Split('/')) {
            if ($part -eq '.' -or $part -eq '..' -or $part.EndsWith('.') -or $part.EndsWith(' ') -or $part -match '^(?i:con|prn|aux|nul|com[1-9]|lpt[1-9])(\.|$)') { throw 'Unsafe archive component.' }
        }
        $attrs = [long]$entry.ExternalAttributes -band 0xffffffffL
        if ((($attrs -shr 16) -band 0xf000) -eq 0xa000 -or ($attrs -band 0x400) -ne 0) { throw 'Linked archive entry.' }
    }
    [void][IO.Directory]::CreateDirectory($dest)
    foreach ($entry in $archive.Entries) {
        $target = [IO.Path]::GetFullPath([IO.Path]::Combine($dest, $entry.FullName.Replace('/', '\')))
        if (-not $target.StartsWith($dest + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Archive escaped destination.' }
        $dir = [IO.Path]::GetDirectoryName($target)
        [void][IO.Directory]::CreateDirectory($dir)
        $ancestor = Get-Item -LiteralPath $dir -Force
        while ($null -ne $ancestor) {
            if ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked extraction path.' }
            $ancestor = $ancestor.Parent
        }
        $inputStream = $entry.Open()
        try {
            $outputStream = [IO.File]::Open($target, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
            try { $inputStream.CopyTo($outputStream) } finally { $outputStream.Dispose() }
        } finally { $inputStream.Dispose() }
    }
} finally { $archive.Dispose() }
$manifestPath = Join-Path $dest 'ARTIFACT-MANIFEST.json'
if ((Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash -ne $manifestHash) { throw 'Manifest mismatch.' }
$m = Get-Content -Raw -LiteralPath $manifestPath | ConvertFrom-Json
if ($m.schema -ne 'aegisbrowser-v42-instrumented-candidate-v1' -or @($m.files).Count -ne 286) { throw 'Manifest schema/count mismatch.' }
$expected = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($entry in $m.files) {
    $name = [string]$entry.path
    if ($name -notmatch '^[A-Za-z0-9_.+ -]+(/[A-Za-z0-9_.+ -]+)*$' -or $expected.ContainsKey($name) -or $name -ieq 'ARTIFACT-MANIFEST.json') { throw 'Unsafe or duplicate manifest path.' }
    foreach ($part in $name.Split('/')) { if ($part -eq '.' -or $part -eq '..' -or $part.EndsWith('.') -or $part.EndsWith(' ')) { throw 'Unsafe path component.' } }
    $expected.Add($name, $entry)
}
$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$pending = [Collections.Generic.Stack[object]]::new()
$pending.Push((Get-Item -LiteralPath $dest -Force))
while ($pending.Count -gt 0) {
    $dir = $pending.Pop()
    foreach ($item in Get-ChildItem -LiteralPath $dir.FullName -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked extracted path.' }
        $name = $item.FullName.Substring($dest.Length + 1).Replace('\','/')
        if ($item.PSIsContainer) { $pending.Push($item); continue }
        if ($name -ieq 'ARTIFACT-MANIFEST.json') { continue }
        if (-not $expected.ContainsKey($name) -or -not $seen.Add($name)) { throw 'Unexpected or duplicate file.' }
        $entry = $expected[$name]
        if ($item.Length -ne [long]$entry.bytes -or (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash -ne $entry.sha256) { throw 'Payload mismatch.' }
    }
}
if ($seen.Count -ne 286) { throw 'Missing payload file.' }
Write-Output 'PASS: 286 payload files and manifest verified.'
```
