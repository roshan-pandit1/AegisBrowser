# WebView2 V4.1 development candidate

**Development-only; runtime NOT RUN; production NO GO.** The actual AegisBrowser
executable contains both the existing CefSharp application and a separate,
limited WebView2 qualification shell. CefSharp remains the default. No browser
was launched during this build.

## Integration and scope

`Program` selects the shell before the existing profile startup path. The
existing `MainForm`, `BrowserView`, CEF handlers, profile loading, proxy checks
and CefSharp shutdown remain the default implementation; they directly depend
on CefSharp types. The new qualification shell uses the WebView2 control in the
same application, without copying the full CEF UI. It supports synthetic pages,
tabs, navigation history, reload, stop, title, loading/error status and bounded
sanitized lifecycle observations. Existing profile selection and associated
privacy/filtering features are not available in this shell.

In a separately authorized disposable environment only, use an installed
compatible WebView2 Runtime and the .NET 10 Windows Desktop runtime, then run:

```
AegisBrowser.exe --engine=webview2 --qualification-profile=11111111-1111-1111-1111-111111111111
```

Use a fresh synthetic GUID for each qualification profile. Existing
`--profile` arguments cannot be combined with this selection; protected-proxy
profiles therefore cannot enter it. There is no silent fallback to CEF. The
qualification root is `%LOCALAPPDATA%\AegisBrowser-WebView2-Qualification`;
each GUID maps to a distinct user-data folder with an exclusive profile lease.
The qualification path refuses `WEBVIEW2_` environment overrides, which can
otherwise alter runtime behavior or user-data selection. Other runtime or
machine-level overrides still require investigation on the qualification host.
Ancestor and reparse checks and lexical collision checks are non-atomic and do
not establish race-resistant filesystem containment.

The only top-level allowed URLs are the two hardcoded
`https://aegis-qualification.invalid/one` and `/two` synthetic pages. The host
handles resource requests with in-memory responses; downloads, permissions,
new windows, external schemes and other navigation are denied. The application
handlers are not an OS network boundary, and WebView2 native activity may still
access networking. Do not use personal data, arbitrary browsing, or a required
proxy profile. A controlled isolated environment is required for live tests.

Each tab owns an STA control, lifecycle coordinator and bounded journal.
Initialization and resource deferrals are tracked until completion, not until
cancellation or timeout. Shutdown blocks new work, drains with an explicit
timeout, and disposes controls sequentially; a timeout keeps the window and
profile lease alive for retry. A failed deferral completion retains tracked work.
Observed navigation events do not authenticate dispatch ownership or establish
native quiescence. WebView2 control disposal is the supported managed/native
lifetime boundary used here; process exit, native quiescence and partial failure
behavior have not been verified by runtime evidence.

## Offline results and outstanding gates

- WebView2 SDK `1.0.4370.26` package SHA-256:
  `1C0DACAC84B70109B3FD42F90C53A0BA942ABC3A87590D7A4E0CCD86E4A06CF4`.
  Package signature chain, timestamp and revocation freshness are not independently qualified.
- Release application build: zero warnings, zero errors. The SDK's unused WPF
  reference is removed for this WinForms-only application.
- UI-free checks: transferred 337, prior primitives 41, V4.1 selection/lifecycle
  and compiled metadata checks 44. Metadata inspection does not execute the app.
- Native initialization, content handling, security controls, storage isolation,
  close races and error recovery remain NOT RUN and require separate authorization.
- WebView2 Runtime discovery, runtime identity and patch level, native network
  behavior, sandbox, downloads, permission handling, installer, supply-chain
  chain verification and full regression/security acceptance remain unqualified.

The existing core runner retains its guard. It permits only fixed Profile A
governance self-tests after inventory validation; Profile B core tests need a
disposable isolated Windows environment and a trusted human authorization
verifier that is currently not configured. `dotnet run --project AegisBrowser.Tests
-c Release --no-restore -- --governance-dry-run B core-suite` is inspection only.
`--governance-run B core-suite` is refused by the current guard; separate
approval alone cannot enable it until that verifier and per-operation
classification are implemented and reviewed. Do not bypass the guard.

For native runtime qualification, use the separate-authorization and isolation
procedure in [the V4.0 security record](webview2-v4-integration-status.md).

## Candidate identity

`artifacts/AegisBrowser-WebView2-V41-dev-candidate-20261129-r2.zip` is the
verified archive, 207,737,169 bytes, SHA-256
`FF32E4AD5AA6F5FA1838BA1C76211A25063C47095DDE61296E0CB7FF57A70FD9`.
Its artifact manifest SHA-256 is
`C73A846B838D32686776D2A0254E46A2D242850D9A42AF41D2112A372C737715`;
all 273 inventoried archive members and the manifest were read and hashed.
The packaged x64 loader and both WebView2 managed assemblies were separately
compared with the verified SDK package and matched. Metadata inspection of the
published app found the host, shell and both WebView2 assembly references.
Earlier archive attempts remain in `artifacts` because cleanup was not
authorized; they are not the verified candidate.

The 44 V4.1 checks cover pure selection, policy and lifecycle scenarios and
compiled metadata. They do not invoke the WebView2 event handlers, prove policy
enforcement, or exercise the real control's initialization and shutdown. The
candidate's copied README predates this identity section; the manifest and ZIP
hash above bind the packaged bytes.
