using System.Buffers.Text;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AegisBrowser.Core;

public enum ProxyTransportOutcome
{
    Connected, AuthenticationFailed, MissingCredentials, NameResolutionFailed, ConnectionFailed,
    TimedOut, TlsFailed, EndpointOrProxyFailed, Unsupported, Inconclusive, Canceled
}

/// <summary>A .NET transport observation, never a claim about OS containment.</summary>
public sealed record ProxyTransportResult(ProxyProtocol Protocol, ProxyTransportOutcome Outcome, DateTimeOffset TestedUtc,
    TimeSpan Elapsed, string? ReportedIp, string Detail);

public sealed record ProxyGeoLocationResult(
    ProxyProtocol Protocol,
    ProxyTransportOutcome Outcome,
    DateTimeOffset TestedUtc,
    TimeSpan Elapsed,
    string? ReportedIp,
    string? CountryCode,
    QaRegionalSettings? RegionalSettings,
    string Detail);

public interface IProxyTransportTester
{
    Task<ProxyTransportResult> TestAsync(ProxyDraft draft, ProxyCredentials? credentials, string endpoint, CancellationToken cancellation);
}

public interface IProxyGeoResolver
{
    Task<ProxyGeoLocationResult> ResolveGeoAsync(
        ProxyDraft draft,
        ProxyCredentials? credentials,
        string? customEndpoint,
        CancellationToken cancellation);
}

public enum PreflightCheckSeverity
{
    Pass = 0,
    Warn = 1,
    Fail = 2
}

public sealed record PreflightFinding(
    PreflightCheckSeverity Severity,
    string Category,
    string Message);

public sealed record ProxyHeaderEchoResult(
    ProxyProtocol Protocol,
    ProxyTransportOutcome Outcome,
    DateTimeOffset TestedUtc,
    TimeSpan Elapsed,
    IReadOnlyDictionary<string, string> ObservedHeaders,
    IReadOnlyList<string> LeakedProxyHeaders,
    string Detail);

public sealed record ProxyLeakLatencyReport(
    PreflightCheckSeverity OverallSeverity,
    string ProfileSlug,
    string? ExitIp,
    string? ProxyCountryCode,
    string? ProxyTimezoneId,
    int? RoundTripLatencyMs,
    string? BrowserTimezoneId,
    string? BrowserLocale,
    string? BrowserCountryCode,
    IReadOnlyList<string> LeakedHeaders,
    IReadOnlyList<PreflightFinding> Findings,
    string StatusBarBadgeText,
    string SummaryHeadline);

public interface IProxyHeaderEchoProbe
{
    Task<ProxyHeaderEchoResult> ProbeHeadersAsync(
        ProxyDraft draft,
        ProxyCredentials? credentials,
        string? customEchoEndpoint,
        CancellationToken cancellation);
}

/// <summary>Evaluates proxy header anonymity, Regional QA country/timezone alignment, RTT latency, and profile hygiene.</summary>
public static class ProxyPreflightLeakEvaluator
{
    public const int DefaultHighLatencyThresholdMs = 180;

    public static readonly string[] SuspiciousProxyLeakHeaders =
    [
        "Via",
        "X-Forwarded-For",
        "Proxy-Connection",
        "Forwarded",
        "X-Real-IP",
        "Client-IP",
        "X-Proxy-Id"
    ];

    public static bool IsSuspiciousProxyLeakHeader(string? headerName)
    {
        if (string.IsNullOrWhiteSpace(headerName))
            return false;
        var trimmed = headerName.Trim();
        foreach (var candidate in SuspiciousProxyLeakHeaders)
        {
            if (trimmed.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static bool TryParseHeaderEchoResponse(
        ReadOnlySpan<byte> utf8Body,
        out IReadOnlyDictionary<string, string> observedHeaders,
        out IReadOnlyList<string> leakedProxyHeaders,
        out string error)
    {
        var headersDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var leakedList = new List<string>();
        observedHeaders = headersDict;
        leakedProxyHeaders = leakedList;
        error = "";

        try
        {
            var text = Encoding.UTF8.GetString(utf8Body).Trim();
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 8 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "Header echo endpoint did not return a JSON object.";
                return false;
            }

            var targetObj = doc.RootElement;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name.Equals("headers", StringComparison.OrdinalIgnoreCase) &&
                    prop.Value.ValueKind == JsonValueKind.Object)
                {
                    targetObj = prop.Value;
                    break;
                }
            }

            foreach (var prop in targetObj.EnumerateObject())
            {
                string? val = prop.Value.ValueKind switch
                {
                    JsonValueKind.String => prop.Value.GetString(),
                    JsonValueKind.Array => string.Join(", ", prop.Value.EnumerateArray()
                        .Where(x => x.ValueKind == JsonValueKind.String)
                        .Select(x => x.GetString())),
                    _ => null
                };
                if (val is null)
                    continue;
                headersDict[prop.Name] = val;
                if (IsSuspiciousProxyLeakHeader(prop.Name) &&
                    !leakedList.Contains(prop.Name, StringComparer.OrdinalIgnoreCase))
                {
                    leakedList.Add(prop.Name);
                }
            }

            leakedList.Sort(StringComparer.OrdinalIgnoreCase);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
        {
            error = "Header echo endpoint did not return valid JSON metadata.";
            return false;
        }
    }

    public static ProxyLeakLatencyReport Evaluate(
        string profileSlug,
        ProfileProxyStatus proxyStatus,
        ProxyDraft? savedProxyDraft,
        QaRegionalSettings activeQaSettings,
        ProxyGeoLocationResult? geoResult,
        ProxyHeaderEchoResult? headerResult,
        int highLatencyThresholdMs = DefaultHighLatencyThresholdMs)
    {
        ArgumentNullException.ThrowIfNull(proxyStatus);
        ArgumentNullException.ThrowIfNull(activeQaSettings);

        var slug = string.IsNullOrWhiteSpace(profileSlug) ? "default" : profileSlug.Trim();
        var findings = new List<PreflightFinding>();
        string? exitIp = geoResult?.ReportedIp;
        string? proxyCountry = !string.IsNullOrWhiteSpace(geoResult?.CountryCode)
            ? geoResult!.CountryCode!.Trim().ToUpperInvariant()
            : ProxyGeoMapper.ExtractCountryFromLocale(geoResult?.RegionalSettings?.QaLocale);
        string? proxyTz = geoResult?.RegionalSettings?.QaTimezoneId;
        string? browserTz = activeQaSettings.QaTimezoneId;
        string? browserLocale = activeQaSettings.QaLocale;
        string? browserCountry = ProxyGeoMapper.ExtractCountryFromLocale(browserLocale);
        int? rttMs = null;
        var leakedHeaders = headerResult?.LeakedProxyHeaders ?? Array.Empty<string>();

        var hasConfiguredProxy = (savedProxyDraft is not null && savedProxyDraft.Protocol != ProxyProtocol.Direct) ||
                                 proxyStatus.IsActiveProxy ||
                                 proxyStatus.IsFailClosed;

        if (!hasConfiguredProxy)
        {
            findings.Add(new PreflightFinding(
                PreflightCheckSeverity.Fail,
                "Proxy",
                "FAIL: No active proxy configured — direct connection exposes local ISP IP"));
        }
        else if (proxyStatus.IsFailClosed)
        {
            findings.Add(new PreflightFinding(
                PreflightCheckSeverity.Fail,
                "Proxy",
                $"FAIL: Proxy is in fail-closed state ({proxyStatus.ErrorMessage ?? "traffic blocked"})"));
        }
        else if (geoResult is null || geoResult.Outcome != ProxyTransportOutcome.Connected)
        {
            findings.Add(new PreflightFinding(
                PreflightCheckSeverity.Fail,
                "Proxy",
                $"FAIL: Proxy exit probe failed ({geoResult?.Detail ?? "proxy unreachable"})"));
        }
        else
        {
            var measuredMs = (int)Math.Max(1, Math.Round(geoResult.Elapsed.TotalMilliseconds));
            rttMs = measuredMs;
            if (measuredMs > highLatencyThresholdMs)
            {
                findings.Add(new PreflightFinding(
                    PreflightCheckSeverity.Warn,
                    "Latency",
                    $"WARN: High RTT (>180ms) — consider a same-country VPS/RDP (observed {measuredMs} ms via {exitIp ?? "proxy"})"));
            }
            else
            {
                findings.Add(new PreflightFinding(
                    PreflightCheckSeverity.Pass,
                    "Latency",
                    $"PASS: Exit IP {exitIp ?? "verified"} ({proxyCountry ?? "??"}) • RTT {measuredMs} ms (<={highLatencyThresholdMs} ms)"));
            }
        }

        if (hasConfiguredProxy)
        {
            if (leakedHeaders.Count > 0)
            {
                findings.Add(new PreflightFinding(
                    PreflightCheckSeverity.Fail,
                    "Headers",
                    $"FAIL: Upstream proxy exposes Via/X-Forwarded-For ({string.Join(", ", leakedHeaders)})"));
            }
            else if (headerResult is { Outcome: ProxyTransportOutcome.Connected })
            {
                findings.Add(new PreflightFinding(
                    PreflightCheckSeverity.Pass,
                    "Headers",
                    "PASS: Outbound headers clean (zero Via, X-Forwarded-For, or Proxy-Connection headers)"));
            }
            else if (headerResult is not null && geoResult is { Outcome: ProxyTransportOutcome.Connected })
            {
                findings.Add(new PreflightFinding(
                    PreflightCheckSeverity.Warn,
                    "Headers",
                    $"WARN: Header echo check inconclusive ({headerResult.Detail})"));
            }
        }

        if (geoResult is { Outcome: ProxyTransportOutcome.Connected })
        {
            var countryMatches = !string.IsNullOrWhiteSpace(proxyCountry) &&
                                 !string.IsNullOrWhiteSpace(browserCountry) &&
                                 string.Equals(proxyCountry, browserCountry, StringComparison.OrdinalIgnoreCase);
            var timezoneMatches = !string.IsNullOrWhiteSpace(browserTz) &&
                                  (string.IsNullOrWhiteSpace(proxyTz) ||
                                   string.Equals(proxyTz, browserTz, StringComparison.OrdinalIgnoreCase));

            if (!countryMatches || !timezoneMatches || string.IsNullOrWhiteSpace(browserLocale))
            {
                findings.Add(new PreflightFinding(
                    PreflightCheckSeverity.Fail,
                    "Region",
                    $"FAIL: Proxy country != browser region (proxy={proxyCountry ?? "??"}/{proxyTz ?? "??"}, browser={browserCountry ?? "OS-default"}/{browserTz ?? "OS-default"}/{browserLocale ?? "OS-default"})"));
            }
            else
            {
                findings.Add(new PreflightFinding(
                    PreflightCheckSeverity.Pass,
                    "Region",
                    $"PASS: Browser Regional QA aligned ({browserTz} • {browserLocale} matches {proxyCountry})"));
            }
        }

        if (string.Equals(slug, "default", StringComparison.OrdinalIgnoreCase))
        {
            findings.Add(new PreflightFinding(
                PreflightCheckSeverity.Warn,
                "Profile",
                "WARN: Using default profile — clone a fresh profile before opening surveys"));
        }
        else
        {
            findings.Add(new PreflightFinding(
                PreflightCheckSeverity.Pass,
                "Profile",
                $"PASS: Dedicated profile '{slug}' isolated from default storage"));
        }

        var overall = findings.Any(f => f.Severity == PreflightCheckSeverity.Fail)
            ? PreflightCheckSeverity.Fail
            : (findings.Any(f => f.Severity == PreflightCheckSeverity.Warn)
                ? PreflightCheckSeverity.Warn
                : PreflightCheckSeverity.Pass);

        var ipShort = !string.IsNullOrWhiteSpace(exitIp)
            ? (!string.IsNullOrWhiteSpace(proxyCountry) ? $"{exitIp} {proxyCountry}" : exitIp)
            : (proxyCountry ?? "proxy");
        var rttShort = rttMs.HasValue ? $", {rttMs.Value}ms" : "";
        var badge = overall switch
        {
            PreflightCheckSeverity.Pass => $"Pre-flight: PASS ({ipShort}{rttShort}) |",
            PreflightCheckSeverity.Warn => $"Pre-flight: WARN ({ipShort}{rttShort}) |",
            _ => "Pre-flight: FAIL (leak/mismatch) |"
        };
        var headline = overall switch
        {
            PreflightCheckSeverity.Pass => "PASS — Proxy anonymity, region alignment, and latency passed.",
            PreflightCheckSeverity.Warn => "WARN — Passed leak checks with hygiene or latency warnings.",
            _ => "FAIL — Security leak, proxy error, or region mismatch detected."
        };

        return new ProxyLeakLatencyReport(
            overall,
            slug,
            exitIp,
            proxyCountry,
            proxyTz,
            rttMs,
            browserTz,
            browserLocale,
            browserCountry,
            leakedHeaders,
            findings,
            badge,
            headline);
    }
}

/// <summary>Maps IP geolocation JSON payloads to validated QaRegionalSettings without external SDK dependencies.</summary>
public static class ProxyGeoMapper
{
    private static readonly Dictionary<string, string> PrimaryLocaleByCountry = new(StringComparer.OrdinalIgnoreCase)
    {
        ["US"] = "en-US", ["GB"] = "en-GB", ["CA"] = "en-CA", ["AU"] = "en-AU", ["NZ"] = "en-NZ", ["IE"] = "en-IE",
        ["DE"] = "de-DE", ["AT"] = "de-AT", ["CH"] = "de-CH", ["FR"] = "fr-FR", ["BE"] = "nl-BE", ["NL"] = "nl-NL",
        ["ES"] = "es-ES", ["MX"] = "es-MX", ["AR"] = "es-AR", ["CO"] = "es-CO", ["CL"] = "es-CL", ["PE"] = "es-PE",
        ["PT"] = "pt-PT", ["BR"] = "pt-BR", ["IT"] = "it-IT", ["RS"] = "sr-Latn-RS", ["HR"] = "hr-HR", ["SI"] = "sl-SI",
        ["BA"] = "bs-Latn-BA", ["BG"] = "bg-BG", ["RO"] = "ro-RO", ["HU"] = "hu-HU", ["PL"] = "pl-PL", ["CZ"] = "cs-CZ",
        ["SK"] = "sk-SK", ["UA"] = "uk-UA", ["GR"] = "el-GR", ["TR"] = "tr-TR", ["SE"] = "sv-SE", ["NO"] = "nb-NO",
        ["DK"] = "da-DK", ["FI"] = "fi-FI", ["IS"] = "is-IS", ["EE"] = "et-EE", ["LV"] = "lv-LV", ["LT"] = "lt-LT",
        ["JP"] = "ja-JP", ["KR"] = "ko-KR", ["CN"] = "zh-CN", ["TW"] = "zh-TW", ["HK"] = "zh-HK", ["SG"] = "en-SG",
        ["IN"] = "en-IN", ["PH"] = "en-PH", ["MY"] = "ms-MY", ["ID"] = "id-ID", ["TH"] = "th-TH", ["VN"] = "vi-VN",
        ["IL"] = "he-IL", ["AE"] = "ar-AE", ["SA"] = "ar-SA", ["EG"] = "ar-EG", ["ZA"] = "en-ZA"
    };

    private static readonly Dictionary<string, string> FallbackCountryByTimezone = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Europe/Belgrade"] = "RS", ["America/New_York"] = "US", ["America/Chicago"] = "US",
        ["America/Denver"] = "US", ["America/Los_Angeles"] = "US", ["America/Phoenix"] = "US",
        ["America/Anchorage"] = "US", ["Pacific/Honolulu"] = "US", ["Europe/London"] = "GB",
        ["Europe/Berlin"] = "DE", ["Europe/Paris"] = "FR", ["Europe/Amsterdam"] = "NL",
        ["Europe/Madrid"] = "ES", ["Europe/Rome"] = "IT", ["Europe/Warsaw"] = "PL",
        ["Europe/Prague"] = "CZ", ["Europe/Bucharest"] = "RO", ["Europe/Zurich"] = "CH",
        ["Europe/Vienna"] = "AT", ["Europe/Stockholm"] = "SE", ["Asia/Tokyo"] = "JP",
        ["Asia/Seoul"] = "KR", ["Asia/Singapore"] = "SG", ["Asia/Kolkata"] = "IN",
        ["Australia/Sydney"] = "AU", ["America/Toronto"] = "CA", ["America/Sao_Paulo"] = "BR"
    };

    private static readonly Dictionary<string, (double Latitude, double Longitude)> FallbackCoordinatesByTimezone = new(StringComparer.OrdinalIgnoreCase)
    {
        ["America/New_York"] = (40.7128, -74.0060),
        ["America/Chicago"] = (41.8781, -87.6298),
        ["America/Denver"] = (39.7392, -104.9903),
        ["America/Phoenix"] = (33.4484, -112.0740),
        ["America/Los_Angeles"] = (34.0522, -118.2437),
        ["America/Anchorage"] = (61.2181, -149.9003),
        ["Pacific/Honolulu"] = (21.3069, -157.8583),
        ["Europe/Belgrade"] = (44.7866, 20.4489),
        ["Europe/London"] = (51.5074, -0.1278),
        ["Europe/Berlin"] = (52.5200, 13.4050),
        ["Europe/Paris"] = (48.8566, 2.3522),
        ["Europe/Amsterdam"] = (52.3676, 4.9041),
        ["Europe/Madrid"] = (40.4168, -3.7038),
        ["Europe/Rome"] = (41.9028, 12.4964),
        ["Europe/Warsaw"] = (52.2297, 21.0122),
        ["Europe/Prague"] = (50.0755, 14.4378),
        ["Europe/Bucharest"] = (44.4268, 26.1025),
        ["Europe/Zurich"] = (47.3769, 8.5417),
        ["Europe/Vienna"] = (48.2082, 16.3738),
        ["Europe/Stockholm"] = (59.3293, 18.0686),
        ["Asia/Tokyo"] = (35.6762, 139.6503),
        ["Asia/Seoul"] = (37.5665, 126.9780),
        ["Asia/Singapore"] = (1.3521, 103.8198),
        ["Asia/Kolkata"] = (28.6139, 77.2090),
        ["Australia/Sydney"] = (-33.8688, 151.2093),
        ["America/Toronto"] = (43.6532, -79.3832),
        ["America/Sao_Paulo"] = (-23.5505, -46.6333)
    };

    public static bool TryParseGeoResponse(
        ReadOnlySpan<byte> utf8Body,
        out string? reportedIp,
        out string? countryCode,
        out QaRegionalSettings? regionalSettings,
        out string error)
    {
        reportedIp = null;
        countryCode = null;
        regionalSettings = null;
        error = "";

        try
        {
            var text = Encoding.UTF8.GetString(utf8Body).Trim();
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 8 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "Geolocation endpoint did not return a JSON object.";
                return false;
            }

            var root = doc.RootElement;
            if (TryGetBool(root, "success", out var okFlag) && !okFlag)
            {
                error = TryGetString(root, "message") ?? "Geolocation lookup failed.";
                return false;
            }

            var rawIp = TryGetString(root, "ip") ?? TryGetString(root, "query") ?? TryGetString(root, "ipAddress");
            if (!string.IsNullOrWhiteSpace(rawIp) && IPAddress.TryParse(rawIp.Trim(), out var parsedIp))
                reportedIp = parsedIp.ToString();

            string? tz = null;
            if (TryGetPropertyIgnoreCase(root, "timezone", out var tzProp))
            {
                if (tzProp.ValueKind == JsonValueKind.String)
                    tz = tzProp.GetString();
                else if (tzProp.ValueKind == JsonValueKind.Object)
                    tz = TryGetString(tzProp, "id") ?? TryGetString(tzProp, "name");
            }
            tz ??= TryGetString(root, "time_zone") ?? TryGetString(root, "timeZone");

            var cc = TryGetString(root, "country_code") ?? TryGetString(root, "countryCode");
            if (string.IsNullOrWhiteSpace(cc))
            {
                var maybeCountry = TryGetString(root, "country");
                if (maybeCountry is { Length: 2 } && maybeCountry.All(char.IsAsciiLetter))
                    cc = maybeCountry;
            }
            if (!string.IsNullOrWhiteSpace(cc))
                countryCode = cc.Trim().ToUpperInvariant();

            var rawLangs = TryGetString(root, "locale") ?? TryGetString(root, "languages");
            double? lat = TryGetDouble(root, "latitude") ?? TryGetDouble(root, "lat");
            double? lon = TryGetDouble(root, "longitude") ?? TryGetDouble(root, "lon") ?? TryGetDouble(root, "lng");

            if ((!lat.HasValue || !lon.HasValue) &&
                TryGetPropertyIgnoreCase(root, "location", out var locObj) &&
                locObj.ValueKind == JsonValueKind.Object)
            {
                lat ??= TryGetDouble(locObj, "latitude") ?? TryGetDouble(locObj, "lat");
                lon ??= TryGetDouble(locObj, "longitude") ?? TryGetDouble(locObj, "lon") ?? TryGetDouble(locObj, "lng");
                tz ??= TryGetString(locObj, "time_zone") ?? TryGetString(locObj, "timezone") ?? TryGetString(locObj, "timeZone");
            }

            if ((!lat.HasValue || !lon.HasValue) && TryGetString(root, "loc") is { } locCsv)
            {
                var locParts = locCsv.Split(',', StringSplitOptions.TrimEntries);
                if (locParts.Length == 2 &&
                    double.TryParse(locParts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedLat) &&
                    double.TryParse(locParts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedLon))
                {
                    lat = parsedLat;
                    lon = parsedLon;
                }
            }

            var accuracyMeters = ExtractAccuracyMeters(root);
            regionalSettings = BuildRegionalSettings(tz, countryCode, rawLangs, lat, lon, accuracyMeters);
            countryCode ??= ExtractCountryFromLocale(regionalSettings.QaLocale);
            return true;
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return false;
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
        {
            error = "Geolocation endpoint did not return valid JSON metadata.";
            return false;
        }
    }

    public static QaRegionalSettings BuildRegionalSettings(
        string? timezoneId,
        string? countryCode,
        string? rawLocaleOrLanguages = null,
        double? latitude = null,
        double? longitude = null,
        double? accuracyMeters = null)
    {
        var tz = timezoneId?.Trim();
        if (string.IsNullOrWhiteSpace(tz) || tz.Length > 128 || !TimeZoneInfo.TryConvertIanaIdToWindowsId(tz, out _))
            throw new ArgumentException("Geolocation response did not contain a valid IANA time zone.");

        var cc = !string.IsNullOrWhiteSpace(countryCode) && countryCode.Trim().Length == 2 && countryCode.Trim().All(char.IsAsciiLetter)
            ? countryCode.Trim().ToUpperInvariant()
            : (FallbackCountryByTimezone.TryGetValue(tz, out var inferredCc) ? inferredCc : null);

        var locale = ResolveLocale(cc, rawLocaleOrLanguages);
        var primaryLang = locale.Split('-')[0].ToLowerInvariant();
        var acceptLang = string.Equals(locale, primaryLang, StringComparison.OrdinalIgnoreCase)
            ? locale
            : $"{locale},{primaryLang};q=0.9";

        double? validLat = null;
        double? validLon = null;
        if (latitude is double la && longitude is double lo &&
            double.IsFinite(la) && double.IsFinite(lo) &&
            la is >= -90 and <= 90 && lo is >= -180 and <= 180)
        {
            validLat = Math.Round(la, 4);
            validLon = Math.Round(lo, 4);
        }
        else if (!latitude.HasValue && !longitude.HasValue &&
                 FallbackCoordinatesByTimezone.TryGetValue(tz, out var fallbackCoords))
        {
            validLat = fallbackCoords.Latitude;
            validLon = fallbackCoords.Longitude;
        }

        double? validAccuracy = null;
        if (validLat.HasValue && validLon.HasValue)
        {
            var rawAcc = accuracyMeters is double acc && double.IsFinite(acc) && acc > 0
                ? Math.Clamp(acc, 10.0, 250_000.0)
                : QaRegionalSettings.DefaultSyncedAccuracyMeters;
            validAccuracy = Math.Round(rawAcc, 1);
        }

        var settings = new QaRegionalSettings
        {
            QaTimezoneId = tz,
            QaLocale = locale,
            QaAcceptLanguage = acceptLang,
            QaLatitude = validLat,
            QaLongitude = validLon,
            QaAccuracyMeters = validAccuracy
        };
        settings.Validate();
        return settings;
    }

    public static bool NeedsRegionalSyncUpdate(
        QaRegionalSettings current,
        QaRegionalSettings synced,
        string? syncedCountryCode = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(synced);

        if (!string.Equals(current.QaTimezoneId, synced.QaTimezoneId, StringComparison.OrdinalIgnoreCase))
            return true;

        var currentCountry = ExtractCountryFromLocale(current.QaLocale);
        var targetCountry = !string.IsNullOrWhiteSpace(syncedCountryCode)
            ? syncedCountryCode.Trim().ToUpperInvariant()
            : ExtractCountryFromLocale(synced.QaLocale);
        if (string.IsNullOrEmpty(currentCountry) ||
            (!string.IsNullOrEmpty(targetCountry) && !string.Equals(currentCountry, targetCountry, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(current.QaLocale) || string.IsNullOrWhiteSpace(current.QaAcceptLanguage))
            return true;

        if (synced.QaLatitude is double sLat && synced.QaLongitude is double sLon)
        {
            if (current.QaLatitude is not double cLat || current.QaLongitude is not double cLon)
                return true;
            if (Math.Abs(cLat - sLat) > 0.25 || Math.Abs(cLon - sLon) > 0.25)
                return true;
            if (!current.QaAccuracyMeters.HasValue)
                return true;
        }

        return false;
    }

    private static string ResolveLocale(string? countryCode, string? rawLocaleOrLanguages)
    {
        if (!string.IsNullOrWhiteSpace(rawLocaleOrLanguages))
        {
            foreach (var token in rawLocaleOrLanguages.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var candidate = token.Split(';')[0].Trim().Replace('_', '-');
                if (candidate.Contains('-', StringComparison.Ordinal) && TryValidateCulture(candidate, out var validExplicit))
                    return validExplicit;
            }
        }

        if (countryCode is not null)
        {
            if (string.Equals(countryCode, "RS", StringComparison.OrdinalIgnoreCase) && TryValidateCulture("sr-RS", out var srRs))
                return srRs;

            if (PrimaryLocaleByCountry.TryGetValue(countryCode, out var mapped) && TryValidateCulture(mapped, out var validMapped))
                return validMapped;

            var suffix = "-" + countryCode;
            var match = CultureInfo.GetCultures(CultureTypes.SpecificCultures)
                .Select(c => c.Name)
                .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && TryValidateCulture(n, out _));
            if (match is not null && TryValidateCulture(match, out var validDynamic))
                return validDynamic;
        }

        if (!string.IsNullOrWhiteSpace(rawLocaleOrLanguages))
        {
            var first = rawLocaleOrLanguages.Split(',')[0].Split(';')[0].Trim().Replace('_', '-');
            if (TryValidateCulture(first, out var fallbackExplicit))
                return fallbackExplicit;
        }

        return "en-US";
    }

    private static bool TryValidateCulture(string candidate, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(candidate) || candidate.Length > 85)
            return false;
        try
        {
            var ci = CultureInfo.GetCultureInfo(candidate);
            normalized = string.IsNullOrWhiteSpace(ci.Name) ? candidate : ci.Name;
            var probe = new QaRegionalSettings { QaLocale = normalized };
            probe.Validate();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string? ExtractCountryFromLocale(string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale)) return null;
        var parts = locale.Split('-');
        for (var i = parts.Length - 1; i >= 1; i--)
        {
            if (parts[i].Length == 2 && parts[i].All(char.IsAsciiLetter))
                return parts[i].ToUpperInvariant();
        }
        return null;
    }

    private static double? ExtractAccuracyMeters(JsonElement root)
    {
        var directMeters = TryGetDouble(root, "accuracy_meters") ?? TryGetDouble(root, "accuracyMeters") ?? TryGetDouble(root, "accuracy");
        if (directMeters is double dm && double.IsFinite(dm) && dm > 0)
            return dm;

        var radiusKm = TryGetDouble(root, "accuracy_radius") ?? TryGetDouble(root, "accuracyRadius");
        if (radiusKm is double rk && double.IsFinite(rk) && rk > 0)
            return rk <= 500 ? rk * 1000.0 : rk;

        if (TryGetPropertyIgnoreCase(root, "location", out var locObj) && locObj.ValueKind == JsonValueKind.Object)
        {
            var locMeters = TryGetDouble(locObj, "accuracy_meters") ?? TryGetDouble(locObj, "accuracyMeters") ?? TryGetDouble(locObj, "accuracy");
            if (locMeters is double lm && double.IsFinite(lm) && lm > 0)
                return lm;
            var locRadiusKm = TryGetDouble(locObj, "accuracy_radius") ?? TryGetDouble(locObj, "accuracyRadius");
            if (locRadiusKm is double lrk && double.IsFinite(lrk) && lrk > 0)
                return lrk <= 500 ? lrk * 1000.0 : lrk;
        }

        return null;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string? TryGetString(JsonElement obj, string name) =>
        TryGetPropertyIgnoreCase(obj, name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool TryGetBool(JsonElement obj, string name, out bool result)
    {
        if (TryGetPropertyIgnoreCase(obj, name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            result = v.GetBoolean();
            return true;
        }
        result = false;
        return false;
    }

    private static double? TryGetDouble(JsonElement obj, string name)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) return d;
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return null;
    }
}

/// <summary>Opt-in preflight testing HTTP, HTTPS and SOCKS5h proxy endpoints directly and reporting exact HTTP/SOCKS status.</summary>
public sealed class ProxyTransportTester : IProxyTransportTester, IProxyGeoResolver, IProxyHeaderEchoProbe
{
    public const string DefaultGeoEndpoint = "https://ipwho.is/";
    public const string DefaultHeadersEchoEndpoint = "https://httpbin.org/headers";
    private const int MaxResponseBytes = 4096;
    private const int MaxHeaderEchoResponseBytes = 8192;
    private const int MaxHeaderBytes = 16 * 1024;
    private const int MaxHeaderLines = 64;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly TimeSpan timeout;

    public ProxyTransportTester(TimeSpan? timeout = null)
    {
        this.timeout = timeout ?? TimeSpan.FromSeconds(15);
        if (this.timeout <= TimeSpan.Zero || this.timeout > TimeSpan.FromSeconds(60))
            throw new ArgumentOutOfRangeException(nameof(timeout), "Diagnostic timeout must be positive and at most 60 seconds.");
    }

    public async Task<ProxyTransportResult> TestAsync(ProxyDraft draft, ProxyCredentials? credentials, string endpoint, CancellationToken cancellation)
    {
        ProxyValidation.Validate(draft);
        var destination = ValidateEndpoint(endpoint);
        var timer = Stopwatch.StartNew();
        ProxyTransportResult Finish(ProxyTransportOutcome outcome, string detail, string? ip = null) =>
            new(draft.Protocol, outcome, DateTimeOffset.UtcNow, timer.Elapsed, ip, detail);

        if (draft.Protocol == ProxyProtocol.Direct)
            return Finish(ProxyTransportOutcome.Unsupported, "Browser-default networking is not tested by this proxy preflight.");
        if (draft.AuthenticationRequired && credentials is null)
            return Finish(ProxyTransportOutcome.MissingCredentials, "The proxy credentials are unavailable.");
        if (!draft.AuthenticationRequired && credentials is not null)
            throw new ArgumentException("Credentials were supplied for an unauthenticated proxy.");
        if (credentials is not null)
            ProxyValidation.ValidateCredentialsForProtocol(draft.Protocol, credentials);

        var destinationHost = destination.IdnHost.Trim('[', ']');
        if (string.Equals(draft.Host, destinationHost, StringComparison.OrdinalIgnoreCase) && draft.Port == destination.Port)
            throw new ArgumentException("The diagnostic endpoint must differ from the proxy endpoint.");

        if (cancellation.IsCancellationRequested)
            return Finish(ProxyTransportOutcome.Canceled, "The diagnostic was canceled.");

        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        bounded.CancelAfter(timeout);

        try
        {
            var proxyAddress = await ResolveProxyAddressAsync(draft.Host, bounded.Token).ConfigureAwait(false);
            using var tcp = new TcpClient(proxyAddress.AddressFamily);
            await tcp.ConnectAsync(proxyAddress, draft.Port, bounded.Token).ConfigureAwait(false);
            using var proxyTls = draft.Protocol == ProxyProtocol.Https ? new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false) : null;
            if (proxyTls is not null)
            {
                await proxyTls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = draft.Host
                }, bounded.Token).ConfigureAwait(false);
            }
            Stream proxyStream = proxyTls is null ? tcp.GetStream() : proxyTls;

            if (draft.Protocol == ProxyProtocol.Socks5)
            {
                var socksHandshake = await NegotiateSocks5ConnectAsync(proxyStream, destinationHost, destination.Port, credentials, bounded.Token).ConfigureAwait(false);
                if (socksHandshake.Outcome != ProxyTransportOutcome.Connected)
                    return Finish(socksHandshake.Outcome, socksHandshake.Detail);

                using var targetTls = destination.Scheme == Uri.UriSchemeHttps
                    ? new SslStream(proxyStream, leaveInnerStreamOpen: false)
                    : null;
                if (targetTls is not null)
                {
                    await targetTls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                    {
                        TargetHost = destinationHost
                    }, bounded.Token).ConfigureAwait(false);
                }
                Stream targetStream = targetTls is null ? proxyStream : targetTls;
                var originRequest = Encoding.ASCII.GetBytes(
                    $"GET {destination.PathAndQuery} HTTP/1.1\r\nHost: {FormatHostHeader(destination)}\r\nConnection: close\r\n\r\n");
                await targetStream.WriteAsync(originRequest, bounded.Token).ConfigureAwait(false);
                return await ReadDiagnosticHttpResponseAsync(targetStream, "SOCKS5h 0x00 Succeeded; ", allow407AsProxyAuth: false, Finish, bounded.Token).ConfigureAwait(false);
            }

            if (destination.Scheme == Uri.UriSchemeHttp)
            {
                var baseRequest = $"GET {destination.AbsoluteUri} HTTP/1.1\r\nHost: {FormatHostHeader(destination)}\r\nConnection: close\r\n\r\n";
                var requestBytes = BuildHttpProxyRequest(baseRequest, credentials);
                try { await proxyStream.WriteAsync(requestBytes, bounded.Token).ConfigureAwait(false); }
                finally { CryptographicOperations.ZeroMemory(requestBytes); }
                return await ReadDiagnosticHttpResponseAsync(proxyStream, "", allow407AsProxyAuth: true, Finish, bounded.Token).ConfigureAwait(false);
            }
            else
            {
                var authority = AuthorityWithPort(destination);
                var connectRequest = $"CONNECT {authority} HTTP/1.1\r\nHost: {authority}\r\n\r\n";
                var connectBytes = BuildHttpProxyRequest(connectRequest, credentials);
                try { await proxyStream.WriteAsync(connectBytes, bounded.Token).ConfigureAwait(false); }
                finally { CryptographicOperations.ZeroMemory(connectBytes); }

                var connectHeader = await ReadHttpHeaderAsync(proxyStream, bounded.Token).ConfigureAwait(false);
                var (connectStatus, connectStatusText, _, _) = ParseHttpResponseHeader(connectHeader);
                if (connectStatus == 407)
                    return Finish(ProxyTransportOutcome.AuthenticationFailed, $"HTTP {connectStatusText} (CONNECT; invalid-credentials).");
                if (connectStatus is < 200 or > 299)
                    return Finish(ProxyTransportOutcome.EndpointOrProxyFailed, $"HTTP {connectStatusText} (CONNECT).");

                using var targetTls = new SslStream(proxyStream, leaveInnerStreamOpen: false);
                await targetTls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = destinationHost
                }, bounded.Token).ConfigureAwait(false);

                var originRequest = Encoding.ASCII.GetBytes(
                    $"GET {destination.PathAndQuery} HTTP/1.1\r\nHost: {FormatHostHeader(destination)}\r\nConnection: close\r\n\r\n");
                await targetTls.WriteAsync(originRequest, bounded.Token).ConfigureAwait(false);
                return await ReadDiagnosticHttpResponseAsync(targetTls, $"CONNECT {connectStatusText}; ", allow407AsProxyAuth: false, Finish, bounded.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        { return Finish(ProxyTransportOutcome.Canceled, "The diagnostic was canceled."); }
        catch (OperationCanceledException)
        { return Finish(ProxyTransportOutcome.TimedOut, "The diagnostic timed out; the proxy or endpoint may be unavailable."); }
        catch (ProxyDnsResolutionException)
        { return Finish(ProxyTransportOutcome.NameResolutionFailed, "Proxy DNS name resolution failed."); }
        catch (AuthenticationException)
        { return Finish(ProxyTransportOutcome.TlsFailed, "A TLS handshake with the proxy or endpoint failed certificate validation."); }
        catch (SocketException ex)
        { return Finish(ProxyTransportOutcome.ConnectionFailed, $"Connection to proxy or endpoint failed ({ex.SocketErrorCode})."); }
        catch (IOException)
        { return Finish(ProxyTransportOutcome.Inconclusive, "The transport ended without a complete HTTP/SOCKS response."); }
        catch (NotSupportedException)
        { return Finish(ProxyTransportOutcome.Unsupported, "This proxy transport is unavailable."); }
    }

    /// <summary>
    /// Tests the proxy endpoint and authentication directly when no external diagnostic URL is supplied.
    /// Uses SOCKS5h greeting/auth for SOCKS5h, or an RFC 2606 .invalid HEAD probe for HTTP/HTTPS proxies.
    /// </summary>
    public async Task<ProxyTransportResult> TestProxyHandshakeAsync(ProxyDraft draft, ProxyCredentials? credentials, CancellationToken cancellation)
    {
        ProxyValidation.Validate(draft);
        var timer = Stopwatch.StartNew();
        ProxyTransportResult Finish(ProxyTransportOutcome outcome, string detail) =>
            new(draft.Protocol, outcome, DateTimeOffset.UtcNow, timer.Elapsed, null, detail);

        if (draft.Protocol == ProxyProtocol.Direct)
            return Finish(ProxyTransportOutcome.Unsupported, "Select HTTP, HTTPS, or SOCKS5h to test a proxy endpoint.");
        if (draft.AuthenticationRequired && credentials is null)
            return Finish(ProxyTransportOutcome.MissingCredentials, "The proxy credentials are unavailable.");
        if (!draft.AuthenticationRequired && credentials is not null)
            throw new ArgumentException("Credentials were supplied for an unauthenticated proxy.");
        if (credentials is not null)
            ProxyValidation.ValidateCredentialsForProtocol(draft.Protocol, credentials);
        if (cancellation.IsCancellationRequested)
            return Finish(ProxyTransportOutcome.Canceled, "The diagnostic was canceled.");

        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        bounded.CancelAfter(timeout);

        try
        {
            var proxyAddress = await ResolveProxyAddressAsync(draft.Host, bounded.Token).ConfigureAwait(false);
            using var tcp = new TcpClient(proxyAddress.AddressFamily);
            await tcp.ConnectAsync(proxyAddress, draft.Port, bounded.Token).ConfigureAwait(false);
            using var proxyTls = draft.Protocol == ProxyProtocol.Https ? new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false) : null;
            if (proxyTls is not null)
            {
                await proxyTls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = draft.Host
                }, bounded.Token).ConfigureAwait(false);
            }
            Stream proxyStream = proxyTls is null ? tcp.GetStream() : proxyTls;

            if (draft.Protocol == ProxyProtocol.Socks5)
            {
                var authResult = await NegotiateSocks5AuthOnlyAsync(proxyStream, credentials, bounded.Token).ConfigureAwait(false);
                return Finish(authResult.Outcome, authResult.Detail);
            }

            const string probeRequest = "HEAD http://aegis-proxy-probe.invalid/ HTTP/1.1\r\nHost: aegis-proxy-probe.invalid\r\nConnection: close\r\n\r\n";
            var requestBytes = BuildHttpProxyRequest(probeRequest, credentials);
            try { await proxyStream.WriteAsync(requestBytes, bounded.Token).ConfigureAwait(false); }
            finally { CryptographicOperations.ZeroMemory(requestBytes); }

            var header = await ReadHttpHeaderAsync(proxyStream, bounded.Token).ConfigureAwait(false);
            var (status, statusText, _, _) = ParseHttpResponseHeader(header);
            if (status == 407)
                return Finish(ProxyTransportOutcome.AuthenticationFailed, $"HTTP {statusText} (invalid-credentials).");
            if (status is >= 200 and <= 299)
                return Finish(ProxyTransportOutcome.Connected, $"HTTP {statusText}.");
            if (status is 502 or 503 or 504)
                return Finish(ProxyTransportOutcome.Connected, $"Proxy reachable (HTTP {statusText} for reserved .invalid probe; enter a Diagnostic URL to test 200 OK forwarding).");
            return Finish(ProxyTransportOutcome.EndpointOrProxyFailed, $"HTTP {statusText}.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        { return Finish(ProxyTransportOutcome.Canceled, "The diagnostic was canceled."); }
        catch (OperationCanceledException)
        { return Finish(ProxyTransportOutcome.TimedOut, "The diagnostic timed out; the proxy may be unavailable."); }
        catch (ProxyDnsResolutionException)
        { return Finish(ProxyTransportOutcome.NameResolutionFailed, "Proxy DNS name resolution failed."); }
        catch (AuthenticationException)
        { return Finish(ProxyTransportOutcome.TlsFailed, "TLS handshake with HTTPS proxy failed certificate validation."); }
        catch (SocketException ex)
        { return Finish(ProxyTransportOutcome.ConnectionFailed, $"Connection to proxy failed ({ex.SocketErrorCode})."); }
        catch (IOException)
        { return Finish(ProxyTransportOutcome.Inconclusive, "The proxy closed the connection without a valid HTTP/SOCKS response."); }
    }

    public async Task<ProxyGeoLocationResult> ResolveGeoAsync(
        ProxyDraft draft,
        ProxyCredentials? credentials,
        string? customEndpoint,
        CancellationToken cancellation)
    {
        ProxyValidation.Validate(draft);
        var effectiveEndpoint = string.IsNullOrWhiteSpace(customEndpoint) ? DefaultGeoEndpoint : customEndpoint.Trim();
        var destination = ValidateEndpoint(effectiveEndpoint);
        var timer = Stopwatch.StartNew();
        ProxyGeoLocationResult FinishGeo(
            ProxyTransportOutcome outcome,
            string detail,
            string? ip = null,
            string? country = null,
            QaRegionalSettings? regional = null) =>
            new(draft.Protocol, outcome, DateTimeOffset.UtcNow, timer.Elapsed, ip, country, regional, detail);

        if (draft.Protocol == ProxyProtocol.Direct)
            return FinishGeo(ProxyTransportOutcome.Unsupported, "Select HTTP, HTTPS, or SOCKS5h to sync region from a proxy.");
        if (draft.AuthenticationRequired && credentials is null)
            return FinishGeo(ProxyTransportOutcome.MissingCredentials, "The proxy credentials are unavailable.");
        if (!draft.AuthenticationRequired && credentials is not null)
            throw new ArgumentException("Credentials were supplied for an unauthenticated proxy.");
        if (credentials is not null)
            ProxyValidation.ValidateCredentialsForProtocol(draft.Protocol, credentials);

        var destinationHost = destination.IdnHost.Trim('[', ']');
        if (string.Equals(draft.Host, destinationHost, StringComparison.OrdinalIgnoreCase) && draft.Port == destination.Port)
            throw new ArgumentException("The geolocation endpoint must differ from the proxy endpoint.");

        if (cancellation.IsCancellationRequested)
            return FinishGeo(ProxyTransportOutcome.Canceled, "Region sync was canceled.");

        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        bounded.CancelAfter(timeout);

        try
        {
            var proxyAddress = await ResolveProxyAddressAsync(draft.Host, bounded.Token).ConfigureAwait(false);
            using var tcp = new TcpClient(proxyAddress.AddressFamily);
            await tcp.ConnectAsync(proxyAddress, draft.Port, bounded.Token).ConfigureAwait(false);
            using var proxyTls = draft.Protocol == ProxyProtocol.Https ? new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false) : null;
            if (proxyTls is not null)
            {
                await proxyTls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = draft.Host
                }, bounded.Token).ConfigureAwait(false);
            }
            Stream proxyStream = proxyTls is null ? tcp.GetStream() : proxyTls;

            var cleanDesktopUa = DeviceFingerprintProtocol.BuildDefaultDesktopEdgeUserAgent(
                DeviceFingerprintProfile.ResolveMajorVersion(null));

            if (draft.Protocol == ProxyProtocol.Socks5)
            {
                var socksHandshake = await NegotiateSocks5ConnectAsync(proxyStream, destinationHost, destination.Port, credentials, bounded.Token).ConfigureAwait(false);
                if (socksHandshake.Outcome != ProxyTransportOutcome.Connected)
                    return FinishGeo(socksHandshake.Outcome, socksHandshake.Detail);

                using var targetTls = destination.Scheme == Uri.UriSchemeHttps
                    ? new SslStream(proxyStream, leaveInnerStreamOpen: false)
                    : null;
                if (targetTls is not null)
                {
                    await targetTls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                    {
                        TargetHost = destinationHost
                    }, bounded.Token).ConfigureAwait(false);
                }
                Stream targetStream = targetTls is null ? proxyStream : targetTls;
                var originRequest = Encoding.ASCII.GetBytes(
                    $"GET {destination.PathAndQuery} HTTP/1.1\r\nHost: {FormatHostHeader(destination)}\r\nUser-Agent: {cleanDesktopUa}\r\nAccept: application/json\r\nConnection: close\r\n\r\n");
                await targetStream.WriteAsync(originRequest, bounded.Token).ConfigureAwait(false);
                return await ReadGeoHttpResponseAsync(targetStream, "SOCKS5h 0x00 Succeeded; ", allow407AsProxyAuth: false, FinishGeo, bounded.Token).ConfigureAwait(false);
            }

            if (destination.Scheme == Uri.UriSchemeHttp)
            {
                var baseRequest = $"GET {destination.AbsoluteUri} HTTP/1.1\r\nHost: {FormatHostHeader(destination)}\r\nUser-Agent: {cleanDesktopUa}\r\nAccept: application/json\r\nConnection: close\r\n\r\n";
                var requestBytes = BuildHttpProxyRequest(baseRequest, credentials);
                try { await proxyStream.WriteAsync(requestBytes, bounded.Token).ConfigureAwait(false); }
                finally { CryptographicOperations.ZeroMemory(requestBytes); }
                return await ReadGeoHttpResponseAsync(proxyStream, "", allow407AsProxyAuth: true, FinishGeo, bounded.Token).ConfigureAwait(false);
            }
            else
            {
                var authority = AuthorityWithPort(destination);
                var connectRequest = $"CONNECT {authority} HTTP/1.1\r\nHost: {authority}\r\n\r\n";
                var connectBytes = BuildHttpProxyRequest(connectRequest, credentials);
                try { await proxyStream.WriteAsync(connectBytes, bounded.Token).ConfigureAwait(false); }
                finally { CryptographicOperations.ZeroMemory(connectBytes); }

                var connectHeader = await ReadHttpHeaderAsync(proxyStream, bounded.Token).ConfigureAwait(false);
                var (connectStatus, connectStatusText, _, _) = ParseHttpResponseHeader(connectHeader);
                if (connectStatus == 407)
                    return FinishGeo(ProxyTransportOutcome.AuthenticationFailed, $"HTTP {connectStatusText} (CONNECT; invalid-credentials).");
                if (connectStatus is < 200 or > 299)
                    return FinishGeo(ProxyTransportOutcome.EndpointOrProxyFailed, $"HTTP {connectStatusText} (CONNECT).");

                using var targetTls = new SslStream(proxyStream, leaveInnerStreamOpen: false);
                await targetTls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = destinationHost
                }, bounded.Token).ConfigureAwait(false);

                var originRequest = Encoding.ASCII.GetBytes(
                    $"GET {destination.PathAndQuery} HTTP/1.1\r\nHost: {FormatHostHeader(destination)}\r\nUser-Agent: {cleanDesktopUa}\r\nAccept: application/json\r\nConnection: close\r\n\r\n");
                await targetTls.WriteAsync(originRequest, bounded.Token).ConfigureAwait(false);
                return await ReadGeoHttpResponseAsync(targetTls, $"CONNECT {connectStatusText}; ", allow407AsProxyAuth: false, FinishGeo, bounded.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        { return FinishGeo(ProxyTransportOutcome.Canceled, "Region sync was canceled."); }
        catch (OperationCanceledException)
        { return FinishGeo(ProxyTransportOutcome.TimedOut, "Region sync timed out; the proxy or geolocation endpoint may be unavailable."); }
        catch (ProxyDnsResolutionException)
        { return FinishGeo(ProxyTransportOutcome.NameResolutionFailed, "Proxy DNS name resolution failed."); }
        catch (AuthenticationException)
        { return FinishGeo(ProxyTransportOutcome.TlsFailed, "A TLS handshake with the proxy or geolocation endpoint failed certificate validation."); }
        catch (SocketException ex)
        { return FinishGeo(ProxyTransportOutcome.ConnectionFailed, $"Connection to proxy or geolocation endpoint failed ({ex.SocketErrorCode})."); }
        catch (IOException)
        { return FinishGeo(ProxyTransportOutcome.Inconclusive, "The transport ended without a complete HTTP/SOCKS response."); }
    }

    public async Task<ProxyHeaderEchoResult> ProbeHeadersAsync(
        ProxyDraft draft,
        ProxyCredentials? credentials,
        string? customEchoEndpoint,
        CancellationToken cancellation)
    {
        ProxyValidation.Validate(draft);
        var effectiveEndpoint = string.IsNullOrWhiteSpace(customEchoEndpoint) ? DefaultHeadersEchoEndpoint : customEchoEndpoint.Trim();
        var destination = ValidateEndpoint(effectiveEndpoint);
        var timer = Stopwatch.StartNew();
        ProxyHeaderEchoResult FinishEcho(
            ProxyTransportOutcome outcome,
            string detail,
            IReadOnlyDictionary<string, string>? observed = null,
            IReadOnlyList<string>? leaked = null) =>
            new(
                draft.Protocol,
                outcome,
                DateTimeOffset.UtcNow,
                timer.Elapsed,
                observed ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                leaked ?? Array.Empty<string>(),
                detail);

        if (draft.Protocol == ProxyProtocol.Direct)
            return FinishEcho(ProxyTransportOutcome.Unsupported, "Select HTTP, HTTPS, or SOCKS5h to run a proxy header leak check.");
        if (draft.AuthenticationRequired && credentials is null)
            return FinishEcho(ProxyTransportOutcome.MissingCredentials, "The proxy credentials are unavailable.");
        if (!draft.AuthenticationRequired && credentials is not null)
            throw new ArgumentException("Credentials were supplied for an unauthenticated proxy.");
        if (credentials is not null)
            ProxyValidation.ValidateCredentialsForProtocol(draft.Protocol, credentials);

        var destinationHost = destination.IdnHost.Trim('[', ']');
        if (string.Equals(draft.Host, destinationHost, StringComparison.OrdinalIgnoreCase) && draft.Port == destination.Port)
            throw new ArgumentException("The header echo endpoint must differ from the proxy endpoint.");

        if (cancellation.IsCancellationRequested)
            return FinishEcho(ProxyTransportOutcome.Canceled, "Header echo check was canceled.");

        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        bounded.CancelAfter(timeout);

        try
        {
            var proxyAddress = await ResolveProxyAddressAsync(draft.Host, bounded.Token).ConfigureAwait(false);
            using var tcp = new TcpClient(proxyAddress.AddressFamily);
            await tcp.ConnectAsync(proxyAddress, draft.Port, bounded.Token).ConfigureAwait(false);
            using var proxyTls = draft.Protocol == ProxyProtocol.Https ? new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false) : null;
            if (proxyTls is not null)
            {
                await proxyTls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = draft.Host
                }, bounded.Token).ConfigureAwait(false);
            }
            Stream proxyStream = proxyTls is null ? tcp.GetStream() : proxyTls;

            var cleanDesktopUa = DeviceFingerprintProtocol.BuildDefaultDesktopEdgeUserAgent(
                DeviceFingerprintProfile.ResolveMajorVersion(null));

            if (draft.Protocol == ProxyProtocol.Socks5)
            {
                var socksHandshake = await NegotiateSocks5ConnectAsync(proxyStream, destinationHost, destination.Port, credentials, bounded.Token).ConfigureAwait(false);
                if (socksHandshake.Outcome != ProxyTransportOutcome.Connected)
                    return FinishEcho(socksHandshake.Outcome, socksHandshake.Detail);

                using var targetTls = destination.Scheme == Uri.UriSchemeHttps
                    ? new SslStream(proxyStream, leaveInnerStreamOpen: false)
                    : null;
                if (targetTls is not null)
                {
                    await targetTls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                    {
                        TargetHost = destinationHost
                    }, bounded.Token).ConfigureAwait(false);
                }
                Stream targetStream = targetTls is null ? proxyStream : targetTls;
                var originRequest = Encoding.ASCII.GetBytes(
                    $"GET {destination.PathAndQuery} HTTP/1.1\r\nHost: {FormatHostHeader(destination)}\r\nUser-Agent: {cleanDesktopUa}\r\nAccept: application/json\r\nConnection: close\r\n\r\n");
                await targetStream.WriteAsync(originRequest, bounded.Token).ConfigureAwait(false);
                return await ReadHeaderEchoHttpResponseAsync(targetStream, "SOCKS5h 0x00 Succeeded; ", allow407AsProxyAuth: false, FinishEcho, bounded.Token).ConfigureAwait(false);
            }

            if (destination.Scheme == Uri.UriSchemeHttp)
            {
                var baseRequest = $"GET {destination.AbsoluteUri} HTTP/1.1\r\nHost: {FormatHostHeader(destination)}\r\nUser-Agent: {cleanDesktopUa}\r\nAccept: application/json\r\nConnection: close\r\n\r\n";
                var requestBytes = BuildHttpProxyRequest(baseRequest, credentials);
                try { await proxyStream.WriteAsync(requestBytes, bounded.Token).ConfigureAwait(false); }
                finally { CryptographicOperations.ZeroMemory(requestBytes); }
                return await ReadHeaderEchoHttpResponseAsync(proxyStream, "", allow407AsProxyAuth: true, FinishEcho, bounded.Token).ConfigureAwait(false);
            }
            else
            {
                var authority = AuthorityWithPort(destination);
                var connectRequest = $"CONNECT {authority} HTTP/1.1\r\nHost: {authority}\r\n\r\n";
                var connectBytes = BuildHttpProxyRequest(connectRequest, credentials);
                try { await proxyStream.WriteAsync(connectBytes, bounded.Token).ConfigureAwait(false); }
                finally { CryptographicOperations.ZeroMemory(connectBytes); }

                var connectHeader = await ReadHttpHeaderAsync(proxyStream, bounded.Token).ConfigureAwait(false);
                var (connectStatus, connectStatusText, _, _) = ParseHttpResponseHeader(connectHeader);
                if (connectStatus == 407)
                    return FinishEcho(ProxyTransportOutcome.AuthenticationFailed, $"HTTP {connectStatusText} (CONNECT; invalid-credentials).");
                if (connectStatus is < 200 or > 299)
                    return FinishEcho(ProxyTransportOutcome.EndpointOrProxyFailed, $"HTTP {connectStatusText} (CONNECT).");

                using var targetTls = new SslStream(proxyStream, leaveInnerStreamOpen: false);
                await targetTls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = destinationHost
                }, bounded.Token).ConfigureAwait(false);

                var originRequest = Encoding.ASCII.GetBytes(
                    $"GET {destination.PathAndQuery} HTTP/1.1\r\nHost: {FormatHostHeader(destination)}\r\nUser-Agent: {cleanDesktopUa}\r\nAccept: application/json\r\nConnection: close\r\n\r\n");
                await targetTls.WriteAsync(originRequest, bounded.Token).ConfigureAwait(false);
                return await ReadHeaderEchoHttpResponseAsync(targetTls, $"CONNECT {connectStatusText}; ", allow407AsProxyAuth: false, FinishEcho, bounded.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        { return FinishEcho(ProxyTransportOutcome.Canceled, "Header echo check was canceled."); }
        catch (OperationCanceledException)
        { return FinishEcho(ProxyTransportOutcome.TimedOut, "Header echo check timed out; the proxy or echo endpoint may be unavailable."); }
        catch (ProxyDnsResolutionException)
        { return FinishEcho(ProxyTransportOutcome.NameResolutionFailed, "Proxy DNS name resolution failed."); }
        catch (AuthenticationException)
        { return FinishEcho(ProxyTransportOutcome.TlsFailed, "A TLS handshake with the proxy or echo endpoint failed certificate validation."); }
        catch (SocketException ex)
        { return FinishEcho(ProxyTransportOutcome.ConnectionFailed, $"Connection to proxy or echo endpoint failed ({ex.SocketErrorCode})."); }
        catch (IOException)
        { return FinishEcho(ProxyTransportOutcome.Inconclusive, "The transport ended without a complete HTTP/SOCKS response."); }
    }

    public static Uri ValidateEndpoint(string endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint) || endpoint.Length > 2048 || endpoint != endpoint.Trim() || endpoint.Any(char.IsControl) ||
            !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.Host.Length == 0 || uri.Port is < 1 or > 65535 ||
            (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
            throw new ArgumentException("Use an HTTPS diagnostic URL without credentials, query or fragment; HTTP is allowed only for loopback fixtures.");
        return uri;
    }

    private sealed class ProxyDnsResolutionException : Exception;

    private static async Task<IPAddress> ResolveProxyAddressAsync(string host, CancellationToken token)
    {
        if (IPAddress.TryParse(host, out var literal)) return literal;
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, token).ConfigureAwait(false);
            var selected = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                ?? addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetworkV6);
            return selected ?? throw new ProxyDnsResolutionException();
        }
        catch (SocketException)
        {
            throw new ProxyDnsResolutionException();
        }
    }

    private static byte[] BuildHttpProxyRequest(string requestWithoutAuth, ProxyCredentials? credentials)
    {
        var header = Encoding.ASCII.GetBytes(requestWithoutAuth);
        if (credentials is null) return header;
        var userBytes = Utf8.GetBytes(credentials.Username);
        var passBytes = Utf8.GetBytes(credentials.Password);
        var raw = new byte[userBytes.Length + 1 + passBytes.Length];
        try
        {
            userBytes.CopyTo(raw, 0);
            raw[userBytes.Length] = (byte)':';
            passBytes.CopyTo(raw, userBytes.Length + 1);
            var prefix = "Proxy-Authorization: Basic "u8;
            var encodedLength = Base64.GetMaxEncodedToUtf8Length(raw.Length);
            var output = new byte[header.Length + prefix.Length + encodedLength + 2];
            header.AsSpan(0, header.Length - 2).CopyTo(output);
            prefix.CopyTo(output.AsSpan(header.Length - 2));
            var status = Base64.EncodeToUtf8(raw, output.AsSpan(header.Length - 2 + prefix.Length, encodedLength), out var consumed, out var written);
            if (status != System.Buffers.OperationStatus.Done || consumed != raw.Length || written != encodedLength)
            {
                CryptographicOperations.ZeroMemory(output);
                throw new InvalidOperationException("Failed to encode proxy credentials.");
            }
            "\r\n\r\n"u8.CopyTo(output.AsSpan(header.Length - 2 + prefix.Length + written));
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(userBytes);
            CryptographicOperations.ZeroMemory(passBytes);
            CryptographicOperations.ZeroMemory(raw);
            CryptographicOperations.ZeroMemory(header);
        }
    }

    private static async Task<(ProxyTransportOutcome Outcome, string Detail)> NegotiateSocks5AuthOnlyAsync(
        Stream stream, ProxyCredentials? credentials, CancellationToken token)
    {
        var requiredMethod = credentials is null ? (byte)0x00 : (byte)0x02;
        await stream.WriteAsync(new byte[] { 0x05, 0x01, requiredMethod }, token).ConfigureAwait(false);
        var greetingReply = new byte[2];
        await stream.ReadExactlyAsync(greetingReply, token).ConfigureAwait(false);
        if (greetingReply[0] != 0x05)
            return (ProxyTransportOutcome.EndpointOrProxyFailed, $"Invalid SOCKS version 0x{greetingReply[0]:X2}.");
        if (greetingReply[1] == 0xFF)
            return (ProxyTransportOutcome.AuthenticationFailed,
                credentials is null
                    ? "SOCKS5h status 0xFF (No Acceptable Methods — proxy authentication required)."
                    : "SOCKS5h status 0xFF (proxy rejected username/password authentication method).");
        if (greetingReply[1] != requiredMethod)
            return (ProxyTransportOutcome.EndpointOrProxyFailed, $"Unexpected SOCKS5h method selection 0x{greetingReply[1]:X2}.");

        if (credentials is not null)
        {
            var userBytes = Utf8.GetBytes(credentials.Username);
            var passBytes = Utf8.GetBytes(credentials.Password);
            var authFrame = new byte[3 + userBytes.Length + passBytes.Length];
            try
            {
                authFrame[0] = 0x01;
                authFrame[1] = (byte)userBytes.Length;
                userBytes.CopyTo(authFrame, 2);
                authFrame[2 + userBytes.Length] = (byte)passBytes.Length;
                passBytes.CopyTo(authFrame, 3 + userBytes.Length);
                await stream.WriteAsync(authFrame, token).ConfigureAwait(false);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(userBytes);
                CryptographicOperations.ZeroMemory(passBytes);
                CryptographicOperations.ZeroMemory(authFrame);
            }
            var authReply = new byte[2];
            await stream.ReadExactlyAsync(authReply, token).ConfigureAwait(false);
            if (authReply[0] != 0x01)
                return (ProxyTransportOutcome.EndpointOrProxyFailed, $"Invalid SOCKS5h RFC 1929 auth version 0x{authReply[0]:X2}.");
            if (authReply[1] != 0x00)
                return (ProxyTransportOutcome.AuthenticationFailed, $"SOCKS5h authentication failed (RFC 1929 status 0x{authReply[1]:X2} Rejected — invalid-credentials).");
            return (ProxyTransportOutcome.Connected, "SOCKS5h 0x00 OK (authentication accepted; enter a Diagnostic URL to test target forwarding).");
        }

        return (ProxyTransportOutcome.Connected, "SOCKS5h 0x00 OK (handshake accepted; enter a Diagnostic URL to test target forwarding).");
    }

    private static async Task<(ProxyTransportOutcome Outcome, string Detail)> NegotiateSocks5ConnectAsync(
        Stream stream, string destinationHost, int destinationPort, ProxyCredentials? credentials, CancellationToken token)
    {
        var auth = await NegotiateSocks5AuthOnlyAsync(stream, credentials, token).ConfigureAwait(false);
        if (auth.Outcome != ProxyTransportOutcome.Connected) return auth;

        var isIp = IPAddress.TryParse(destinationHost, out var ip);
        byte[] addressBytes = isIp ? ip!.GetAddressBytes() : Encoding.ASCII.GetBytes(destinationHost);
        if (!isIp && addressBytes.Length is < 1 or > 255)
            throw new ArgumentException("Invalid SOCKS5h destination hostname length.");
        var request = new byte[6 + addressBytes.Length + (isIp ? 0 : 1)];
        request[0] = 0x05;
        request[1] = 0x01;
        request[2] = 0x00;
        request[3] = !isIp ? (byte)0x03 : ip!.AddressFamily == AddressFamily.InterNetwork ? (byte)0x01 : (byte)0x04;
        if (!isIp)
        {
            request[4] = (byte)addressBytes.Length;
            addressBytes.CopyTo(request, 5);
        }
        else
        {
            addressBytes.CopyTo(request, 4);
        }
        request[^2] = (byte)(destinationPort >> 8);
        request[^1] = (byte)destinationPort;
        await stream.WriteAsync(request, token).ConfigureAwait(false);

        var reply = new byte[4];
        await stream.ReadExactlyAsync(reply, token).ConfigureAwait(false);
        if (reply[0] != 0x05)
            return (ProxyTransportOutcome.EndpointOrProxyFailed, $"Invalid SOCKS5h reply version 0x{reply[0]:X2}.");
        if (reply[1] != 0x00)
            return (ProxyTransportOutcome.EndpointOrProxyFailed, $"SOCKS5h CONNECT failed: 0x{reply[1]:X2} ({SocksReplyReason(reply[1])}).");

        int addrLen = reply[3] switch
        {
            0x01 => 4,
            0x04 => 16,
            0x03 => await ReadSingleByteLengthAsync(stream, token).ConfigureAwait(false),
            _ => throw new IOException("Unsupported SOCKS5h bind address type.")
        };
        var remainder = new byte[addrLen + 2];
        await stream.ReadExactlyAsync(remainder, token).ConfigureAwait(false);
        return (ProxyTransportOutcome.Connected, "SOCKS5h 0x00 Succeeded.");
    }

    private static async Task<int> ReadSingleByteLengthAsync(Stream stream, CancellationToken token)
    {
        var b = new byte[1];
        await stream.ReadExactlyAsync(b, token).ConfigureAwait(false);
        return b[0];
    }

    private static string SocksReplyReason(byte code) => code switch
    {
        0x00 => "Succeeded",
        0x01 => "General SOCKS server failure",
        0x02 => "Connection not allowed by ruleset",
        0x03 => "Network unreachable",
        0x04 => "Host unreachable",
        0x05 => "Connection refused",
        0x06 => "TTL expired",
        0x07 => "Command not supported",
        0x08 => "Address type not supported",
        _ => "Unassigned error"
    };

    private static async Task<ProxyTransportResult> ReadDiagnosticHttpResponseAsync(
        Stream stream,
        string prefix,
        bool allow407AsProxyAuth,
        Func<ProxyTransportOutcome, string, string?, ProxyTransportResult> finish,
        CancellationToken token)
    {
        string header;
        int status;
        string statusText;
        long? contentLength;
        bool chunked;
        for (var interim = 0; ; interim++)
        {
            if (interim > 8) return finish(ProxyTransportOutcome.Inconclusive, "Too many informational HTTP responses.", null);
            header = await ReadHttpHeaderAsync(stream, token).ConfigureAwait(false);
            (status, statusText, contentLength, chunked) = ParseHttpResponseHeader(header);
            if (status is >= 100 and < 200 && status != 101) continue;
            break;
        }

        if (allow407AsProxyAuth && status == 407)
            return finish(ProxyTransportOutcome.AuthenticationFailed, $"{prefix}HTTP {statusText} (invalid-credentials).", null);
        if (status is < 200 or > 299)
            return finish(ProxyTransportOutcome.EndpointOrProxyFailed, $"{prefix}HTTP {statusText}.", null);
        if (contentLength > MaxResponseBytes)
            return finish(ProxyTransportOutcome.Inconclusive, $"HTTP {statusText}, but the diagnostic response exceeded the size limit.", null);

        var body = await ReadBoundedBodyAsync(stream, contentLength, chunked, token).ConfigureAwait(false);
        if (body is null)
            return finish(ProxyTransportOutcome.Inconclusive, $"HTTP {statusText}, but the diagnostic response exceeded the size limit.", null);

        var ip = ParseReportedIp(body);
        return finish(ProxyTransportOutcome.Connected, $"{prefix}HTTP {statusText}.", ip);
    }

    private static async Task<ProxyGeoLocationResult> ReadGeoHttpResponseAsync(
        Stream stream,
        string prefix,
        bool allow407AsProxyAuth,
        Func<ProxyTransportOutcome, string, string?, string?, QaRegionalSettings?, ProxyGeoLocationResult> finish,
        CancellationToken token)
    {
        string header;
        int status;
        string statusText;
        long? contentLength;
        bool chunked;
        for (var interim = 0; ; interim++)
        {
            if (interim > 8) return finish(ProxyTransportOutcome.Inconclusive, "Too many informational HTTP responses.", null, null, null);
            header = await ReadHttpHeaderAsync(stream, token).ConfigureAwait(false);
            (status, statusText, contentLength, chunked) = ParseHttpResponseHeader(header);
            if (status is >= 100 and < 200 && status != 101) continue;
            break;
        }

        if (allow407AsProxyAuth && status == 407)
            return finish(ProxyTransportOutcome.AuthenticationFailed, $"{prefix}HTTP {statusText} (invalid-credentials).", null, null, null);
        if (status is < 200 or > 299)
            return finish(ProxyTransportOutcome.EndpointOrProxyFailed, $"{prefix}HTTP {statusText}.", null, null, null);
        if (contentLength > MaxResponseBytes)
            return finish(ProxyTransportOutcome.Inconclusive, $"HTTP {statusText}, but the geolocation response exceeded the size limit.", null, null, null);

        var body = await ReadBoundedBodyAsync(stream, contentLength, chunked, token).ConfigureAwait(false);
        if (body is null)
            return finish(ProxyTransportOutcome.Inconclusive, $"HTTP {statusText}, but the geolocation response exceeded the size limit.", null, null, null);

        if (!ProxyGeoMapper.TryParseGeoResponse(body, out var ip, out var cc, out var regional, out var parseError) || regional is null)
            return finish(ProxyTransportOutcome.Inconclusive, parseError, ip, cc, null);

        return finish(ProxyTransportOutcome.Connected, $"{prefix}HTTP {statusText}.", ip, cc, regional);
    }

    private static async Task<ProxyHeaderEchoResult> ReadHeaderEchoHttpResponseAsync(
        Stream stream,
        string prefix,
        bool allow407AsProxyAuth,
        Func<ProxyTransportOutcome, string, IReadOnlyDictionary<string, string>?, IReadOnlyList<string>?, ProxyHeaderEchoResult> finish,
        CancellationToken token)
    {
        string header;
        int status;
        string statusText;
        long? contentLength;
        bool chunked;
        for (var interim = 0; ; interim++)
        {
            if (interim > 8) return finish(ProxyTransportOutcome.Inconclusive, "Too many informational HTTP responses.", null, null);
            header = await ReadHttpHeaderAsync(stream, token).ConfigureAwait(false);
            (status, statusText, contentLength, chunked) = ParseHttpResponseHeader(header);
            if (status is >= 100 and < 200 && status != 101) continue;
            break;
        }

        if (allow407AsProxyAuth && status == 407)
            return finish(ProxyTransportOutcome.AuthenticationFailed, $"{prefix}HTTP {statusText} (invalid-credentials).", null, null);
        if (status is < 200 or > 299)
            return finish(ProxyTransportOutcome.EndpointOrProxyFailed, $"{prefix}HTTP {statusText}.", null, null);
        if (contentLength > MaxHeaderEchoResponseBytes)
            return finish(ProxyTransportOutcome.Inconclusive, $"HTTP {statusText}, but the header echo response exceeded the size limit.", null, null);

        var body = await ReadBoundedBodyAsync(stream, contentLength, chunked, token, MaxHeaderEchoResponseBytes).ConfigureAwait(false);
        if (body is null)
            return finish(ProxyTransportOutcome.Inconclusive, $"HTTP {statusText}, but the header echo response exceeded the size limit.", null, null);

        if (!ProxyPreflightLeakEvaluator.TryParseHeaderEchoResponse(body, out var observed, out var leaked, out var parseError))
            return finish(ProxyTransportOutcome.Inconclusive, parseError, null, null);

        return finish(ProxyTransportOutcome.Connected, $"{prefix}HTTP {statusText}.", observed, leaked);
    }

    private static async Task<string> ReadHttpHeaderAsync(Stream stream, CancellationToken token)
    {
        var buffer = new byte[MaxHeaderBytes];
        var single = new byte[1];
        for (var count = 0; count < buffer.Length; count++)
        {
            if (await stream.ReadAsync(single, token).ConfigureAwait(false) != 1)
                throw new IOException("Incomplete HTTP response header.");
            buffer[count] = single[0];
            if (count >= 3 && buffer[count - 3] == 13 && buffer[count - 2] == 10 && buffer[count - 1] == 13 && buffer[count] == 10)
                return Encoding.Latin1.GetString(buffer, 0, count + 1);
        }
        throw new IOException("HTTP response header exceeded limit.");
    }

    private static (int StatusCode, string StatusText, long? ContentLength, bool Chunked) ParseHttpResponseHeader(string header)
    {
        var lines = header.Split("\r\n", StringSplitOptions.None);
        if (lines.Length < 3 || lines.Length > MaxHeaderLines + 3)
            throw new IOException("Invalid HTTP response header.");
        var statusLine = lines[0];
        var parts = statusLine.Split(' ', 3, StringSplitOptions.None);
        if (parts.Length < 2 || parts[0] is not ("HTTP/1.0" or "HTTP/1.1") || parts[1].Length != 3 ||
            parts[1].Any(c => !char.IsAsciiDigit(c)) || !int.TryParse(parts[1], CultureInfo.InvariantCulture, out var code) || code is < 100 or > 599)
            throw new IOException("Invalid HTTP status line.");

        var statusText = parts.Length == 3 && !string.IsNullOrWhiteSpace(parts[2])
            ? $"{code} {SanitizeReasonPhrase(parts[2])}"
            : code.ToString(CultureInfo.InvariantCulture);

        long? contentLength = null;
        var chunked = false;
        foreach (var line in lines.Skip(1).Take(lines.Length - 3))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var name = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
                    contentLength = parsed;
            }
            else if (name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) &&
                     value.Contains("chunked", StringComparison.OrdinalIgnoreCase))
            {
                chunked = true;
            }
        }
        return (code, statusText, contentLength, chunked);
    }

    private static string SanitizeReasonPhrase(string phrase)
    {
        var trimmed = phrase.Trim();
        if (trimmed.Length > 80) trimmed = trimmed[..80];
        return new string(trimmed.Where(c => c >= ' ' && c <= '~').ToArray());
    }

    private static async Task<byte[]?> ReadBoundedBodyAsync(
        Stream stream,
        long? contentLength,
        bool chunked,
        CancellationToken token,
        int maxBytes = MaxResponseBytes)
    {
        if (chunked)
        {
            using var output = new MemoryStream();
            while (true)
            {
                var sizeLine = await ReadCrlfLineAsync(stream, token).ConfigureAwait(false);
                var semi = sizeLine.IndexOf(';');
                var hex = semi >= 0 ? sizeLine[..semi].Trim() : sizeLine.Trim();
                if (!int.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var chunkSize) || chunkSize < 0)
                    throw new IOException("Invalid chunked diagnostic body.");
                if (chunkSize == 0) return output.ToArray();
                if (output.Length + chunkSize > maxBytes) return null;
                var chunk = new byte[chunkSize];
                await stream.ReadExactlyAsync(chunk, token).ConfigureAwait(false);
                output.Write(chunk, 0, chunk.Length);
                var crlf = new byte[2];
                await stream.ReadExactlyAsync(crlf, token).ConfigureAwait(false);
                if (crlf[0] != 13 || crlf[1] != 10) throw new IOException("Invalid chunk ending.");
            }
        }

        if (contentLength is 0) return [];
        var buffer = new byte[maxBytes + 1];
        var length = 0;
        var target = contentLength is long cl ? (int)Math.Min(cl, buffer.Length) : buffer.Length;
        while (length < target)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length, target - length), token).ConfigureAwait(false);
            if (read == 0) break;
            length += read;
        }
        if (length > maxBytes) return null;
        return buffer.AsSpan(0, length).ToArray();
    }

    private static async Task<string> ReadCrlfLineAsync(Stream stream, CancellationToken token)
    {
        var bytes = new List<byte>(64);
        var single = new byte[1];
        while (bytes.Count < 1024)
        {
            await stream.ReadExactlyAsync(single, token).ConfigureAwait(false);
            bytes.Add(single[0]);
            if (bytes.Count >= 2 && bytes[^2] == 13 && bytes[^1] == 10)
                return Encoding.ASCII.GetString(bytes.ToArray(), 0, bytes.Count - 2);
        }
        throw new IOException("Chunk header line too long.");
    }

    private static string FormatHostHeader(Uri uri) =>
        uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port.ToString(CultureInfo.InvariantCulture)}";

    private static string AuthorityWithPort(Uri uri) =>
        $"{uri.Host}:{uri.Port.ToString(CultureInfo.InvariantCulture)}";

    private static string? ParseReportedIp(ReadOnlySpan<byte> bytes)
    {
        try
        {
            var text = Utf8.GetString(bytes).Trim();
            if (IPAddress.TryParse(text, out var ip)) return ip.ToString();
            using var json = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 4 });
            if (json.RootElement.ValueKind != JsonValueKind.Object) return null;
            var values = json.RootElement.EnumerateObject().Where(item => item.Name.Equals("ip", StringComparison.OrdinalIgnoreCase)).ToArray();
            return values.Length == 1 && values[0].Value.ValueKind == JsonValueKind.String &&
                IPAddress.TryParse(values[0].Value.GetString(), out ip) ? ip.ToString() : null;
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or ArgumentException) { return null; }
    }
}
