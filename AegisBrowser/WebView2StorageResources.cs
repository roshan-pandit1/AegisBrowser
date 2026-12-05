using System.Text;
using AegisBrowser.Core;

namespace AegisBrowser;

// Fixed in-memory resources for an explicitly enabled synthetic qualification
// session. They are never an authorization or network-containment boundary.
internal static class WebView2StorageResources
{
    internal const string Origin = "https://aegis-qualification.invalid";
    internal const string WriteUrl = Origin + "/__aegis-v42/httponly/write";
    internal const string ReadUrl = Origin + "/__aegis-v42/httponly/read";
    internal const string WorkerUrl = Origin + "/__aegis-v42/sw.js";
    internal const string CookieName = "aegis-v42-http-only";
    internal const string SentinelName = "aegis-v42-http-sentinel";
    // Exact-path allowances are limited to the packaged synthetic endpoints.
    // The default non-qualification document CSP remains unchanged.
    internal const string StorageCsp = "default-src 'none'; connect-src " + WriteUrl + " " + ReadUrl +
        "; worker-src " + WorkerUrl + "; script-src " + WorkerUrl + "; navigate-to 'self'";
    private const int MaxCookieHeaderLength = 8192;

    internal sealed record Response(int StatusCode, string ContentType, string Headers, byte[] Body);

    internal static bool IsResourceUrl(string? uri) => uri is WriteUrl or ReadUrl or WorkerUrl;

    // The worker script itself contains no marker and must remain available to
    // Chromium's service-worker script loader and soft-update checks whenever a
    // storage-qualification control is active, even between probe invocations.
    internal static bool TryRespondWorkerScript(string? uri, string? method, out Response? response)
    {
        response = null;
        if (method != "GET" || uri != WorkerUrl) return false;
        response = new(200, "text/javascript; charset=utf-8", "Service-Worker-Allowed: /__aegis-v42/\r\n", Encoding.UTF8.GetBytes(WorkerScript));
        return true;
    }

    // Call only while an application-owned storage operation is outstanding.
    // URI matching is routing for synthetic content; it is not proof that an
    // observed browser request belongs to an authenticated dispatch.
    internal static bool TryRespond(string? uri, string? method, WebView2StorageProbe.Operation operation,
        Guid marker, string? cookieHeader, out Response? response)
    {
        response = null;
        if (method != "GET" || marker == Guid.Empty || !Enum.IsDefined(operation)) return false;
        if (uri == WriteUrl && operation == WebView2StorageProbe.Operation.Write)
        {
            var cookie = $"Set-Cookie: {CookieName}={marker:D}; Max-Age=86400; Path=/; Secure; HttpOnly; SameSite=Strict\r\n";
            response = new(200, "application/json; charset=utf-8", cookie, "{}"u8.ToArray());
            return true;
        }
        if (uri == ReadUrl)
        {
            if (!InspectCookie(cookieHeader, marker, out var exists, out var matches, out var sentinel))
            {
                response = new(400, "application/json; charset=utf-8", "", "{}"u8.ToArray());
                return true;
            }
            if (!sentinel)
            {
                // A missing request Cookie header is not proof of absence: the
                // runtime might not expose it to WebResourceRequested at all.
                response = new(503, "application/json; charset=utf-8", "", "{}"u8.ToArray());
                return true;
            }
            response = new(200, "application/json; charset=utf-8", "",
                Encoding.UTF8.GetBytes($"{{\"exists\":{exists.ToString().ToLowerInvariant()},\"matches\":{matches.ToString().ToLowerInvariant()}}}"));
            return true;
        }
        return TryRespondWorkerScript(uri, method, out response);
    }

    private static bool InspectCookie(string? header, Guid marker, out bool exists, out bool matches, out bool sentinel)
    {
        exists = false; matches = false; sentinel = false;
        if (header is null || header.Length == 0) return true;
        if (header.Length > MaxCookieHeaderLength || header.Any(c => c is '\r' or '\n' or '\0')) return false;
        foreach (var part in header.Split(';'))
        {
            var pair = part.Trim();
            var separator = pair.IndexOf('=');
            if (separator <= 0) continue;
            if (pair[..separator] == SentinelName)
            {
                if (sentinel || pair[(separator + 1)..] != "1") return false;
                sentinel = true;
                continue;
            }
            if (pair[..separator] != CookieName) continue;
            if (exists) return false;
            exists = true;
            matches = string.Equals(pair[(separator + 1)..], marker.ToString("D"), StringComparison.OrdinalIgnoreCase);
        }
        return true;
    }

    // The worker is a fixed qualification artifact, with no imports or network
    // access. Its marker uses Cache Storage, so this probes registration plus a
    // worker-controlled store rather than independent storage primitives.
    private const string WorkerScript = """
        'use strict';
        self.addEventListener('install', event => event.waitUntil(self.skipWaiting()));
        self.addEventListener('activate', event => event.waitUntil(self.clients.claim()));
        self.addEventListener('message', event => {
          const msg = event.data, port = event.ports && event.ports[0];
          if (!port || !msg || !['write','inspect'].includes(msg.action) ||
              typeof msg.marker !== 'string' || !/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(msg.marker)) return;
          event.waitUntil((async () => {
            try {
              const cache = await caches.open('aegis-v42-worker-marker');
              const key = new URL('/__aegis-v42/worker-marker', self.location.origin).href;
              if (msg.action === 'write') await cache.put(key, new Response(msg.marker));
              const record = await cache.match(key);
              const value = record ? await record.text() : null;
              port.postMessage({ exists: value !== null, matches: value === msg.marker });
            } catch (_) { port.postMessage({ error: true }); }
          })());
        });
        """;
}
