using System.Text.Json;

namespace AegisBrowser.Core;

/// <summary>CDP messages for the opt-in regional QA profile.</summary>
public static class QaCdpProtocol
{
    public const string AutoAttach = "{\"autoAttach\":true,\"waitForDebuggerOnStart\":true,\"flatten\":true}";
    private const string Empty = "{}";

    /// <summary>Check effective Intl defaults in the initialized main-frame realm.</summary>
    public static string PreflightParameters(QaRegionalSettings settings)
    {
        var expected = JsonSerializer.Serialize(new { locale = settings.QaLocale, timezone = settings.QaTimezoneId });
        var expression = "(()=>{const expected=" + expected + ";const actual=Intl.DateTimeFormat().resolvedOptions();" +
            "return (expected.locale===null||Intl.getCanonicalLocales(actual.locale)[0]===Intl.getCanonicalLocales(expected.locale)[0])" +
            "&&(expected.timezone===null||actual.timeZone===Intl.DateTimeFormat('en',{timeZone:expected.timezone}).resolvedOptions().timeZone);})()";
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

    public static IReadOnlyList<(string Method, string Parameters)> MainFrameOverrides(QaRegionalSettings settings)
    {
        var calls = RegionalOverrides(settings).ToList();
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

    public static async Task ConfigureMainFrameAsync(QaRegionalSettings settings, Func<string?, string, string, Task> send)
    {
        foreach (var (method, parameters) in MainFrameOverrides(settings))
            await send(null, method, parameters);
        if (settings.QaTimezoneId is not null || settings.QaLocale is not null)
            await send(null, "Target.setAutoAttach", AutoAttach);
    }

    public static async Task ConfigureAttachedTargetAsync(QaRegionalSettings settings, string sessionId, string targetType,
        bool waitingForDebugger, Func<string?, string, string, Task> send)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) throw new InvalidDataException("Missing attached target session.");
        // A pre-existing shared worker has already executed and cannot satisfy the
        // before-script emulation contract. Keep the view from using it.
        if ((targetType is "worker" or "shared_worker") && !waitingForDebugger)
            throw new InvalidOperationException("A worker was already running before regional QA attachment.");
        foreach (var (method, parameters) in RegionalOverrides(settings))
            await send(sessionId, method, parameters);
        await send(sessionId, "Target.setAutoAttach", AutoAttach);
        if (waitingForDebugger)
            await send(sessionId, "Runtime.runIfWaitingForDebugger", Empty);
    }
}
