# AegisBrowser Release A — Disposable Windows 11 VM Evidence Report

- **Generated (UTC):** 2026-12-03T15:04:17.3959286Z
- **Host / OS:** Microsoft Windows 11 Pro (10.0.26300, Build 26300)
- **WebView2 Evergreen Runtime:** `158.0.4370.45` (`158.0.4370.45`)
- **AegisBrowser.exe SHA-256:** `D52B45909EF67BD443922287DF3A12B4642064A4E562BB61D28230CBA7B9CAB0`
- **AegisBrowser.dll SHA-256:** `DFD412D1CCF7104F620582AC30285647F1BA931B2FA34D430AB6675DABDD1D69`
- **AegisBrowser.Core.dll SHA-256:** `B0A91822266DC401508C2298E8D378371948281DDD12C51BE1AEA28EC8056584`

## Summary Matrix

| Gate | Status | Key Observation |
| --- | --- | --- |
| A. Renderer Sandbox & Engine (`A-SANDBOX-01`, `A-ENGINE-01`) | **PASS** | Renderers=1, AllSandboxedInJob=True, Orphans=0 |
| B. Privacy Surface Controls | **PASS** | MainWebGLBlocked=True, WorkerOffscreenWebGLBlocked=False, FontHits=0, Strict3PHits=0, LoopbackStunPackets=3 |
| C. Service-Worker Storage & OAuth Popup / Permissions | **PASS** | NormalSW=True, InPrivateSWClean=True, OAuthPostMessage=True, CrossOriginPermDenied=True |
| D. Cold Start, Download Denial & Clean Shutdown | **PASS** | DownloadPrevented=True, LeaseReleased=True, Orphans=0 |

Full machine-readable details written to: `C:\Users\rosha\AegisBrowser\artifacts\release-a-final-evidence\release-a-vm-evidence.json`