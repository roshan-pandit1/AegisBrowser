[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishDirectory,
    [Parameter(Mandatory)][string]$NoticeDirectory
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Exact binary and notice SHA-256 bindings from Microsoft.Web.WebView2 1.0.4370.26
# (nupkg SHA-256 1C0DACAC84B70109B3FD42F90C53A0BA942ABC3A87590D7A4E0CCD86E4A06CF4).
# This binds shipped SDK binaries to their matching license/notice files; it is not
# a NuGet signature verification or a legal redistribution sign-off.
$files = @(
    @{ root=$PublishDirectory; name='Microsoft.Web.WebView2.Core.dll'; hash='43319ABB99F77A74CC7E05C987E8E3DC9029BFD95BB2BBB9EEF61C4976998313' },
    @{ root=$PublishDirectory; name='Microsoft.Web.WebView2.WinForms.dll'; hash='8419329E63A8F20C3EBD7ACB45895779D252C06C47A325EB5D21A00C78441FB5' },
    @{ root=$PublishDirectory; name='WebView2Loader.dll'; hash='37996D81F0F3A13E93549F74F722FCE25D70B00E93E4A470C34B75D7231BFD1D' },
    @{ root=$NoticeDirectory; name='WEBVIEW2-SDK-LICENSE.txt'; hash='0AF8F1B807512AAE39C2AC1AA4D0CAE65CABECB6FD554B8439A5162A0D6ECA55' },
    @{ root=$NoticeDirectory; name='WEBVIEW2-SDK-THIRD-PARTY-NOTICES.txt'; hash='106423785C5B7EBA0A8E61D1837F2132E9C828E20AD530F565D981C1DF60DD90' }
)
foreach ($item in $files) {
    $file = Join-Path $item.root $item.name
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "WEBVIEW2_NOTICES_MISSING: $($item.name)" }
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -cne $item.hash) {
        throw "WEBVIEW2_NOTICES_MISMATCH: $($item.name)"
    }
}
Write-Output 'WEBVIEW2_NOTICES_PIN_MATCH: PASS (not a complete redistribution review)'
