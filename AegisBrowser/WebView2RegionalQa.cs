using AegisBrowser.Core;
using Microsoft.Web.WebView2.Core;
using System.Text.Json;

namespace AegisBrowser;

/// <summary>Applies opt-in overrides before navigation and before workers resume.</summary>
public sealed class WebView2RegionalQa : IDisposable
{
    private readonly CoreWebView2 webView;
    private readonly QaRegionalSettings settings;
    private readonly string userAgent;
    private readonly Action failed;
    private readonly Action<string, Exception>? diagnostic;
    private readonly CoreWebView2DevToolsProtocolEventReceiver receiver;
    private bool disposed;

    private WebView2RegionalQa(CoreWebView2 webView, QaRegionalSettings settings, Action failed, Action<string, Exception>? diagnostic)
    {
        this.webView = webView;
        this.settings = settings;
        userAgent = webView.Settings.UserAgent;
        this.failed = failed;
        this.diagnostic = diagnostic;
        receiver = webView.GetDevToolsProtocolEventReceiver("Target.attachedToTarget");
        receiver.DevToolsProtocolEventReceived += Attached;
    }

    public static async Task<WebView2RegionalQa> ConfigureAsync(CoreWebView2 webView, QaRegionalSettings settings, Action failed,
        Action<string, Exception>? diagnostic = null)
    {
        var qa = new WebView2RegionalQa(webView, settings, failed, diagnostic);
        try
        {
            await QaCdpProtocol.ConfigureMainFrameAsync(settings, qa.SendAsync, qa.userAgent);
            if (settings.QaTimezoneId is not null || settings.QaLocale is not null || settings.QaAcceptLanguage is not null)
            {
                var observed = await webView.CallDevToolsProtocolMethodAsync("Runtime.evaluate", QaCdpProtocol.PreflightParameters(settings));
                if (!QaCdpProtocol.PreflightSucceeded(observed))
                    throw new InvalidOperationException("Regional QA settings could not be verified in this runtime.");
            }
            return qa;
        }
        catch { qa.Dispose(); throw; }
    }

    private async Task SendAsync(string? session, string method, string parameters)
    {
        try
        {
            if (session is null)
                await webView.CallDevToolsProtocolMethodAsync(method, parameters);
            else
                await webView.CallDevToolsProtocolMethodForSessionAsync(session, method, parameters);
        }
        catch (Exception ex) { diagnostic?.Invoke(method, ex); throw; }
    }

    private async void Attached(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        if (disposed) return;
        try
        {
            using var document = JsonDocument.Parse(e.ParameterObjectAsJson);
            var data = document.RootElement;
            var session = data.GetProperty("sessionId").GetString() ?? throw new InvalidDataException();
            var type = data.GetProperty("targetInfo").GetProperty("type").GetString() ?? throw new InvalidDataException();
            var waiting = data.GetProperty("waitingForDebugger").GetBoolean();
            await QaCdpProtocol.ConfigureAttachedTargetAsync(settings, session, type, waiting, SendAsync, userAgent);
        }
        catch (Exception ex)
        {
            diagnostic?.Invoke("Target.attachedToTarget", ex);
            // Never release a paused target after an incomplete override. Close
            // this view instead of silently running with host regional settings.
            if (!disposed) failed();
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        receiver.DevToolsProtocolEventReceived -= Attached;
    }
}
