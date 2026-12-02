using AegisBrowser.Core;
using CefSharp;

namespace AegisBrowser;

// Capabilities describe actions the shell may offer, not proof of security
// enforcement or network containment. Denying an action is not support for it.
[Flags]
internal enum BrowserTabCapabilities
{
    None = 0,
    Navigation = 1 << 0,
    HistoryNavigation = 1 << 1,
    LoadingState = 1 << 2,
    PageTitle = 1 << 3,
    Permissions = 1 << 4,
    Popups = 1 << 5,
    Downloads = 1 << 6,
    Diagnostics = 1 << 7,
    DevTools = 1 << 8,
    PrivacyConfiguration = 1 << 9,
    Proxy = 1 << 10,
    Zoom = 1 << 11,
    Fullscreen = 1 << 12,
    Find = 1 << 13,
    ContextMenuPolicy = 1 << 14
}

// A tab owns neither the profile lease nor the application process. Its
// creator binds it to the active engine/profile session and must retain the
// parent control until CloseAsync confirms the engine's existing close path.
internal interface IBrowserTab
{
    Control View { get; }
    string Address { get; }
    string Title { get; }
    string Status { get; }
    string? NavigationError { get; }
    bool IsLoading { get; }
    bool CanGoBack { get; }
    bool CanGoForward { get; }
    double? ZoomFactor { get; }
    BrowserTabCapabilities Capabilities { get; }
    // CefSharp can raise Changed off-thread; consumers must marshal to UI.
    event Action? Changed;
    Task InitializeAsync();
    // True means an allowed request was admitted for dispatch, not that it loaded.
    bool TryNavigate(string address);
    void Back();
    void Forward();
    void Reload();
    void Stop();
    bool TrySetZoom(double factor);
    Task<bool> StartFindAsync(string text);
    bool FindNext();
    bool FindPrevious();
    bool StopFind();
    // False keeps the tab and its native parent alive for resolution or retry.
    Task<bool> CloseAsync();
}

// This wraps the already-parented native CEF view; it does not install or
// replace handlers, move the control, or alter CefSharp's shutdown protocol.
// The supplied close delegate must use the existing SafePopups / BrowserView
// sequence and return true only after native ownership has ended.
internal sealed class CefBrowserTab : IBrowserTab
{
    private readonly BrowserView browser;
    private readonly Func<Task<bool>> closeNative;
    private string title = "New tab";
    private string? navigationError;
    private bool closed;
    private bool closeRequested;
    private Task<bool>? closeTask;

    internal CefBrowserTab(BrowserView browser, Func<Task<bool>> closeNative)
    {
        this.browser = browser ?? throw new ArgumentNullException(nameof(browser));
        this.closeNative = closeNative ?? throw new ArgumentNullException(nameof(closeNative));
        browser.AddressChanged += OnAddressChanged;
        browser.TitleChanged += OnTitleChanged;
        browser.LoadingStateChanged += OnLoadingStateChanged;
        browser.LoadError += OnLoadError;
    }

    public Control View => browser;
    public string Address => browser.IsDisposed ? "" : browser.Address ?? "";
    public string Title => Volatile.Read(ref title);
    public string? NavigationError => Volatile.Read(ref navigationError);
    public string Status => browser.IsDisposed ? "Closed" : browser.IsLoading ? "Loading" : NavigationError ?? "Ready";
    public bool IsLoading => !browser.IsDisposed && browser.IsLoading;
    private bool CanOperate => !closeRequested && !closed && !browser.IsDisposed;
    public bool CanGoBack => CanOperate && browser.CanGoBack;
    public bool CanGoForward => CanOperate && browser.CanGoForward;
    public double? ZoomFactor => null;
    public BrowserTabCapabilities Capabilities => BrowserTabCapabilities.Navigation | BrowserTabCapabilities.HistoryNavigation |
        BrowserTabCapabilities.LoadingState | BrowserTabCapabilities.PageTitle | BrowserTabCapabilities.Permissions |
        BrowserTabCapabilities.Popups | BrowserTabCapabilities.Diagnostics | BrowserTabCapabilities.DevTools |
        BrowserTabCapabilities.PrivacyConfiguration;
    public event Action? Changed;

    // ChromiumWebBrowser initializes when parented; do not start a second host.
    public Task InitializeAsync() => Task.CompletedTask;
    public bool TryNavigate(string address)
    {
        if (!CanOperate ||
            !(BrowserPolicy.IsWebUrl(address) || address == "about:blank")) return false;
        browser.Load(address);
        return true;
    }
    public void Back() { if (CanOperate) browser.Back(); }
    public void Forward() { if (CanOperate) browser.Forward(); }
    public void Reload() { if (CanOperate) browser.Reload(); }
    public void Stop() { if (CanOperate) browser.Stop(); }
    public bool TrySetZoom(double factor) => false;
    public Task<bool> StartFindAsync(string text) => Task.FromResult(false);
    public bool FindNext() => false;
    public bool FindPrevious() => false;
    public bool StopFind() => false;
    public Task<bool> CloseAsync()
    {
        closeRequested = true;
        return closed ? Task.FromResult(true) :
            closeTask is { IsCompleted: false } pending ? pending : closeTask = CloseCoreAsync();
    }

    private async Task<bool> CloseCoreAsync()
    {
        if (!await closeNative()) return false;
        closed = true;
        browser.AddressChanged -= OnAddressChanged;
        browser.TitleChanged -= OnTitleChanged;
        browser.LoadingStateChanged -= OnLoadingStateChanged;
        browser.LoadError -= OnLoadError;
        return true;
    }
    private void OnAddressChanged(object? sender, AddressChangedEventArgs e) => Changed?.Invoke();
    private void OnLoadingStateChanged(object? sender, LoadingStateChangedEventArgs e)
    {
        if (e.IsLoading) Volatile.Write(ref navigationError, null);
        Changed?.Invoke();
    }
    private void OnLoadError(object? sender, LoadErrorEventArgs e)
    {
        if (e.Frame.IsMain && e.ErrorCode != CefErrorCode.Aborted)
            Volatile.Write(ref navigationError, "Load failed: " + e.ErrorCode);
        Changed?.Invoke();
    }
    private void OnTitleChanged(object? sender, TitleChangedEventArgs e)
    {
        Volatile.Write(ref title, string.IsNullOrWhiteSpace(e.Title) ? "New tab" : e.Title);
        Changed?.Invoke();
    }
}

// The WebView2 surface remains bound to its synthetic-profile lease by its
// owner. It cannot turn a typed arbitrary URL into a loopback qualification URL.
internal sealed class WebView2BrowserTab : IBrowserTab
{
    private readonly WebView2QualificationHost host;
    private bool closed;
    private bool closeRequested;
    private Task<bool>? closeTask;

    internal WebView2BrowserTab(WebView2QualificationHost host)
    {
        this.host = host ?? throw new ArgumentNullException(nameof(host));
        host.Changed += OnChanged;
    }
    public Control View => host.View;
    public string Address => host.CommittedAddress;
    public string Title => host.Title;
    public string Status => host.Status;
    public string? NavigationError => host.Status.StartsWith("Navigation failed:", StringComparison.Ordinal) ? host.Status : null;
    public bool IsLoading => host.Loading;
    private bool CanOperate => !closeRequested && !closed;
    public bool CanGoBack => CanOperate && host.CanBack;
    public bool CanGoForward => CanOperate && host.CanForward;
    public double? ZoomFactor => CanOperate ? host.ZoomFactor : null;
    public BrowserTabCapabilities Capabilities => BrowserTabCapabilities.Navigation | BrowserTabCapabilities.HistoryNavigation |
        BrowserTabCapabilities.LoadingState | BrowserTabCapabilities.PageTitle |
        (CanOperate && host.SupportsZoom ? BrowserTabCapabilities.Zoom : BrowserTabCapabilities.None) |
        (CanOperate && host.SupportsFind ? BrowserTabCapabilities.Find : BrowserTabCapabilities.None);
    public event Action? Changed;

    public Task InitializeAsync() => host.InitializeAsync();
    public bool TryNavigate(string address)
    {
        if (!CanOperate || !host.CanNavigate ||
            !WebView2QualificationPolicy.IsAllowedNavigation(address)) return false;
        host.Navigate(address);
        return true;
    }
    public void Back() { if (CanOperate) host.Back(); }
    public void Forward() { if (CanOperate) host.Forward(); }
    public void Reload() { if (CanOperate) host.Reload(); }
    public void Stop() { if (CanOperate) host.Stop(); }
    public bool TrySetZoom(double factor) => CanOperate && host.TrySetZoom(factor);
    public Task<bool> StartFindAsync(string text) => CanOperate ? host.StartFindAsync(text) : Task.FromResult(false);
    public bool FindNext() => CanOperate && host.FindNext();
    public bool FindPrevious() => CanOperate && host.FindPrevious();
    public bool StopFind() => CanOperate && host.StopFind();
    public Task<bool> CloseAsync()
    {
        closeRequested = true;
        return closed ? Task.FromResult(true) :
            closeTask is { IsCompleted: false } pending ? pending : closeTask = CloseCoreAsync();
    }

    private async Task<bool> CloseCoreAsync()
    {
        if (!await host.CloseAsync()) return false;
        closed = true;
        host.Changed -= OnChanged;
        return true;
    }
    private void OnChanged() => Changed?.Invoke();
}
