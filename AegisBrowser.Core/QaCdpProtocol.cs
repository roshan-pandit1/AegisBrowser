using System.Text.Json;

namespace AegisBrowser.Core;

/// <summary>CDP messages and browser language arguments for opt-in regional QA profiles.</summary>
public static class QaCdpProtocol
{
    public const string AutoAttach = "{\"autoAttach\":true,\"waitForDebuggerOnStart\":true,\"flatten\":true}";
    private const string Empty = "{}";

    /// <summary>
    /// Extracts clean comma-separated BCP-47 language tags without ";q=" weights or "*"
    /// so Chromium "--accept-lang" and "Emulation.setUserAgentOverride" populate coherent
    /// navigator.language and navigator.languages values while generating standard HTTP Accept-Language headers.
    /// </summary>
    public static string? ExtractAcceptLanguageTags(QaRegionalSettings settings)
    {
        var raw = settings.QaAcceptLanguage ?? settings.QaLocale;
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var tags = raw
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => part.Split(';')[0].Trim())
            .Where(tag => tag.Length > 0 && tag != "*" && tag.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return tags.Length == 0 ? null : string.Join(",", tags);
    }

    public static string? AppendBrowserLanguageArguments(string? baseArguments, QaRegionalSettings settings)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(baseArguments))
            parts.Add(baseArguments);
        if (settings.QaLocale is { } locale)
            parts.Add($"--lang={locale}");
        if (ExtractAcceptLanguageTags(settings) is { } cleanTags)
            parts.Add($"--accept-lang={cleanTags}");
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    /// <summary>Check effective Intl and navigator language defaults in the initialized main-frame realm.</summary>
    public static string PreflightParameters(QaRegionalSettings settings)
    {
        var cleanTags = ExtractAcceptLanguageTags(settings);
        var primaryLanguage = cleanTags?.Split(',')[0];
        var expected = JsonSerializer.Serialize(new
        {
            locale = settings.QaLocale,
            timezone = settings.QaTimezoneId,
            language = primaryLanguage
        });
        var expression = "(()=>{const expected=" + expected + ";const actual=Intl.DateTimeFormat().resolvedOptions();" +
            "const langs=Array.isArray(navigator.languages)?navigator.languages:[];" +
            "return (expected.locale===null||Intl.getCanonicalLocales(actual.locale)[0]===Intl.getCanonicalLocales(expected.locale)[0])" +
            "&&(expected.timezone===null||actual.timeZone===Intl.DateTimeFormat('en',{timeZone:expected.timezone}).resolvedOptions().timeZone)" +
            "&&(expected.language===null||(Intl.getCanonicalLocales(navigator.language)[0]===Intl.getCanonicalLocales(expected.language)[0]&&langs.every(l=>typeof l==='string'&&!l.includes(';'))));})()";
        return JsonSerializer.Serialize(new { expression, returnByValue = true });
    }

    public static bool PreflightSucceeded(string result)
    {
        try
        {
            using var json = JsonDocument.Parse(result);
            var root = json.RootElement;
            return !root.TryGetProperty("exceptionDetails", out _) &&
                root.TryGetProperty("result", out var value) &&
                value.TryGetProperty("type", out var type) && type.GetString() == "boolean" &&
                value.TryGetProperty("value", out var boolean) && boolean.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    public static IReadOnlyList<(string Method, string Parameters)> RegionalOverrides(QaRegionalSettings settings)
    {
        var calls = new List<(string, string)>();
        if (settings.QaTimezoneId is { } timezone)
            calls.Add(("Emulation.setTimezoneOverride", JsonSerializer.Serialize(new { timezoneId = timezone })));
        if (settings.QaLocale is { } locale)
            calls.Add(("Emulation.setLocaleOverride", JsonSerializer.Serialize(new { locale = locale.Replace('-', '_') })));
        return calls;
    }

    public static IReadOnlyList<(string Method, string Parameters)> MainFrameOverrides(QaRegionalSettings settings, string? userAgent = null)
    {
        var calls = RegionalOverrides(settings).ToList();
        if (!string.IsNullOrWhiteSpace(userAgent) && ExtractAcceptLanguageTags(settings) is { } cleanTags)
            calls.Add(("Emulation.setUserAgentOverride", JsonSerializer.Serialize(new { userAgent, acceptLanguage = cleanTags })));
        if (settings.QaLatitude is double latitude && settings.QaLongitude is double longitude)
            calls.Add(("Emulation.setGeolocationOverride", JsonSerializer.Serialize(new { latitude, longitude, accuracy = 1 })));
        var language = settings.QaAcceptLanguage ?? settings.QaLocale;
        if (language is not null)
        {
            calls.Add(("Network.enable", Empty));
            calls.Add(("Network.setExtraHTTPHeaders", JsonSerializer.Serialize(new { headers = new Dictionary<string, string> { ["Accept-Language"] = language } })));
        }
        return calls;
    }

    public static IReadOnlyList<(string Method, string Parameters)> WorkerOverrides(QaRegionalSettings settings, string? userAgent = null)
    {
        var calls = new List<(string, string)>();
        if (settings.QaTimezoneId is { } timezone)
            calls.Add(("Emulation.setTimezoneOverride", JsonSerializer.Serialize(new { timezoneId = timezone })));
        if (!string.IsNullOrWhiteSpace(userAgent) && ExtractAcceptLanguageTags(settings) is { } cleanTags)
            calls.Add(("Emulation.setUserAgentOverride", JsonSerializer.Serialize(new { userAgent, acceptLanguage = cleanTags })));
        var language = settings.QaAcceptLanguage ?? settings.QaLocale;
        if (language is not null)
        {
            calls.Add(("Network.enable", Empty));
            calls.Add(("Network.setExtraHTTPHeaders", JsonSerializer.Serialize(new { headers = new Dictionary<string, string> { ["Accept-Language"] = language } })));
        }
        return calls;
    }

    public static async Task ConfigureMainFrameAsync(QaRegionalSettings settings, Func<string?, string, string, Task> send, string? userAgent = null)
    {
        var calls = MainFrameOverrides(settings, userAgent);
        foreach (var (method, parameters) in calls)
            await send(null, method, parameters);
        if (calls.Count > 0)
            await send(null, "Target.setAutoAttach", AutoAttach);
    }

    public static async Task ConfigureAttachedTargetAsync(QaRegionalSettings settings, string sessionId, string targetType,
        bool waitingForDebugger, Func<string?, string, string, Task> send, string? userAgent = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) throw new InvalidDataException("Missing attached target session.");
        // A pre-existing worker has already executed and cannot satisfy the
        // before-script emulation contract. Keep the view from using it.
        if ((targetType is "worker" or "shared_worker") && !waitingForDebugger)
            throw new InvalidOperationException("A worker was already running before regional QA attachment.");

        if (targetType == "service_worker")
        {
            // Browser-side ServiceWorkerDevToolsAgentHost attaches at pid=0 before the worker thread starts;
            // sending renderer Emulation.* commands before runIfWaitingForDebugger deadlocks startup.
            // The worker thread inherits the site renderer ICU timezone/locale and environment language settings.
            await send(sessionId, "Target.setAutoAttach", AutoAttach);
            if (waitingForDebugger)
                await send(sessionId, "Runtime.runIfWaitingForDebugger", Empty);
            return;
        }

        var overrides = targetType is "worker" or "shared_worker"
            ? WorkerOverrides(settings, userAgent)
            : MainFrameOverrides(settings, userAgent);

        foreach (var (method, parameters) in overrides)
            await send(sessionId, method, parameters);
        await send(sessionId, "Target.setAutoAttach", AutoAttach);
        if (waitingForDebugger)
            await send(sessionId, "Runtime.runIfWaitingForDebugger", Empty);
    }
}
