using System.Globalization;
using System.Text;
using System.Text.Json;
using AegisBrowser.Core;
using Microsoft.Web.WebView2.Core;

namespace AegisBrowser;

/// <summary>Applies opt-in regional QA and per-profile device fingerprint overrides before navigation and before workers resume.</summary>
public sealed class WebView2RegionalQa : IDisposable
{
    private readonly CoreWebView2 webView;
    private readonly QaRegionalSettings settings;
    private readonly DeviceFingerprintProfile? deviceFingerprint;
    private readonly int majorVersion;
    private readonly string userAgent;
    private readonly string? workerBootstrapPrelude;
    private readonly Action failed;
    private readonly Action<string, Exception>? diagnostic;
    private readonly CoreWebView2DevToolsProtocolEventReceiver receiver;
    private readonly CoreWebView2DevToolsProtocolEventReceiver? fetchReceiver;
    private bool disposed;

    private WebView2RegionalQa(
        CoreWebView2 webView,
        QaRegionalSettings settings,
        DeviceFingerprintProfile? deviceFingerprint,
        string? runtimeVersion,
        Action failed,
        Action<string, Exception>? diagnostic)
    {
        this.webView = webView;
        this.settings = settings;
        this.deviceFingerprint = deviceFingerprint is { Enabled: true } ? deviceFingerprint : null;
        userAgent = webView.Settings.UserAgent;
        majorVersion = DeviceFingerprintProfile.ResolveMajorVersion(runtimeVersion ?? userAgent);
        this.failed = failed;
        this.diagnostic = diagnostic;

        receiver = webView.GetDevToolsProtocolEventReceiver("Target.attachedToTarget");
        receiver.DevToolsProtocolEventReceived += Attached;

        if (this.deviceFingerprint is not null)
        {
            workerBootstrapPrelude = DeviceFingerprintProtocol.BuildWorkerBootstrapScript(this.deviceFingerprint, majorVersion);
            fetchReceiver = webView.GetDevToolsProtocolEventReceiver("Fetch.requestPaused");
            fetchReceiver.DevToolsProtocolEventReceived += FetchPaused;
        }
    }

    public static async Task<WebView2RegionalQa> ConfigureAsync(
        CoreWebView2 webView,
        QaRegionalSettings settings,
        Action failed,
        Action<string, Exception>? diagnostic = null,
        DeviceFingerprintProfile? deviceFingerprint = null,
        string? runtimeVersion = null)
    {
        var qa = new WebView2RegionalQa(webView, settings, deviceFingerprint, runtimeVersion, failed, diagnostic);
        try
        {
            await QaCdpProtocol.ConfigureMainFrameAsync(
                settings,
                qa.SendAsync,
                qa.userAgent,
                qa.deviceFingerprint,
                qa.majorVersion);

            if (settings.QaTimezoneId is not null ||
                settings.QaLocale is not null ||
                settings.QaAcceptLanguage is not null ||
                qa.deviceFingerprint is not null)
            {
                var observed = await webView.CallDevToolsProtocolMethodAsync(
                    "Runtime.evaluate",
                    QaCdpProtocol.PreflightParameters(settings, qa.deviceFingerprint));
                if (!QaCdpProtocol.PreflightSucceeded(observed))
                    throw new InvalidOperationException("Profile regional or device isolation settings could not be verified in this runtime.");
            }
            return qa;
        }
        catch
        {
            qa.Dispose();
            throw;
        }
    }

    private async Task SendAsync(string? session, string method, string parameters)
    {
        _ = await SendWithResultAsync(session, method, parameters);
    }

    private async Task<string> SendWithResultAsync(string? session, string method, string parameters)
    {
        try
        {
            return session is null
                ? await webView.CallDevToolsProtocolMethodAsync(method, parameters)
                : await webView.CallDevToolsProtocolMethodForSessionAsync(session, method, parameters);
        }
        catch (Exception ex)
        {
            diagnostic?.Invoke(method, ex);
            throw;
        }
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
            await QaCdpProtocol.ConfigureAttachedTargetAsync(
                settings,
                session,
                type,
                waiting,
                SendAsync,
                userAgent,
                deviceFingerprint,
                majorVersion);
        }
        catch (Exception ex)
        {
            diagnostic?.Invoke("Target.attachedToTarget", ex);
            // Never release a paused target after an incomplete override. Close
            // this view instead of silently running with host settings.
            if (!disposed) failed();
        }
    }

    private async void FetchPaused(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        if (disposed || workerBootstrapPrelude is null) return;
        var evSession = string.IsNullOrEmpty(e.SessionId) ? null : e.SessionId;
        string? requestId = null;
        try
        {
            using var doc = JsonDocument.Parse(e.ParameterObjectAsJson);
            var root = doc.RootElement;
            requestId = root.GetProperty("requestId").GetString();
            if (string.IsNullOrEmpty(requestId)) return;

            var statusCode = root.TryGetProperty("responseStatusCode", out var sc) && sc.ValueKind == JsonValueKind.Number
                ? sc.GetInt32()
                : 0;
            var shouldInject = false;
            if (statusCode is >= 200 and < 300 &&
                root.TryGetProperty("request", out var reqObj) &&
                reqObj.TryGetProperty("headers", out var reqHeaders) &&
                reqHeaders.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in reqHeaders.EnumerateObject())
                {
                    if (prop.Name.Equals("Sec-Fetch-Dest", StringComparison.OrdinalIgnoreCase))
                    {
                        var dest = prop.Value.GetString() ?? "";
                        if (dest.Equals("sharedworker", StringComparison.OrdinalIgnoreCase) ||
                            dest.Equals("serviceworker", StringComparison.OrdinalIgnoreCase))
                        {
                            shouldInject = true;
                        }
                        break;
                    }
                }
            }

            if (!shouldInject)
            {
                await SendWithResultAsync(evSession, "Fetch.continueRequest", JsonSerializer.Serialize(new { requestId }));
                return;
            }

            var bodyRes = await SendWithResultAsync(evSession, "Fetch.getResponseBody", JsonSerializer.Serialize(new { requestId }));
            using var bodyDoc = JsonDocument.Parse(bodyRes);
            var rawBody = bodyDoc.RootElement.GetProperty("body").GetString() ?? "";
            var isBase64 = bodyDoc.RootElement.GetProperty("base64Encoded").GetBoolean();
            var scriptText = isBase64
                ? Encoding.UTF8.GetString(Convert.FromBase64String(rawBody))
                : rawBody;
            var combinedBytes = Encoding.UTF8.GetBytes(workerBootstrapPrelude + "\n" + scriptText);

            var rebuiltHeaders = new List<object>();
            if (root.TryGetProperty("responseHeaders", out var respHeaders) && respHeaders.ValueKind == JsonValueKind.Array)
            {
                foreach (var h in respHeaders.EnumerateArray())
                {
                    var hName = h.GetProperty("name").GetString() ?? "";
                    if (hName.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var hVal = h.TryGetProperty("value", out var hv) ? (hv.GetString() ?? "") : "";
                    rebuiltHeaders.Add(new { name = hName, value = hVal });
                }
            }
            rebuiltHeaders.Add(new { name = "Content-Length", value = combinedBytes.Length.ToString(CultureInfo.InvariantCulture) });

            await SendWithResultAsync(evSession, "Fetch.fulfillRequest", JsonSerializer.Serialize(new
            {
                requestId,
                responseCode = statusCode,
                responseHeaders = rebuiltHeaders,
                body = Convert.ToBase64String(combinedBytes)
            }));
        }
        catch (Exception ex)
        {
            diagnostic?.Invoke("Fetch.requestPaused", ex);
            if (!disposed && !string.IsNullOrEmpty(requestId))
            {
                try { await SendWithResultAsync(evSession, "Fetch.continueRequest", JsonSerializer.Serialize(new { requestId })); }
                catch { }
            }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        receiver.DevToolsProtocolEventReceived -= Attached;
        if (fetchReceiver is not null)
            fetchReceiver.DevToolsProtocolEventReceived -= FetchPaused;
    }
}
