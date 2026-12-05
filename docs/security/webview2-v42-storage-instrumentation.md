# V4.2 synthetic storage instrumentation

This is source and offline-test evidence only. No live browser has been run in
this phase. Storage separation is not an OS isolation or containment result.
The legacy V4.1 candidate and V4.2 handoff archives are unchanged.

The qualification shell accepts a separate explicit storage opt-in:

```text
AegisBrowser.exe --engine=webview2 --qualification-profile=<GUID> --storage-qualification=true
```

For a separately authorized InPrivate observation, add
`--storage-inprivate=true`. The host requests the WebView2 InPrivate controller
option and does not intentionally fall back if it is unsupported. The SDK's
local documentation states that the profile is still created or opened on
disk with this option. The code makes no claim of secure deletion, process
quiescence or ephemeral persistence behavior; these need runtime evidence.
Use a fresh synthetic GUID and never use an existing personal profile.

Without the explicit storage mode, the default CSP remains
`default-src 'none'; navigate-to 'self'` and the storage controls are disabled.
In storage mode, the response policy permits connections to two exact synthetic
HttpOnly endpoints and the fixed worker script. Everything else remains denied
by the qualification response handler. These application callbacks are not an
operating-system networking boundary. Service worker interception by the
actual runtime, native background traffic and compatibility with older runtimes
remain unverified.

The packaged probe tests script-visible cookies, HttpOnly cookies, localStorage,
sessionStorage, IndexedDB, Cache Storage and service workers. Each write has a
same-mechanism positive readback. Cross-profile tests must also use distinct
markers in both directions and require positive controls in both profiles.
The HttpOnly response sets only a synthetic marker; its read endpoint returns
only existence and match booleans. A separate synthetic sentinel cookie is
required in the intercepted request: missing header visibility is an error,
never proof that an HttpOnly cookie is absent. Script visibility of the
HttpOnly name is treated as an error. Browser handling of Set-Cookie on custom
responses must be established by real execution.

The fixed service worker has no imports or network calls and keeps its marker
in a worker-owned Cache Storage entry. A positive service-worker observation
therefore combines worker registration/message dispatch and Cache Storage; it
is not an independent storage primitive. Missing API support is reported as
UNSUPPORTED; failed registration, CSP or runtime interception is an error,
not a successful isolation result. Pending asynchronous probe work remains
tracked after a timeout until it actually completes, and can cause an explicit
incomplete shutdown.

Persistent reopening, restart persistence, cross-profile separation and
InPrivate reopening are supported as test workflows using separate, caller-held
synthetic GUID markers and profiles. None has been newly executed or passed in
this phase. Positive controls must pass before absence of another profile's
marker can be interpreted. SessionStorage requires distinct tab/session cases;
its lifecycle is not equivalent to persistent stores. Runtime profile cleanup
is not implemented, and no existing profile data should be deleted.

Offline commands run with process-scoped .NET telemetry, certificate-generation
and global-tool-path controls:

```text
dotnet run --project tests/webview2-v42-storage-helper/WebView2StorageHelperTests.csproj -c Release --no-restore
node tests/webview2-v42/storage-probe.test.cjs
node --check scripts/webview2-v42/storage-probe.js
```

The 29 C# checks cover strict resource paths, header parsing, sentinel handling,
CSP constraints and result parsing. The Node test uses in-memory mock storage;
it is not evidence about WebView2, cookies, service workers or persistence.
