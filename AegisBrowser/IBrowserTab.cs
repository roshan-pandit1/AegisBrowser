using AegisBrowser.Core;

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
    // Implementations may raise Changed off-thread; consumers must marshal to UI.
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
