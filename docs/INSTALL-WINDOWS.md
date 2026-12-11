# Aegis Browser — Windows 11 Installation & Usage Guide (Release A RC)

> **Release Status:** Unsigned Windows 11 x64 Release Candidate (`AegisBrowser-Release-A-RC-win-x64-unsigned.zip`). Authenticode code signing (`A-RELEASE-01`) is not yet configured. Always verify the SHA-256 checksum before launching.

## 1. System Requirements

- **Operating System:** Windows 11 x64 (or Windows 10 22H2 x64).
- **.NET Runtime:** Bundled self-contained (`.NET 10.0.15` is included inside the ZIP; no separate `.NET` installation is needed).
- **Browser Engine:** **Microsoft Edge WebView2 Evergreen Runtime** (preinstalled and serviced by Windows Update on Windows 11).
  - Legacy `CefSharp` / `libcef.dll` binaries have been completely removed in Release A (~200 MB smaller footprint; renderer processes run sandboxed at Untrusted Mandatory Level `S-1-16-0`).
  - If the WebView2 Evergreen Runtime is missing or damaged on a machine, Aegis Browser displays a clear startup message rather than crashing. Repair it via **Windows Settings > Apps > Installed apps > Microsoft Edge WebView2 Runtime > Modify > Repair** or install it from Microsoft's official WebView2 page.

## 2. Verify Checksum, Unpack & Handle Windows SmartScreen

1. **Download** both `AegisBrowser-Release-A-RC-win-x64-unsigned.zip` and `SHA256SUMS.txt` from the GitHub Release page.
2. **Verify the SHA-256 checksum** in PowerShell before extracting:
   ```powershell
   Get-FileHash .\AegisBrowser-Release-A-RC-win-x64-unsigned.zip -Algorithm SHA256
   Get-Content .\SHA256SUMS.txt
   ```
   Confirm the 64-character hex digest matches `SHA256SUMS.txt` byte-for-byte. Stop immediately if the hash does not match.
3. **Optional — Clear Mark-of-the-Web after verifying the hash** (or review SmartScreen interactively in Step 5):
   ```powershell
   Unblock-File .\AegisBrowser-Release-A-RC-win-x64-unsigned.zip
   ```
4. **Extract the entire archive** to a writable local folder (for example, `C:\Users\<You>\Apps\AegisBrowser`). Keep all `.dll` files, `third-party-licenses\`, and documentation files together—do **not** double-click `AegisBrowser.exe` from inside File Explorer's ZIP preview or move `AegisBrowser.exe` out of its folder.
5. **Launching & Windows Defender SmartScreen:**
   - Run `AegisBrowser\AegisBrowser.exe` (standard user; administrator privileges are **not** required).
   - Because this Release Candidate is **unsigned** (no Authenticode certificate configured yet), Windows Defender SmartScreen may show **"Windows protected your PC"**. After confirming your `Get-FileHash` SHA-256 matched the official release checksum in Step 2, click **More info** -> **Run anyway** (per your organization's policy for unsigned software).

## 3. Multi-Profile Usage

- **Default profile:** Run `.\AegisBrowser\AegisBrowser.exe`
- **Named isolated profile:**
  ```powershell
  .\AegisBrowser\AegisBrowser.exe --profile=Personal
  .\AegisBrowser\AegisBrowser.exe --profile=Research
  ```
- **Profile Manager window:**
  ```powershell
  .\AegisBrowser\AegisBrowser.exe --profiles
  ```

Each profile acquires an exclusive `.profile.lock` lease under `%LOCALAPPDATA%\AegisBrowser\Profiles\profile-<name>` and stores its isolated WebView2 cookies, cache, IndexedDB, and service workers inside `profile-<name>\webview2-data`. Opening the first tab loads local offline diagnostics (`aegis:diagnostics`).

## 4. Intentional Release A Boundaries & Caveats

- **Downloads disabled by design:** File downloads are blocked (`DownloadStarting` canceled) in Release A while safe download quarantine/publication controls remain gated.
- **Protected-proxy profiles blocked (`NO_GO`):** Profiles configured to require a proxy are refused at startup by `ProxyRepository.EnsureRuntimeReady` until Release B OS-level WFP network containment is independently verified.
- **Documented WebView2 privacy caveats (`PRIVACY.md`):**
  - *Disable WebGL* blocks main-frame `<canvas>` WebGL1/WebGL2 contexts, while Dedicated Worker `OffscreenCanvas` WebGL contexts remain available in WebView2 Evergreen `158.0.4370.45`.
  - *Restrict non-proxied WebRTC UDP* passes Chromium's non-proxied UDP restriction flag, while local loopback (`127.0.0.1`) STUN packets remain observable; browser flags are not an OS firewall.
- **Upgrades & removal:** Close all Aegis Browser windows before replacing the extracted application folder. Deleting the extracted folder removes the application while leaving user profile data intact under `%LOCALAPPDATA%\AegisBrowser\Profiles`.
