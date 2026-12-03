# Third-party notices

The CEF and .NET license texts below are copied unmodified from the identified
distributions. The SQLitePCLRaw entry is the canonical Apache 2.0 license text,
as indicated by its NuGet license expression; it is not a package-extracted file.

| File | Package | Version |
| --- | --- | --- |
| `CefSharp-LICENSE.txt` | `CefSharp.Common.NETCore` and `CefSharp.WinForms.NETCore` | `154.0.340` |
| `CEF-LICENSE.txt` | `chromiumembeddedframework.runtime` and `chromiumembeddedframework.runtime.win-x64` | `154.0.34` |
| `CEF-CREDITS.html` | CEF Windows x64 minimal binary distribution | CEF `154.0.34`, Chromium `154.0.8037.98` |
| `DOTNET-RUNTIME-LICENSE.TXT` and `DOTNET-RUNTIME-THIRD-PARTY-NOTICES.TXT` | `Microsoft.NETCore.App.Runtime.win-x64` | `10.0.15` |
| `DOTNET-DESKTOP-LICENSE.TXT` | `Microsoft.WindowsDesktop.App.Runtime.win-x64` | `10.0.15` |
| `WEBVIEW2-SDK-LICENSE.txt` and `WEBVIEW2-SDK-THIRD-PARTY-NOTICES.txt` | `Microsoft.Web.WebView2` | `1.0.4370.26` |
| `SQLITEPCLRAW-APACHE-2.0.txt` | SQLitePCLRaw 2.1.13 core, provider, bundle and native packages | `2.1.13` |

The CEF package identifies Chromium `154.0.8037.98`. Its upstream redistribution
documentation points to the CEF `CREDITS.html` / `about:credits` for Chromium
and additional third-party licensing information:

- <https://github.com/chromiumembedded/cef/blob/14c5a089e8452874cb1a556dc3fde26ed2d87723/LICENSE.txt>
- <https://github.com/cefsharp/CefSharp/blob/v154.0.340/LICENSE>
- <https://github.com/chromiumembedded/cef/blob/14c5a089e8452874cb1a556dc3fde26ed2d87723/docs/general_usage.md>

`CEF-CREDITS.html` is the byte-exact generated credits file from
`cef_binary_154.0.34+g14c5a08+chromium-154.0.8037.98_windows64_minimal.tar.bz2`.
The archive SHA-256 is `c81c34d048d87276f4a18f0b000206710a1709bb67dd658948b87100e1a538da`;
the credits SHA-256 is `eb5a0b6300c58bb8316a66b3e935d55b1456f8f1cf225c979b03d42afa878c4b`.
Packaging checks the credits and `libcef.dll` against their expected hashes.
`CEF-RUNTIME-HASHES.json` also records the official NuGet package identities,
SHA-256 values and exact package-member hashes for the 240 CEF/CefSharp x64
runtime files, resources and locales. On 2026-11-25 UTC, the packages were
checked against the official NuGet catalog SHA-512 values and their NuGet
repository signatures before these hashes were recorded. The package checks
compare both the published and extracted files with this manifest and reject
an altered component. This is file provenance and integrity evidence for
the listed components, not an engine security qualification or license review.
The sources are the official NuGet pages for
[CefSharp.WinForms.NETCore 154.0.340](https://www.nuget.org/packages/CefSharp.WinForms.NETCore/154.0.340),
[CefSharp.Common.NETCore 154.0.340](https://www.nuget.org/packages/CefSharp.Common.NETCore/154.0.340),
and [chromiumembeddedframework.runtime.win-x64 154.0.34](https://www.nuget.org/packages/chromiumembeddedframework.runtime.win-x64/154.0.34).
The upstream HTML links stylesheets at `chrome://` addresses; standalone display
may omit styling. Its inclusion does not establish that notices for every other
shipped dependency are complete or that redistribution has been approved.
The complete inventory and distribution requirements remain open for review.

The .NET files were extracted without modification from the exact 10.0.15
runtime and Windows Desktop NuGet packages downloaded over the official NuGet
HTTPS feed. The package SHA-256 values were
`7423f58917342b9e4bf276fb164d5726d2c90fe2fe989c552b9e39056256a035`
and `a036c174bac57a716e21dedccf96459804e4d8d8c31a08e3a8de649bf7684497`,
respectively. The runtime and desktop nuspecs both identify dotnet/dotnet
commit `8e0f8ed2312954727f8919d7d1c2f78b483b4ee7`. Their coreclr, CoreLib
and Windows Forms binaries match the previously validated CI payload hashes;
the package signatures have not been independently verified. Packaging checks
the actual binary and notice hashes before archiving and after extraction.
This binding covers these files only and is not a legal or security approval.

SQLitePCLRaw 2.1.13 NuGet metadata declares the Apache-2.0 license and
`Copyright 2014-2024 SourceGear, LLC`. `SQLITEPCLRAW-APACHE-2.0.txt` is the
[canonical Apache 2.0 text](https://www.apache.org/licenses/LICENSE-2.0.txt),
SHA-256 `cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30`.
This attribution is based on package metadata; it does not verify the shipped
SQLitePCLRaw binary's exact identity. The package does not identify a source
revision for a version-matched upstream NOTICE; that NOTICE and all remaining
redistribution obligations still require review.

## Microsoft Edge WebView2 SDK and Evergreen Runtime

`WEBVIEW2-SDK-LICENSE.txt` (SHA-256 `0af8f1b807512aae39c2ac1aa4d0cae65cabecb6fd554b8439a5162a0d6eca55`)
and `WEBVIEW2-SDK-THIRD-PARTY-NOTICES.txt` (SHA-256 `106423785c5b7eba0a8e61d1837f2132e9c828e20ad530f565d981c1df60dd90`)
are copied unmodified (`LICENSE.txt` and `NOTICE.txt`) from the pinned NuGet
package [Microsoft.Web.WebView2 1.0.4370.26](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4370.26)
(package SHA-256 `1c0dacac84b70109b3fd42f90c53a0ba942abc3a87590d7a4e0ccd86e4a06cf4`).
Packaging verifies the SHA-256 digests of the bundled SDK binaries
(`Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.WinForms.dll`, and
`x64` `WebView2Loader.dll`) together with both notice files before archiving
and after extraction.

Standard profiles use the shared **Microsoft Edge WebView2 Evergreen Runtime**
installed and serviced independently by Microsoft on Windows 10/11; the
Evergreen Runtime itself is not redistributed inside the Aegis Browser portable
archive. Microsoft makes applicable third-party open-source code available at
<https://thirdpartysource.microsoft.com> (and <https://3rdpartysource.microsoft.com>
as listed in `WEBVIEW2-SDK-THIRD-PARTY-NOTICES.txt`). Neither Microsoft
Corporation nor its contributors endorse, sponsor, or promote Aegis Browser.
