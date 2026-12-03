# Privacy filtering and WebView2 runtime controls

Aegis Browser's privacy layer combines the `.NET 10` `AegisBrowser.Core` ABP network filter with Microsoft Edge WebView2 (`CoreWebView2.WebResourceRequested` across all resource source kinds, `PreferredTrackingPreventionLevel`, and per-profile Chromium startup flags). Standard profiles execute inside WebView2's sandboxed renderer (`Untrusted Mandatory Level` `S-1-16-0` inside a Win32 Job object) with per-profile storage isolated under `%LOCALAPPDATA%\AegisBrowser\Profiles\profile-<name>\webview2-data`.

Filtering does not alter TLS certificate validation, renderer sandboxing, same-origin web security, or user-consent permission rules, and **it is not an anonymity tool, anti-bot/anti-fraud evasion mechanism, or OS-level network firewall**.

## Network rule format

Import UTF-8 Adblock Plus / EasyPrivacy-style network lists. Supported syntax: plain URL patterns, `*`, separator `^`, start/end `|`, hostname anchor `||`, `@@` exceptions, `third-party` / `~third-party`, `domain=example.com|~excluded.example.com`, `match-case`, and positive/negative resource types (`script`, `image`, `stylesheet`, `font`, `media`, `xmlhttprequest`, `subdocument`, `ping`, `other`, `websocket`). WebSocket interception depends on WebView2 runtime support for `WebResourceRequested` on WebSocket upgrades and is not guaranteed for all traffic.

This is a network filtering subset, not full EasyList/uBlock/AdGuard compatibility. Cosmetic filters, scriptlets, regex literals, redirects, header/cookie/CSP rewrites, procedural rules and unknown options are rejected as whole rules and listed in the **Unsupported rules** tab. Lists never execute code, and an unsupported option on an `@@` rule never turns into an unrestricted allow rule. Limits: 8 million characters, 100,000 rules, 2,048 characters per rule, bounded non-backtracking regex matching (50 ms per pattern, 25 ms per-request scan budget).

First/third-party comparison uses registrable domains from `AegisBrowser.Core/public_suffix_list.dat` (snapshot fetched 2026-10-21 from the official `publicsuffix/list` repository under MPL 2.0), including PRIVATE suffixes, wildcards, exceptions, IDN normalization, and exact IP literals. Top-level navigations and the local `https://aegis-diagnostics.invalid/` page are never blocked by subresource rules.

## Privacy modes and precedence

- **Standard:** Enables the bundled starter tracking list (or imported list), user network rules, and domain rules, paired with WebView2 `Balanced` Tracking Prevention.
- **Strict:** Adds a default block for third-party subresources and sets WebView2 `Strict` Tracking Prevention. Unknown top-level document sites fail open (`Unknown document site: allowed`).
- **Custom:** Applies user rules and domain rules (with optional tracking-list inclusion) paired with WebView2 `Basic` Tracking Prevention unless third-party cookie blocking is explicitly enabled.

Decision order: internal diagnostics and top-level navigation -> temporary session pause -> per-site exception -> allowed domain -> ABP `@@` exception -> blocked domain -> ABP block rule -> Strict third-party block -> allow.

## Verified WebView2 runtime caveats (Release A)

Live Windows 11 x64 verification (`docs/security/evidence/release-a-vm-evidence-20261203.md` on WebView2 Evergreen `158.0.4370.45`) confirmed Strict cross-origin subresource blocking (`0` network hits), remote web-font blocking (`0` network hits), and viewport letterboxing (`ZoomFactorChanged` layout). Recipients must note **two verified browser-engine caveats**:

1. **WebGL Restriction Caveat (`WorkerOffscreenWebGLBlocked = False`):**
   Enabling **Disable WebGL** passes `--disable-3d-apis` at profile startup and blocks main-frame HTML `<canvas>` WebGL1 and WebGL2 context creation (`MainWebGLBlocked = True`). However, **Dedicated Worker `OffscreenCanvas` WebGL contexts remain available** (`WorkerOffscreenWebGLBlocked = False`) in Microsoft Edge WebView2 `158.0.4370.45`. Do not rely on this setting to block worker-thread WebGL access.
2. **WebRTC UDP & Loopback STUN Caveat (`LoopbackStunPackets = 3`):**
   Enabling **Restrict non-proxied WebRTC UDP** passes `--force-webrtc-ip-handling-policy=disable_non_proxied_udp` at profile startup, which requests Chromium not to send non-proxied public UDP candidates. However, **loopback (`127.0.0.1`) STUN UDP packets remain observable** (`3` loopback packets recorded during verification), and browser command-line flags do **not** provide OS-level network or DNS containment. Profiles configured to require a protected proxy remain strictly blocked (`ProxyRepository.EnsureRuntimeReady`) in Release A.

## Using the Privacy window & persistence

Open **Privacy** on the toolbar to switch modes, manage blocked/allowed domains and site exceptions, import or reset filter lists, inspect the last 500 in-memory origin-only request decisions, or pause filtering for the current session.

Startup surface toggles (**Block third-party cookies**, **Restrict non-proxied WebRTC UDP**, **Letterbox web content**, **Disable WebGL**, and **Disable remote fonts**) are saved to `%LOCALAPPDATA%\AegisBrowser\Profiles\profile-<name>\privacy.json` via atomic temp-file replacement and take effect after restarting the profile. If `privacy.json` is unreadable or malformed, Aegis Browser preserves the file, displays an actionable warning, and refuses to open tabs until the file is repaired or renamed.

## Permissions, popups, and downloads in Release A

- **Origin permissions:** Only HTTPS (or loopback) **same-origin** requests for `Camera`, `Microphone`, `Geolocation`, `Notifications`, and `ClipboardRead` prompt for consent (`SavesInProfile = false`). Cross-origin subframes—even when `<iframe allow="...">` permission delegation is present—are denied (`Handled = true`, `CoreWebView2PermissionState.Deny`). All other permission kinds (including screen capture) are denied.
- **Popups:** Unsolicited popups are blocked. User-initiated HTTP(S) / `about:blank` popups (such as OAuth sign-in flows) open in a constrained `WebView2PopupWindow` that enforces the profile's request filter and subframe permission rules.
- **Downloads:** File downloads remain disabled by design in Release A (`CoreWebView2.DownloadStarting` sets `Cancel = true` and `Handled = true`).
