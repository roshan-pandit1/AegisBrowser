# V4.3 experimental main-window parity

This is a synthetic-profile development path, selected explicitly with
`--engine=webview2-main --qualification-profile=<GUID>`. CefSharp remains the
default; the original `--engine=webview2` qualification shell remains
available. The experimental path rejects normal `--profile` selection and
does not authorize protected-proxy browsing. It accepts only two fixed
synthetic page addresses and its own generated loopback fixture actions.

| Feature | CefSharp main window | Experimental WebView2 main window | Evidence or remaining work |
| --- | --- | --- | --- |
| Initialization, tabs, title, address, loading | Existing path | Implemented through `IBrowserTab`; actual control remains a direct tab child | Native synthetic startup, approved/rejected address, two tabs and close observed. |
| Back, forward, reload, stop, home | Existing back/forward/reload/stop; diagnostics is the existing new-tab destination | Implemented; Home selects synthetic page one | Back, forward and Home observed; separate reload and stop checks remain NOT_RUN. |
| Keyboard | Existing CEF keyboard handler and form shortcuts | Form shortcuts and WinForms WebView2 accelerator forwarding | Toolbar Ctrl+F, zoom and F11 observed; Ctrl+L observed with WebView document focused in one run. A packaged run could not establish document focus and was INCONCLUSIVE. Other chords require native observations. |
| Find | No general main-window find control established here | Native WebView2 Find, bounded text and form controls | Start observed; actual match count, next/previous and cross-tab races remain NOT_RUN. |
| Zoom and fullscreen | Existing CEF letterbox/zoom behavior is separate; no equivalence claimed | Bounded zoom and manual F11 window fullscreen | Toolbar-focused zoom and F11 transitions observed; page-requested fullscreen and DPI coverage NOT_RUN. |
| Popups, downloads, external protocols | Existing `SafePopups` and `DenyDownloads` | Denied by qualification handlers | Intended denial; main-window endpoint/UI tests and complete iframe/worker coverage remain NOT_RUN. |
| Context menu | Existing CEF behavior | Default WebView2 context menu disabled for experimental main window | Configured in code; native verification NOT_RUN. |
| Privacy settings and profile policy | Existing CEF policy path, with its documented limits | Existing profile controls unavailable; synthetic-only profile | No claim of CEF privacy-policy parity. See [privacy/proxy matrix](webview2-v43-capabilities.md). |
| Proxy, credentials and protected profile | Existing guard blocks required-proxy startup | Unavailable; normal profile selector rejected | No WebView2 proxy transport or no-direct-fallback qualification. |
| Shutdown and failures | Existing native CEF close ownership unchanged | Existing WebView2 lifecycle/deferral close barrier; profile lease retained on incomplete close | Normal main-window close and exit of six observed child identities were observed. Held-deferral tests passed in qualification shell, not the main-window path. Crash, renderer failure, complete child-process quiescence and late callbacks remain NOT_RUN. |

An interface and CEF adapter exist, but the existing CEF main-window path has
not been migrated to the new adapter. This avoids changing its native lifetime
without the guarded CEF regression suite; cross-engine adapter parity is still
incomplete. The WebView2 SDK documents that navigation cancellation and the
current request filter do not establish network containment. A rejected address
in the UI is not independent proof that no network request occurred.
