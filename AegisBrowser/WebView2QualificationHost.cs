using System.Text;
using AegisBrowser.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AegisBrowser;

// Used by the actual application qualification shell. All WebView2 calls,
// callbacks, and control disposal are confined to the creating WinForms STA.
internal sealed class WebView2QualificationHost
{
    private readonly int owner = Environment.CurrentManagedThreadId;
    private readonly string folder;
    private readonly WebView2Lifecycle lifecycle = new();
    private readonly WebView2Diagnostics journal;
    private readonly int? hostId;
    private readonly bool mainShell;
    private readonly bool storageQualification;
    private readonly bool storageInPrivate;
    private readonly bool injectInitializationFailure;
    private bool injectedInitializationFailureObserved;
    private WebView2ScenarioBarrier? scenarioBarrier;
    private readonly TaskCompletionSource drainStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource drainTimedOut = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // Optional loopback-only development probe. Browser arguments and this
    // application gate are not a network-containment boundary.
    private readonly string? proxyFixtureArguments;
    private readonly string? proxyFixtureTarget;
    private readonly Func<bool>? proxyFixtureActive;
    private bool proxyFixturePending;
    private readonly TaskCompletionSource<uint> browserProcessExited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private uint browserProcessId;
    private CoreWebView2Environment? observedEnvironment;
    internal Task<uint> BrowserProcessExit => browserProcessExited.Task;
    private readonly WebView2 control = new() { Dock = DockStyle.Fill };
    private CoreWebView2? core;
    private bool findSupported;
    private bool findStarted;
    private bool findStarting;
    private ulong navigationGeneration;
    private ulong? currentNavigationId;
    private string? committedSource;
    private string displayedAddress = string.Empty;
    private StorageRequest? storageRequest;
    private bool holdNextResource;
    private TaskCompletionSource? heldResource;
    private WebView2LoopbackFixture? loopback;
    private string? loopbackTarget;
    private bool loopbackPending;
    private ulong? loopbackNavigationId;
    private string httpLoopbackResult = "not_run", httpsLoopbackResult = "not_run";
    private string httpsWebError = "none";
    private int httpsWebErrorCode = -1, httpsHttpStatus = -1;
    private bool? httpsNavigationSucceeded;
    private DateTimeOffset? httpsNavigationStartedUtc, httpsNavigationCompletedUtc;
    private WebView2LoopbackFixture.Observation? httpLoopbackBaseline, httpsLoopbackBaseline;
    internal enum StorageProbeStatus { Completed, Refused, TimedOut, NavigationChanged, Closing, ScriptFailed }
    internal sealed record StorageProbeOutcome(StorageProbeStatus Status, WebView2StorageProbe.Report? Report = null);
    private sealed class StorageRequest(Guid requestId, string source, ulong generation, Guid marker,
        WebView2StorageProbe.Operation operation, IDisposable work)
    {
        internal Guid RequestId { get; } = requestId;
        internal string Source { get; } = source;
        internal ulong Generation { get; } = generation;
        internal Guid Marker { get; } = marker;
        internal WebView2StorageProbe.Operation Operation { get; } = operation;
        internal IDisposable Work { get; } = work;
        internal TaskCompletionSource<StorageProbeOutcome> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal WebView2StorageProbe.Report? Report;
        internal bool ScriptReturned;
    }
    internal event Action? Changed;
    internal event Func<Keys, bool>? AcceleratorRequested;
    internal string Status { get; private set; } = "Initializing";
    internal string Title { get; private set; } = "Qualification";
    internal bool Loading { get; private set; }
    internal string CommittedAddress { get { AssertOwner(); return displayedAddress; } }
    internal bool CanNavigate { get { AssertOwner(); return Ready && (proxyFixtureActive?.Invoke() ?? true) && storageRequest is null && !loopbackPending; } }
    internal string LoopbackSummary
    {
        get
        {
            AssertOwner();
            var current = loopback?.Snapshot();
            return $"HTTP={httpLoopbackResult},http_requests={(current?.HttpRequests ?? 0) - (httpLoopbackBaseline?.HttpRequests ?? 0)},http_unexpected={(current?.HttpUnexpectedRequests ?? 0) - (httpLoopbackBaseline?.HttpUnexpectedRequests ?? 0)}; " +
                $"HTTPS={httpsLoopbackResult},https_accepts={(current?.HttpsAccepted ?? 0) - (httpsLoopbackBaseline?.HttpsAccepted ?? 0)},tls_completed={(current?.TlsHandshakesCompleted ?? 0) - (httpsLoopbackBaseline?.TlsHandshakesCompleted ?? 0)},tls_failed={(current?.TlsHandshakesFailed ?? 0) - (httpsLoopbackBaseline?.TlsHandshakesFailed ?? 0)},https_requests={(current?.HttpsRequests ?? 0) - (httpsLoopbackBaseline?.HttpsRequests ?? 0)},https_unexpected={(current?.HttpsUnexpectedRequests ?? 0) - (httpsLoopbackBaseline?.HttpsUnexpectedRequests ?? 0)}" +
                $",https_error={httpsWebError},https_error_code={httpsWebErrorCode},https_nav_success={(httpsNavigationSucceeded is bool success ? success.ToString().ToLowerInvariant() : "unknown")},https_http_status={httpsHttpStatus},https_nav_started_utc={(httpsNavigationStartedUtc is DateTimeOffset started ? started.ToString("O") : "none")},https_nav_completed_utc={(httpsNavigationCompletedUtc is DateTimeOffset completed ? completed.ToString("O") : "none")}";
        }
    }
    internal Control View => control;
    internal WebView2Diagnostics.Record[] Diagnostics => journal.Snapshot();
    internal bool CanBack { get { AssertOwner(); return Ready && core!.CanGoBack; } }
    internal bool CanForward { get { AssertOwner(); return Ready && core!.CanGoForward; } }
    internal bool SupportsZoom { get { AssertOwner(); return Ready; } }
    internal bool SupportsFind { get { AssertOwner(); return Ready && findSupported; } }
    internal double? ZoomFactor
    {
        get
        {
            AssertOwner();
            if (!Ready) return null;
            try { return control.ZoomFactor; }
            catch (Exception) { return null; }
        }
    }
    private bool Ready => lifecycle.State == WebView2Lifecycle.Phase.Ready && core is not null;
    internal bool IsReady { get { AssertOwner(); return Ready; } }
    internal bool InjectedInitializationFailureObserved { get { AssertOwner(); return injectedInitializationFailureObserved; } }

    internal WebView2QualificationHost(string folder, WebView2Diagnostics? sharedJournal = null, int? hostId = null, bool mainShell = false,
        string? proxyFixtureArguments = null, string? proxyFixtureTarget = null, Func<bool>? proxyFixtureActive = null,
        bool storageQualification = false, bool injectInitializationFailure = false, bool storageInPrivate = false)
    {
        AssertOwner();
        if (hostId is <= 0) throw new ArgumentOutOfRangeException(nameof(hostId));
        this.folder = folder;
        this.mainShell = mainShell;
        this.storageQualification = storageQualification;
        this.storageInPrivate = storageInPrivate;
        this.injectInitializationFailure = injectInitializationFailure;
        this.proxyFixtureArguments = proxyFixtureArguments;
        this.proxyFixtureTarget = proxyFixtureTarget;
        this.proxyFixtureActive = proxyFixtureActive;
        journal = sharedJournal ?? new WebView2Diagnostics();
        this.hostId = hostId;
        Observe(WebView2Diagnostics.Event.ControlCreated);
    }
    // Counts describe application-tracked work only; they do not prove that
    // native browser processes or network activity have stopped.
    private void Observe(WebView2Diagnostics.Event kind, int? errorCode = null) =>
        journal.Add(kind, errorCode, owner, lifecycle.Counts, hostId);
    private void AssertOwner()
    {
        if (Environment.CurrentManagedThreadId != owner || Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException("WebView2 must be accessed on its owning STA.");
    }

    private IDisposable? BeginTrackedOperation()
    {
        AssertOwner();
        var lease = lifecycle.TryBeginWork(WebView2Lifecycle.WorkKind.ApplicationOperation);
        if (lease is null) return null;
        Observe(WebView2Diagnostics.Event.OperationAcquired);
        return new TrackedOperation(this, lease);
    }

    private sealed class TrackedOperation(WebView2QualificationHost host, IDisposable lease) : IDisposable
    {
        private IDisposable? current = lease;
        public void Dispose()
        {
            host.AssertOwner();
            var owned = Interlocked.Exchange(ref current, null);
            if (owned is null) return;
            owned.Dispose();
            host.Observe(WebView2Diagnostics.Event.OperationReleased);
        }
    }

    internal async Task InitializeAsync()
    {
        AssertOwner();
        if (!lifecycle.BeginInitialization()) return;
        Observe(WebView2Diagnostics.Event.OperationAcquired);
        Observe(WebView2Diagnostics.Event.Initializing);
        var success = false;
        try
        {
            var options = proxyFixtureArguments is null ? null : new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = proxyFixtureArguments };
            var environment = await CoreWebView2Environment.CreateAsync(null, folder, options);
            if (mainShell || proxyFixtureArguments is not null)
            {
                observedEnvironment = environment;
                environment.BrowserProcessExited += (_, args) =>
                {
                    if (browserProcessId != 0 && args.BrowserProcessId == browserProcessId &&
                        browserProcessExited.TrySetResult(args.BrowserProcessId))
                        Observe(WebView2Diagnostics.Event.BrowserProcessExitObserved);
                };
            }
            AssertOwner();
            if (lifecycle.State != WebView2Lifecycle.Phase.Initializing) return;
            if (injectInitializationFailure)
            {
                // Inject only after environment creation has returned, before
                // creating the controller. This is not a native failure claim.
                injectedInitializationFailureObserved = true;
                Observe(WebView2Diagnostics.Event.InjectedInitializationFailure);
                throw new InvalidOperationException("Injected qualification initialization failure.");
            }
            if (storageInPrivate)
            {
                var controllerOptions = environment.CreateCoreWebView2ControllerOptions();
                controllerOptions.IsInPrivateModeEnabled = true;
                await control.EnsureCoreWebView2Async(environment, controllerOptions);
            }
            else await control.EnsureCoreWebView2Async(environment);
            AssertOwner();
            if (lifecycle.State != WebView2Lifecycle.Phase.Initializing) return;
            core = control.CoreWebView2;
            // The controller option is only a request. If the installed
            // runtime cannot confirm the resulting mode, fail closed.
            if (storageInPrivate && !core.Profile.IsInPrivateModeEnabled)
                throw new InvalidOperationException("The requested InPrivate profile was not established.");
            browserProcessId = core.BrowserProcessId;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            // The installed runtime can be older than the SDK. Missing native
            // find interfaces make only this optional feature unavailable.
            try { _ = core.Find; _ = core.Environment.CreateFindOptions(); findSupported = true; }
            catch (Exception) { findSupported = false; }
            if (mainShell) core.Settings.AreDefaultContextMenusEnabled = false;
            if (mainShell)
            {
                // WinForms WebView2 forwards accelerator keys through KeyDown.
                // The consumer only posts work; it does not call back into the
                // browser synchronously while the input callback is active.
                control.KeyDown += (_, e) =>
                {
                    if (AcceleratorRequested?.Invoke(e.KeyData) == true) { e.Handled = true; e.SuppressKeyPress = true; }
                };
            }
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            if (storageQualification)
            {
                // The two-argument filter intercepts only document-context requests and misses
                // Chromium's service-worker script loader. Scope the ServiceWorker source-kind
                // filter strictly to the fixed synthetic worker script URL on storage hosts.
                try
                {
                    core.AddWebResourceRequestedFilter(
                        WebView2StorageResources.WorkerUrl,
                        CoreWebView2WebResourceContext.All,
                        CoreWebView2WebResourceRequestSourceKinds.Document | CoreWebView2WebResourceRequestSourceKinds.ServiceWorker);
                }
                catch (Exception) { }
            }
            core.WebResourceRequested += ResourceRequested;
            core.NavigationStarting += (_, e) =>
            {
                if (proxyFixtureActive is not null && !proxyFixtureActive()) { e.Cancel = true; return; }
                // Preserve correlation while a synthetic storage operation is
                // in flight. A canceled navigation does not itself prove the
                // operation has finished or permit releasing its work lease.
                if (storageRequest is not null)
                {
                    e.Cancel = true;
                    Status = "Wait for the synthetic storage probe before navigating.";
                    Changed?.Invoke();
                    return;
                }
                if (loopbackPending && e.Uri != loopbackTarget)
                {
                    e.Cancel = true;
                    return;
                }
                findStarted = false;
                if (loopbackPending)
                {
                    if (loopbackNavigationId is ulong existing && existing != e.NavigationId)
                    { e.Cancel = true; return; }
                    loopbackNavigationId = e.NavigationId;
                    if (loopback is not null && loopbackTarget == loopback.HttpsUri.AbsoluteUri && httpsNavigationStartedUtc is null)
                        httpsNavigationStartedUtc = DateTimeOffset.UtcNow;
                }
                navigationGeneration++;
                currentNavigationId = e.NavigationId;
                committedSource = null;
                lifecycle.NavigationObservedStarting();
                Observe(WebView2Diagnostics.Event.NavigationStartingObserved);
                if (lifecycle.State != WebView2Lifecycle.Phase.Ready ||
                    (!WebView2QualificationPolicy.IsAllowedNavigation(e.Uri) && !(loopbackPending && e.Uri == loopbackTarget) &&
                     !(proxyFixturePending && e.Uri == proxyFixtureTarget)))
                    e.Cancel = true;
                else { Loading = true; Status = "Loading synthetic content"; Changed?.Invoke(); }
            };
            core.NavigationCompleted += (_, e) =>
            {
                lifecycle.NavigationObservedCompleted();
                Observe(WebView2Diagnostics.Event.NavigationCompletedObserved);
                var proxyFixtureCompleted = proxyFixturePending && currentNavigationId == e.NavigationId;
                if (proxyFixtureCompleted) proxyFixturePending = false;
                if (!Ready) return;
                if (currentNavigationId != e.NavigationId) return;
                if (e.IsSuccess && (WebView2QualificationPolicy.IsAllowedNavigation(core.Source) ||
                    (loopback is not null && loopbackPending && loopbackNavigationId == e.NavigationId &&
                     core.Source == loopbackTarget &&
                     (core.Source == loopback.HttpUri.AbsoluteUri || core.Source == loopback.HttpsUri.AbsoluteUri))))
                    displayedAddress = core.Source;
                if (loopbackPending && loopbackTarget is not null && loopbackNavigationId == e.NavigationId)
                {
                    if (loopback is not null && loopbackTarget == loopback.HttpUri.AbsoluteUri)
                        httpLoopbackResult = e.IsSuccess && e.HttpStatusCode == 200 ? "success" : "failed";
                    else if (loopback is not null && loopbackTarget == loopback.HttpsUri.AbsoluteUri)
                    {
                        httpsNavigationCompletedUtc = DateTimeOffset.UtcNow;
                        httpsNavigationSucceeded = e.IsSuccess;
                        httpsHttpStatus = e.HttpStatusCode;
                        httpsWebError = e.WebErrorStatus.ToString();
                        httpsWebErrorCode = (int)e.WebErrorStatus;
                        httpsLoopbackResult = !e.IsSuccess && e.WebErrorStatus == CoreWebView2WebErrorStatus.CertificateIsInvalid ? "certificate_invalid" : "failed";
                    }
                    loopbackPending = false;
                }
                if (currentNavigationId == e.NavigationId && e.IsSuccess && WebView2QualificationPolicy.IsAllowedNavigation(core.Source))
                    committedSource = core.Source;
                Loading = false;
                Status = proxyFixtureCompleted
                    ? (e.IsSuccess ? $"Proxy fixture HTTP status: {e.HttpStatusCode}" : "Proxy fixture navigation failed: " + e.WebErrorStatus)
                    : (e.IsSuccess ? "Ready" : "Navigation failed: " + e.WebErrorStatus);
                Changed?.Invoke();
            };
            core.DocumentTitleChanged += (_, _) =>
            {
                if (!Ready) return;
                var value = core.DocumentTitle;
                Title = value.Length > 80 ? value[..80] : value;
                Changed?.Invoke();
            };
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
            core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
            core.ProcessFailed += (_, _) => FailClosed(new InvalidOperationException("WebView2 process failed."));
            core.FrameNavigationStarting += (_, e) => { if (!WebView2QualificationPolicy.IsAllowedNavigation(e.Uri)) e.Cancel = true; };
            core.WebMessageReceived += StorageMessageReceived;
            success = true;
        }
        catch (Exception ex)
        {
            Observe(WebView2Diagnostics.Event.InitializationFailed, ex.HResult);
            Status = "WebView2 initialization failed. Check the installed runtime and qualification profile.";
        }
        finally
        {
            if (lifecycle.FinishInitialization(success)) Observe(WebView2Diagnostics.Event.OperationReleased);
            if (success && Ready) { Status = "Ready"; Observe(WebView2Diagnostics.Event.Ready); }
            Changed?.Invoke();
        }
        if (success && Ready) Navigate(WebView2QualificationPolicy.First);
    }

    private async void ResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        AssertOwner();
        var work = lifecycle.TryBeginWork(WebView2Lifecycle.WorkKind.ResourceDeferral);
        if (work is null)
        {
            try { e.Response = MakeResponse(null, false); }
            catch (Exception ex) { FailClosed(ex); }
            return;
        }
        Observe(WebView2Diagnostics.Event.DeferralTrackingStarted);
        CoreWebView2Deferral? deferral = null;
        try
        {
            deferral = e.GetDeferral();
            Observe(WebView2Diagnostics.Event.DeferralAcquired);
            if (holdNextResource)
            {
                holdNextResource = false;
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                heldResource = release;
                Observe(WebView2Diagnostics.Event.ResourceHeld);
                try
                {
                    Status = "Synthetic resource held; release to continue.";
                    Changed?.Invoke();
                    await release.Task;
                    AssertOwner();
                }
                finally { if (ReferenceEquals(heldResource, release)) heldResource = null; }
                Observe(WebView2Diagnostics.Event.ResourceResumed);
            }
            await Task.Yield();
            AssertOwner();
            // Only a document GET for the exact fixture-generated loopback URI
            // is allowed to reach the listener. Everything else retains the
            // qualification shell's synthetic/deny response.
            if (storageQualification && Ready && WebView2StorageResources.TryRespondWorkerScript(e.Request.Uri, e.Request.Method, out var workerScript) && workerScript is not null)
            {
                e.Response = core!.Environment.CreateWebResourceResponse(new MemoryStream(workerScript.Body), workerScript.StatusCode,
                    "OK", "Content-Type: " + workerScript.ContentType + "\r\nCache-Control: no-store\r\n" + workerScript.Headers);
            }
            else if (storageQualification && Ready && storageRequest is { } storage && WebView2StorageResources.IsResourceUrl(e.Request.Uri) &&
                WebView2StorageResources.TryRespond(e.Request.Uri, e.Request.Method, storage.Operation, storage.Marker,
                    e.Request.Uri == WebView2StorageResources.ReadUrl ? GetCookieHeader(e) : null, out var synthetic) && synthetic is not null)
            {
                e.Response = core!.Environment.CreateWebResourceResponse(new MemoryStream(synthetic.Body), synthetic.StatusCode,
                    synthetic.StatusCode switch { 200 => "OK", 503 => "Service Unavailable", _ => "Bad Request" }, "Content-Type: " + synthetic.ContentType +
                    "\r\nCache-Control: no-store\r\n" + synthetic.Headers);
            }
            else if (!(lifecycle.State == WebView2Lifecycle.Phase.Ready && (proxyFixtureActive?.Invoke() ?? true) &&
                  ((proxyFixturePending && e.Request.Uri == proxyFixtureTarget) || (loopbackPending &&
                  loopback is not null && e.Request.Uri == loopbackTarget &&
                  (loopbackTarget == loopback.HttpUri.AbsoluteUri || loopbackTarget == loopback.HttpsUri.AbsoluteUri))) &&
                  e.Request.Method == "GET" && e.ResourceContext == CoreWebView2WebResourceContext.Document))
                e.Response = MakeResponse(e.Request.Uri, lifecycle.State == WebView2Lifecycle.Phase.Ready);
        }
        catch (Exception ex)
        {
            Observe(deferral is null ? WebView2Diagnostics.Event.DeferralAcquireFailed
                : WebView2Diagnostics.Event.DeferralResponseFailed, ex.HResult);
            try { e.Response = MakeResponse(null, false); }
            catch { FailClosed(ex); }
        }
        finally
        {
            // A failed native Complete is an incomplete shutdown, not proof
            // that the deferral ended. Retain its tracked work in that case.
            var completed = deferral is null;
            try
            {
                if (deferral is not null)
                {
                    deferral.Complete(); completed = true;
                    Observe(WebView2Diagnostics.Event.DeferralCompleted);
                }
            }
            catch (Exception ex) { Observe(WebView2Diagnostics.Event.DeferralCompletionFailed, ex.HResult); FailClosed(ex); }
            if (completed) { work.Dispose(); Observe(WebView2Diagnostics.Event.DeferralTrackingReleased); }
        }
    }

    private static string? GetCookieHeader(CoreWebView2WebResourceRequestedEventArgs e)
    {
        try { return e.Request.Headers.GetHeader("Cookie"); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException) { return null; }
    }

    private void FailClosed(Exception ex)
    {
        lifecycle.BeginClose();
        Observe(WebView2Diagnostics.Event.InitializationFailed, ex.HResult);
        Status = "Qualification request failed; browser is closing. Shutdown may be incomplete.";
        try { core?.Stop(); } catch { }
        Changed?.Invoke();
    }

    private CoreWebView2WebResourceResponse MakeResponse(string? uri, bool allow)
    {
        AssertOwner();
        bool permitted = allow && WebView2QualificationPolicy.IsAllowedNavigation(uri);
        var html = permitted
            ? (uri == WebView2QualificationPolicy.First
                ? "<!doctype html><title>Qualification one</title><h1>Synthetic page one</h1><a href='/two'>Page two</a>"
                : "<!doctype html><title>Qualification two</title><h1>Synthetic page two</h1><a href='/one'>Page one</a>")
            : "Blocked";
        var csp = storageQualification && permitted ? WebView2StorageResources.StorageCsp : "default-src 'none'; navigate-to 'self'";
        return core!.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(html)), permitted ? 200 : 403,
            permitted ? "OK" : "Forbidden", "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nContent-Security-Policy: " + csp + "\r\n");
    }

    private void Dispatch(Action<CoreWebView2> action)
    {
        AssertOwner();
        var work = BeginTrackedOperation();
        if (work is null) return;
        try { if (core is not null && (proxyFixtureActive?.Invoke() ?? true)) action(core); }
        catch (Exception ex) { Status = "Browser operation failed."; Observe(WebView2Diagnostics.Event.InitializationFailed, ex.HResult); Changed?.Invoke(); }
        finally { work.Dispose(); }
    }
    internal void Navigate(string uri) { AssertOwner(); if (!WebView2QualificationPolicy.IsAllowedNavigation(uri)) { Status = "Only synthetic qualification pages are supported."; Changed?.Invoke(); return; } Dispatch(c => c.Navigate(uri)); }
    internal void Back() => Dispatch(c => { if (c.CanGoBack) c.GoBack(); });
    internal void Forward() => Dispatch(c => { if (c.CanGoForward) c.GoForward(); });
    internal void Reload() => Dispatch(c => c.Reload());
    internal void Stop() => Dispatch(c => c.Stop());

    // A real application-owned async operation held by an explicit qualification
    // barrier. Only an explicit release completes it; close/timeout never does.
    internal bool AcquireScenarioBarrier()
    {
        AssertOwner();
        if (!Ready || scenarioBarrier is not null) return false;
        var lease = BeginTrackedOperation();
        if (lease is null) return false;
        var release = new WebView2ScenarioBarrier();
        scenarioBarrier = release;
        Observe(WebView2Diagnostics.Event.ScenarioBarrierAcquired);
        _ = CompleteScenarioBarrierAsync(release, lease);
        return true;
    }
    private async Task CompleteScenarioBarrierAsync(WebView2ScenarioBarrier release, IDisposable lease)
    {
        await release.Completion;
        AssertOwner();
        if (ReferenceEquals(scenarioBarrier, release)) scenarioBarrier = null;
        lease.Dispose();
        Observe(WebView2Diagnostics.Event.ScenarioBarrierReleased);
    }
    internal bool ReleaseScenarioBarrier()
    {
        AssertOwner();
        if (scenarioBarrier is not { } release || !release.TryRelease()) return false;
        Observe(WebView2Diagnostics.Event.ScenarioBarrierReleaseRequested);
        return true;
    }
    internal Task ScenarioDrainStarted => drainStarted.Task;
    internal Task ScenarioDrainTimedOut => drainTimedOut.Task;
    internal bool ScenarioBarrierPending { get { AssertOwner(); return scenarioBarrier is not null; } }
    internal WebView2Lifecycle.Phase LifecyclePhase { get { AssertOwner(); return lifecycle.State; } }
    internal (int Operations, int Deferrals, int ObservedNavigations) ScenarioCounts { get { AssertOwner(); return lifecycle.Counts; } }
    internal bool ScenarioNavigationSettled { get { AssertOwner(); return Ready && committedSource is not null && !Loading; } }

    internal void NavigateProxyFixture()
    {
        AssertOwner();
        if (!Ready || Loading || proxyFixtureTarget is null || !(proxyFixtureActive?.Invoke() ?? false))
        { Status = "Experimental loopback proxy unavailable."; Changed?.Invoke(); return; }
        proxyFixturePending = true;
        Dispatch(c => c.Navigate(proxyFixtureTarget));
    }

    // Supported WebView2 zoom factors are intentionally bounded by the shell.
    // This does not affect CEF zoom or its letterboxing calculations.
    internal bool TrySetZoom(double factor)
    {
        AssertOwner();
        if (!WebView2QualificationPolicy.IsAllowedZoom(factor))
        { Status = "Zoom must be between 50% and 300%."; Changed?.Invoke(); return false; }
        using var work = BeginTrackedOperation();
        if (work is null || !Ready)
        { Status = "Zoom is unavailable."; Changed?.Invoke(); return false; }
        try { control.ZoomFactor = factor; Changed?.Invoke(); return true; }
        catch (Exception) { Status = "Zoom is unavailable."; Changed?.Invoke(); return false; }
    }

    // The native find API is optional at runtime. The work lease remains held
    // until StartAsync actually finishes; a shutdown timeout does not release it.
    internal async Task<bool> StartFindAsync(string text)
    {
        AssertOwner();
        if (!WebView2QualificationPolicy.IsAllowedFindText(text))
        { Status = "Find text is invalid or too long."; Changed?.Invoke(); return false; }
        if (!SupportsFind || findStarting)
        { Status = "Find in page is unavailable."; Changed?.Invoke(); return false; }
        using var work = BeginTrackedOperation();
        if (work is null || core is null)
        { Status = "Find in page is unavailable."; Changed?.Invoke(); return false; }
        findStarting = true;
        var generation = navigationGeneration;
        try
        {
            var options = core.Environment.CreateFindOptions();
            options.FindTerm = text;
            // The application owns the find controls; do not open a second bar.
            options.SuppressDefaultFindDialog = true;
            await core.Find.StartAsync(options);
            AssertOwner();
            if (!Ready || generation != navigationGeneration) return false;
            findStarted = true;
            return true;
        }
        catch (Exception)
        {
            if (lifecycle.State == WebView2Lifecycle.Phase.Ready)
            { Status = "Find in page is unavailable."; Changed?.Invoke(); }
            return false;
        }
        finally { findStarting = false; }
    }

    internal bool FindNext() => FindCommand(find => find.FindNext());
    internal bool FindPrevious() => FindCommand(find => find.FindPrevious());
    internal bool StopFind() => FindCommand(find => { find.Stop(); findStarted = false; });

    private bool FindCommand(Action<CoreWebView2Find> action)
    {
        AssertOwner();
        using var work = BeginTrackedOperation();
        if (work is null || !Ready || !findSupported || !findStarted || findStarting)
        { Status = "Find in page is unavailable."; Changed?.Invoke(); return false; }
        try { action(core!.Find); return true; }
        catch (Exception) { Status = "Find in page is unavailable."; Changed?.Invoke(); return false; }
    }

    internal void NavigateLoopback(bool tls)
    {
        AssertOwner();
        if (!Ready || !(proxyFixtureActive?.Invoke() ?? true) || Loading || storageRequest is not null || holdNextResource || heldResource is not null || loopbackPending)
        { Status = "Loopback fixture unavailable."; Changed?.Invoke(); return; }
        try
        {
            if (loopback is null)
            {
                loopback = new WebView2LoopbackFixture();
                loopback.Changed += LoopbackChanged;
            }
            var before = loopback.Snapshot();
            if (tls)
            {
                httpsLoopbackBaseline = before; httpsLoopbackResult = "pending";
                httpsWebError = "none"; httpsWebErrorCode = -1; httpsHttpStatus = -1;
                httpsNavigationSucceeded = null; httpsNavigationStartedUtc = null; httpsNavigationCompletedUtc = null;
            }
            else { httpLoopbackBaseline = before; httpLoopbackResult = "pending"; }
            loopbackTarget = tls ? loopback.HttpsUri.AbsoluteUri : loopback.HttpUri.AbsoluteUri;
            loopbackNavigationId = null;
            loopbackPending = true;
            using var work = BeginTrackedOperation();
            if (work is null) { loopbackPending = false; return; }
            core!.Navigate(loopbackTarget);
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            loopbackPending = false;
            if (tls) httpsLoopbackResult = "failed"; else httpLoopbackResult = "failed";
            Observe(WebView2Diagnostics.Event.InitializationFailed, ex.HResult);
            Status = "Loopback fixture failed.";
            Changed?.Invoke();
        }
    }

    private void LoopbackChanged()
    {
        // Listener counters change on worker threads; all control access is
        // posted back to the owning WinForms STA.
        try
        {
            if (!control.IsDisposed && control.IsHandleCreated)
                control.BeginInvoke((Action)(() => { if (!control.IsDisposed) Changed?.Invoke(); }));
        }
        catch (InvalidOperationException) { }
    }

    private async Task<bool> DisposeLoopbackAsync()
    {
        if (loopback is null) return true;
        try
        {
            loopback.Changed -= LoopbackChanged;
            await loopback.DisposeAsync();
            AssertOwner();
            // Record counters only after the listener and its accepted clients
            // have drained. No URL, path or page content is emitted.
            var final = loopback.Snapshot();
            try
            {
                Console.WriteLine("QUALIFICATION_LOOPBACK " + System.Text.Json.JsonSerializer.Serialize(new
                {
                    HostId = hostId, HttpResult = httpLoopbackResult, HttpsResult = httpsLoopbackResult,
                    HttpsWebError = httpsWebError, HttpsWebErrorCode = httpsWebErrorCode,
                    HttpsNavigationSucceeded = httpsNavigationSucceeded, HttpsHttpStatus = httpsHttpStatus,
                    HttpsNavigationStartedUtc = httpsNavigationStartedUtc, HttpsNavigationCompletedUtc = httpsNavigationCompletedUtc,
                    HttpRequests = final.HttpRequests - (httpLoopbackBaseline?.HttpRequests ?? 0),
                    HttpUnexpected = final.HttpUnexpectedRequests - (httpLoopbackBaseline?.HttpUnexpectedRequests ?? 0),
                    HttpsAccepted = final.HttpsAccepted - (httpsLoopbackBaseline?.HttpsAccepted ?? 0),
                    TlsCompleted = final.TlsHandshakesCompleted - (httpsLoopbackBaseline?.TlsHandshakesCompleted ?? 0),
                    TlsFailed = final.TlsHandshakesFailed - (httpsLoopbackBaseline?.TlsHandshakesFailed ?? 0),
                    HttpsRequests = final.HttpsRequests - (httpsLoopbackBaseline?.HttpsRequests ?? 0),
                    HttpsUnexpected = final.HttpsUnexpectedRequests - (httpsLoopbackBaseline?.HttpsUnexpectedRequests ?? 0),
                    TlsEventsTruncated = final.TlsEventsTruncated,
                    TlsOutcomes = final.TlsEvents.Where(e => e.ConnectionId > (httpsLoopbackBaseline?.HttpsAccepted ?? 0)).Select(e => new
                    {
                        e.Sequence, e.ConnectionId, e.TimestampUtc, Kind = e.Kind.ToString(),
                        ErrorKind = e.ErrorKind?.ToString(), e.ErrorTypeName, e.ErrorHResult,
                        InnerKind = e.InnerKind?.ToString(), e.InnerTypeName, e.InnerHResult,
                        e.SocketErrorCode, e.NativeErrorCode
                    }).ToArray()
                }));
            }
            catch (Exception) { }
            loopback = null;
            return true;
        }
        catch (Exception)
        {
            Status = "Shutdown incomplete: loopback fixture cleanup failed.";
            Changed?.Invoke();
            return false;
        }
    }

    // Qualification-only synchronization: this holds one actual acquired native
    // resource deferral, not merely a simulated lifecycle counter.
    internal bool ArmNextResourceHold()
    {
        AssertOwner();
        if (!Ready || holdNextResource || heldResource is not null || storageRequest is not null) return false;
        holdNextResource = true;
        Observe(WebView2Diagnostics.Event.ResourceHoldArmed);
        Status = "Next synthetic resource will be held.";
        Changed?.Invoke();
        return true;
    }

    // This must stay callable during Closing so a real held deferral can drain.
    internal bool ReleaseHeldResource()
    {
        AssertOwner();
        if (heldResource is not { } release || !release.TrySetResult()) return false;
        Observe(WebView2Diagnostics.Event.ResourceReleaseRequested);
        Status = "Synthetic resource release requested.";
        Changed?.Invoke();
        return true;
    }

    internal async Task<StorageProbeOutcome> ProbeStorageAsync(WebView2StorageProbe.Operation operation, Guid marker, TimeSpan deadline)
    {
        AssertOwner();
        if (!Enum.IsDefined(operation)) throw new ArgumentOutOfRangeException(nameof(operation));
        if (marker == Guid.Empty) throw new ArgumentException("A synthetic marker is required.", nameof(marker));
        if (deadline <= TimeSpan.Zero || deadline > TimeSpan.FromSeconds(30)) throw new ArgumentOutOfRangeException(nameof(deadline));
        if (!storageQualification || !Ready || storageRequest is not null || holdNextResource || heldResource is not null || committedSource is null || core!.Source != committedSource)
            return new(StorageProbeStatus.Refused);
        var requestId = Guid.NewGuid();
        var script = WebView2StorageProbe.BuildScript(operation, marker, requestId);
        var work = BeginTrackedOperation();
        if (work is null) return new(StorageProbeStatus.Refused);
        var request = new StorageRequest(requestId, committedSource, navigationGeneration, marker, operation, work);
        storageRequest = request;
        Observe(WebView2Diagnostics.Event.StorageProbeStarted);
        _ = ExecuteStorageScriptAsync(request, script);
        try { return await request.Completion.Task.WaitAsync(deadline); }
        catch (TimeoutException)
        {
            Observe(WebView2Diagnostics.Event.StorageProbeTimedOut);
            return new(StorageProbeStatus.TimedOut);
        }
    }

    private async Task ExecuteStorageScriptAsync(StorageRequest request, string script)
    {
        try
        {
            await core!.ExecuteScriptAsync(script);
            AssertOwner();
            request.ScriptReturned = true;
            FinishStorageRequestIfObserved(request);
        }
        catch (Exception ex)
        {
            // After dispatch an exception does not prove that page-side work ended.
            // Keep its lease and refuse another probe until a confirmed completion.
            Observe(WebView2Diagnostics.Event.StorageProbeScriptFailed, ex.HResult);
            request.Completion.TrySetResult(new(StorageProbeStatus.ScriptFailed));
        }
    }

    private void StorageMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        AssertOwner();
        var request = storageRequest;
        if (request is null || request.Generation != navigationGeneration || core?.Source != request.Source) return;
        string message;
        try { message = e.TryGetWebMessageAsString(); }
        catch (ArgumentException) { return; }
        catch (InvalidOperationException) { return; }
        catch (System.Runtime.InteropServices.COMException) { return; }
        if (!WebView2StorageProbe.TryParse(e.Source, request.Source, message, request.RequestId, request.Operation, out var report)) return;
        request.Report = report;
        FinishStorageRequestIfObserved(request);
    }

    private void FinishStorageRequestIfObserved(StorageRequest request)
    {
        if (!ReferenceEquals(storageRequest, request) || !request.ScriptReturned || request.Report is null) return;
        var workerStage = request.Report.Observations.FirstOrDefault(x => x.Mechanism == "serviceWorker")?.FailureStage;
        if (workerStage is { } stage) Observe(WebView2Diagnostics.Event.StorageWorkerFailureStage, (int)stage);
        storageRequest = null;
        request.Work.Dispose();
        Observe(WebView2Diagnostics.Event.StorageProbeCompleted);
        request.Completion.TrySetResult(new(request.Report.ScriptFailed ? StorageProbeStatus.ScriptFailed : StorageProbeStatus.Completed, request.Report));
    }

    internal async Task<bool> CloseAsync()
    {
        AssertOwner();
        if (lifecycle.State == WebView2Lifecycle.Phase.Closed) return await DisposeLoopbackAsync();
        if (lifecycle.DisposalFailed)
        {
            Status = "Shutdown incomplete: control disposal failed; keep this window open.";
            Changed?.Invoke();
            return false;
        }
        if (!lifecycle.BeginClose()) Observe(WebView2Diagnostics.Event.RepeatedCloseRequested);
        if (holdNextResource)
        {
            holdNextResource = false;
            Observe(WebView2Diagnostics.Event.ResourceHoldDisarmed);
        }
        if (heldResource is not null)
        {
            Status = "Shutdown waiting for synthetic resource release.";
            Changed?.Invoke();
        }
        if (storageRequest is { } pending)
        {
            pending.Completion.TrySetResult(new(StorageProbeStatus.Closing));
            Observe(WebView2Diagnostics.Event.StorageProbeClosing);
        }
        Observe(WebView2Diagnostics.Event.CloseRequested);
        Observe(WebView2Diagnostics.Event.DrainStarted);
        drainStarted.TrySetResult();
        var drain = await lifecycle.WaitForDrainAsync(TimeSpan.FromSeconds(10));
        if (drain != WebView2Lifecycle.DrainResult.Drained)
        {
            Observe(drain == WebView2Lifecycle.DrainResult.TimedOut
                ? WebView2Diagnostics.Event.DrainTimedOut : WebView2Diagnostics.Event.DrainRefused);
            if (drain == WebView2Lifecycle.DrainResult.TimedOut) drainTimedOut.TrySetResult();
            Status = "Shutdown incomplete; retry close."; return false;
        }
        AssertOwner();
        Observe(WebView2Diagnostics.Event.DrainCompleted);
        if (!lifecycle.TryBeginDisposal()) return lifecycle.State == WebView2Lifecycle.Phase.Closed;
        Observe(WebView2Diagnostics.Event.DisposalStarted);
        try { control.Dispose(); core = null; lifecycle.FinishDisposal(true); Observe(WebView2Diagnostics.Event.Disposed); }
        catch (Exception ex) { lifecycle.FinishDisposal(false); Observe(WebView2Diagnostics.Event.DisposalFailed, ex.HResult); Status = "Shutdown incomplete: control disposal failed."; return false; }
        return await DisposeLoopbackAsync();
    }
}
