using System.Runtime.InteropServices;
using AegisBrowser.Core;
using Microsoft.Web.WebView2.Core;

namespace AegisBrowser;

internal static class WebView2RuntimeProbe
{
    internal static WebView2RuntimeStatus CheckInstalledEvergreenRuntime()
    {
        try
        {
            var version = CoreWebView2Environment.GetAvailableBrowserVersionString();
            return WebView2RuntimeAvailability.Evaluate(version);
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or FileNotFoundException or DllNotFoundException or COMException or InvalidOperationException)
        {
            return WebView2RuntimeAvailability.Evaluate(null, ex);
        }
    }
}
