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

    public static IReadOnlyList<string> ExtractVoiceLocaleTags(QaRegionalSettings settings)
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(settings.QaLocale))
            list.Add(settings.QaLocale.Trim());
        if (ExtractAcceptLanguageTags(settings) is { } clean)
        {
            foreach (var tag in clean.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!list.Contains(tag, StringComparer.OrdinalIgnoreCase))
                    list.Add(tag);
            }
        }
        return list;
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

    /// <summary>Check effective Intl, navigator language, and optional device fingerprint defaults in the initialized main-frame realm.</summary>
    public static string PreflightParameters(
        QaRegionalSettings settings,
        DeviceFingerprintProfile? deviceFingerprint = null,
        bool sanitizeWebViewBrands = false)
    {
        var cleanTags = ExtractAcceptLanguageTags(settings);
        var primaryLanguage = cleanTags?.Split(',')[0];
        var activeDevice = deviceFingerprint is { Enabled: true } ? deviceFingerprint : null;
        var checkCleanBrands = sanitizeWebViewBrands || activeDevice is not null;
        var expected = JsonSerializer.Serialize(new
        {
            locale = settings.QaLocale,
            timezone = settings.QaTimezoneId,
            language = primaryLanguage,
            hc = activeDevice?.HardwareConcurrency,
            sw = activeDevice?.ScreenWidth,
            sh = activeDevice?.ScreenHeight,
            cleanBrands = checkCleanBrands
        });
        var expression = "(()=>{const expected=" + expected + ";const actual=Intl.DateTimeFormat().resolvedOptions();" +
            "const langs=Array.isArray(navigator.languages)?navigator.languages:[];" +
            "const ua=String(navigator.userAgent||'');" +
            "const brandsOk=!expected.cleanBrands||(!ua.includes('WebView')&&!ua.includes('Headless')&&!ua.includes('AegisBrowser')&&navigator.webdriver===false&&(!navigator.userAgentData||navigator.userAgentData.brands.every(b=>!String(b.brand||'').includes('WebView')&&!String(b.brand||'').includes('Headless')&&!String(b.brand||'').includes('AegisBrowser'))));" +
            "const localeOk=expected.locale===null||(()=>{const a=Intl.getCanonicalLocales(actual.locale)[0];const e=Intl.getCanonicalLocales(expected.locale)[0];return a===e||a.split('-')[0]===e.split('-')[0];})();" +
            "return brandsOk&&localeOk" +
            "&&(expected.timezone===null||actual.timeZone===Intl.DateTimeFormat('en',{timeZone:expected.timezone}).resolvedOptions().timeZone)" +
            "&&(expected.language===null||(Intl.getCanonicalLocales(navigator.language)[0]===Intl.getCanonicalLocales(expected.language)[0]&&langs.every(l=>typeof l==='string'&&!l.includes(';'))))" +
            "&&(expected.hc===null||navigator.hardwareConcurrency===expected.hc)" +
            "&&(expected.sw===null||(screen.width===expected.sw&&screen.height===expected.sh&&navigator.webdriver===false));})()";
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

    public static IReadOnlyList<(string Method, string Parameters)> MainFrameOverrides(
        QaRegionalSettings settings,
        string? userAgent = null,
        DeviceFingerprintProfile? deviceFingerprint = null,
        int? majorVersion = null,
        bool sanitizeWebViewBrands = false,
        string? liveBrowserVersion = null) =>
        BuildFrameOverrides(
            settings,
            isTopLevelMainFrame: true,
            userAgent,
            deviceFingerprint,
            majorVersion,
            sanitizeWebViewBrands,
            liveBrowserVersion);

    public static IReadOnlyList<(string Method, string Parameters)> SubframeOverrides(
        QaRegionalSettings settings,
        string? userAgent = null,
        DeviceFingerprintProfile? deviceFingerprint = null,
        int? majorVersion = null,
        bool sanitizeWebViewBrands = false,
        string? liveBrowserVersion = null) =>
        BuildFrameOverrides(
            settings,
            isTopLevelMainFrame: false,
            userAgent,
            deviceFingerprint,
            majorVersion,
            sanitizeWebViewBrands,
            liveBrowserVersion);

    private static IReadOnlyList<(string Method, string Parameters)> BuildFrameOverrides(
        QaRegionalSettings settings,
        bool isTopLevelMainFrame,
        string? userAgent,
        DeviceFingerprintProfile? deviceFingerprint,
        int? majorVersion,
        bool sanitizeWebViewBrands,
        string? liveBrowserVersion)
    {
        var calls = RegionalOverrides(settings).ToList();
        var cleanTags = ExtractAcceptLanguageTags(settings);
        var activeFp = deviceFingerprint is { Enabled: true } ? deviceFingerprint : null;

        if (activeFp is not null)
        {
            activeFp.Validate();
            var major = majorVersion ?? DeviceFingerprintProfile.ResolveMajorVersion(liveBrowserVersion ?? userAgent);
            if (isTopLevelMainFrame)
            {
                // Emulation.setAutomationOverride and Emulation.setDeviceMetricsOverride are
                // top-level page-target-only CDP commands; Chromium rejects them on OOPIF subframe targets.
                calls.Add(("Emulation.setAutomationOverride", DeviceFingerprintProtocol.BuildAutomationOverrideJson()));
                calls.Add(("Emulation.setDeviceMetricsOverride", DeviceFingerprintProtocol.BuildDeviceMetricsOverrideJson(activeFp)));
            }
            calls.Add(("Emulation.setHardwareConcurrencyOverride", DeviceFingerprintProtocol.BuildHardwareConcurrencyOverrideJson(activeFp)));
            calls.Add(("Emulation.setUserAgentOverride", DeviceFingerprintProtocol.BuildUserAgentOverrideJson(activeFp, major, cleanTags)));
        }
        else if (sanitizeWebViewBrands || (!string.IsNullOrWhiteSpace(userAgent) && cleanTags is not null))
        {
            var major = majorVersion ?? DeviceFingerprintProfile.ResolveMajorVersion(liveBrowserVersion ?? userAgent);
            if (sanitizeWebViewBrands && isTopLevelMainFrame)
                calls.Add(("Emulation.setAutomationOverride", DeviceFingerprintProtocol.BuildAutomationOverrideJson()));
            calls.Add(("Emulation.setUserAgentOverride", DeviceFingerprintProtocol.BuildCleanDesktopUserAgentOverrideJson(major, liveBrowserVersion, cleanTags)));
        }

        if (settings.QaLatitude is double latitude && settings.QaLongitude is double longitude)
        {
            var accuracy = settings.QaAccuracyMeters is double acc && double.IsFinite(acc) && acc > 0 ? acc : 1.0;
            object geoParams = accuracy == Math.Truncate(accuracy) && accuracy <= int.MaxValue
                ? new { latitude, longitude, accuracy = (int)accuracy }
                : new { latitude, longitude, accuracy };
            calls.Add(("Emulation.setGeolocationOverride", JsonSerializer.Serialize(geoParams)));
        }
        var language = settings.QaAcceptLanguage ?? settings.QaLocale;
        if (language is not null)
        {
            calls.Add(("Network.enable", Empty));
            calls.Add(("Network.setExtraHTTPHeaders", JsonSerializer.Serialize(new { headers = new Dictionary<string, string> { ["Accept-Language"] = language } })));
        }

        if (activeFp is { UsesJsRealmHooks: true })
        {
            var major = majorVersion ?? DeviceFingerprintProfile.ResolveMajorVersion(liveBrowserVersion ?? userAgent);
            var voiceTags = ExtractVoiceLocaleTags(settings);
            calls.Add(("Page.addScriptToExecuteOnDocumentCreated", DeviceFingerprintProtocol.BuildAddScriptParametersJson(activeFp, major, voiceTags)));
            calls.Add(("Fetch.enable", DeviceFingerprintProtocol.FetchEnableWorkerScripts));
        }

        return calls;
    }

    public static IReadOnlyList<(string Method, string Parameters)> WorkerOverrides(
        QaRegionalSettings settings,
        string? userAgent = null,
        DeviceFingerprintProfile? deviceFingerprint = null,
        int? majorVersion = null,
        bool sanitizeWebViewBrands = false,
        string? liveBrowserVersion = null)
    {
        var calls = new List<(string, string)>();
        var cleanTags = ExtractAcceptLanguageTags(settings);
        var activeFp = deviceFingerprint is { Enabled: true } ? deviceFingerprint : null;

        if (settings.QaTimezoneId is { } timezone)
            calls.Add(("Emulation.setTimezoneOverride", JsonSerializer.Serialize(new { timezoneId = timezone })));

        if (activeFp is not null)
        {
            activeFp.Validate();
            var major = majorVersion ?? DeviceFingerprintProfile.ResolveMajorVersion(liveBrowserVersion ?? userAgent);
            calls.Add(("Emulation.setUserAgentOverride", DeviceFingerprintProtocol.BuildUserAgentOverrideJson(activeFp, major, cleanTags)));
            calls.Add(("Emulation.setHardwareConcurrencyOverride", DeviceFingerprintProtocol.BuildHardwareConcurrencyOverrideJson(activeFp)));
        }
        else if (sanitizeWebViewBrands || (!string.IsNullOrWhiteSpace(userAgent) && cleanTags is not null))
        {
            var major = majorVersion ?? DeviceFingerprintProfile.ResolveMajorVersion(liveBrowserVersion ?? userAgent);
            calls.Add(("Emulation.setUserAgentOverride", DeviceFingerprintProtocol.BuildCleanDesktopUserAgentOverrideJson(major, liveBrowserVersion, cleanTags)));
        }

        var language = settings.QaAcceptLanguage ?? settings.QaLocale;
        if (language is not null)
        {
            calls.Add(("Network.enable", Empty));
            calls.Add(("Network.setExtraHTTPHeaders", JsonSerializer.Serialize(new { headers = new Dictionary<string, string> { ["Accept-Language"] = language } })));
        }

        if (activeFp is { UsesJsRealmHooks: true })
        {
            var major = majorVersion ?? DeviceFingerprintProfile.ResolveMajorVersion(liveBrowserVersion ?? userAgent);
            var voiceTags = ExtractVoiceLocaleTags(settings);
            var workerScript = DeviceFingerprintProtocol.BuildWorkerBootstrapScript(activeFp, major, voiceTags);
            calls.Add(("Runtime.evaluate", DeviceFingerprintProtocol.BuildRuntimeEvaluateParametersJson(workerScript)));
        }

        return calls;
    }

    public static async Task ConfigureMainFrameAsync(
        QaRegionalSettings settings,
        Func<string?, string, string, Task> send,
        string? userAgent = null,
        DeviceFingerprintProfile? deviceFingerprint = null,
        int? majorVersion = null,
        bool sanitizeWebViewBrands = false,
        string? liveBrowserVersion = null)
    {
        var calls = MainFrameOverrides(settings, userAgent, deviceFingerprint, majorVersion, sanitizeWebViewBrands, liveBrowserVersion);
        foreach (var (method, parameters) in calls)
            await send(null, method, parameters);
        if (deviceFingerprint is { UsesJsRealmHooks: true })
        {
            var major = majorVersion ?? DeviceFingerprintProfile.ResolveMajorVersion(liveBrowserVersion ?? userAgent);
            var voiceTags = ExtractVoiceLocaleTags(settings);
            var currentDocScript = DeviceFingerprintProtocol.BuildWindowBootstrapScript(deviceFingerprint, major, voiceTags);
            await send(null, "Runtime.evaluate", DeviceFingerprintProtocol.BuildRuntimeEvaluateParametersJson(currentDocScript));
        }
        if (calls.Count > 0)
            await send(null, "Target.setAutoAttach", AutoAttach);
    }

    public static async Task ConfigureAttachedTargetAsync(
        QaRegionalSettings settings,
        string sessionId,
        string targetType,
        bool waitingForDebugger,
        Func<string?, string, string, Task> send,
        string? userAgent = null,
        DeviceFingerprintProfile? deviceFingerprint = null,
        int? majorVersion = null,
        bool sanitizeWebViewBrands = false,
        string? liveBrowserVersion = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) throw new InvalidDataException("Missing attached target session.");
        // A pre-existing worker has already executed and cannot satisfy the
        // before-script emulation contract. Keep the view from using it.
        if ((targetType is "worker" or "shared_worker") && !waitingForDebugger)
            throw new InvalidOperationException("A worker was already running before regional QA attachment.");

        if (targetType == "service_worker")
        {
            // Browser-side ServiceWorkerDevToolsAgentHost attaches at pid=0 before the worker thread starts;
            // Fetch.enable is browser-process safe at pid=0 and allows injecting the deterministic worker bootstrap
            // into the serviceworker script response before line 1 executes.
            if (deviceFingerprint is { UsesJsRealmHooks: true })
                await send(sessionId, "Fetch.enable", DeviceFingerprintProtocol.FetchEnableWorkerScripts);
            await send(sessionId, "Target.setAutoAttach", AutoAttach);
            if (waitingForDebugger)
                await send(sessionId, "Runtime.runIfWaitingForDebugger", Empty);
            return;
        }

        var isWorker = targetType is "worker" or "shared_worker";
        var isFrame = targetType is "iframe" or "page";
        if (!isWorker && !isFrame)
        {
            // Non-frame, non-worker targets (such as auction_worklet, shared_storage_worklet, or "other")
            // do not support Emulation/Page domains; resume cleanly if paused so page loads never stall.
            if (waitingForDebugger)
                await send(sessionId, "Runtime.runIfWaitingForDebugger", Empty);
            return;
        }

        var overrides = isWorker
            ? WorkerOverrides(settings, userAgent, deviceFingerprint, majorVersion, sanitizeWebViewBrands, liveBrowserVersion)
            : (targetType == "page"
                ? MainFrameOverrides(settings, userAgent, deviceFingerprint, majorVersion, sanitizeWebViewBrands, liveBrowserVersion)
                : SubframeOverrides(settings, userAgent, deviceFingerprint, majorVersion, sanitizeWebViewBrands, liveBrowserVersion));

        foreach (var (method, parameters) in overrides)
            await send(sessionId, method, parameters);

        if (!isWorker && deviceFingerprint is { UsesJsRealmHooks: true })
        {
            var major = majorVersion ?? DeviceFingerprintProfile.ResolveMajorVersion(liveBrowserVersion ?? userAgent);
            var voiceTags = ExtractVoiceLocaleTags(settings);
            var frameScript = DeviceFingerprintProtocol.BuildWindowBootstrapScript(deviceFingerprint, major, voiceTags);
            await send(sessionId, "Runtime.evaluate", DeviceFingerprintProtocol.BuildRuntimeEvaluateParametersJson(frameScript));
        }

        await send(sessionId, "Target.setAutoAttach", AutoAttach);
        if (waitingForDebugger)
            await send(sessionId, "Runtime.runIfWaitingForDebugger", Empty);
    }
}
