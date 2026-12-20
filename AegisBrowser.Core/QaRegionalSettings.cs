using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AegisBrowser.Core;

/// <summary>Optional regional overrides for a profile's QA session.</summary>
public sealed record QaRegionalSettings
{
    public const double DefaultSyncedAccuracyMeters = 5000.0;

    public string? QaTimezoneId { get; init; }
    public string? QaLocale { get; init; }
    public string? QaAcceptLanguage { get; init; }
    public double? QaLatitude { get; init; }
    public double? QaLongitude { get; init; }
    public double? QaAccuracyMeters { get; init; }

    public bool HasOverrides =>
        QaTimezoneId is not null || QaLocale is not null || QaAcceptLanguage is not null ||
        QaLatitude is not null || QaLongitude is not null;

    // Require an installed, qualified WebView2 Evergreen Runtime when regional QA
    // overrides are configured so profiles never silently run with host values.
    public void RequireQualifiedRuntime(bool runtimeQualified = false)
    {
        if (!runtimeQualified && HasOverrides)
            throw new InvalidOperationException("Regional QA emulation is unavailable because WebView2 main-frame and worker parity has not been qualified.");
    }

    public QaRegionalSettings Merge(QaRegionalSettings overrides) => this with
    {
        QaTimezoneId = overrides.QaTimezoneId ?? QaTimezoneId,
        QaLocale = overrides.QaLocale ?? QaLocale,
        QaAcceptLanguage = overrides.QaAcceptLanguage ??
            (overrides.QaLocale is not null && !string.Equals(overrides.QaLocale, QaLocale, StringComparison.OrdinalIgnoreCase)
                ? null : QaAcceptLanguage),
        QaLatitude = overrides.QaLatitude ?? QaLatitude,
        QaLongitude = overrides.QaLongitude ?? QaLongitude,
        QaAccuracyMeters = overrides.QaAccuracyMeters ?? QaAccuracyMeters
    };

    public void Validate()
    {
        if (QaTimezoneId is not null && (QaTimezoneId.Length > 128 ||
            !TimeZoneInfo.TryConvertIanaIdToWindowsId(QaTimezoneId, out _)))
            throw new ArgumentException("Enter a valid IANA time zone.");
        if (QaLocale is not null)
        {
            if (QaLocale.Length > 85 || !Regex.IsMatch(QaLocale, @"^[A-Za-z]{2,8}(?:-[A-Za-z0-9]{1,8})*$"))
                throw new ArgumentException("Enter a valid BCP-47 locale.");
            try { _ = CultureInfo.GetCultureInfo(QaLocale); }
            catch (CultureNotFoundException) { throw new ArgumentException("Enter a valid BCP-47 locale."); }
        }
        if (QaAcceptLanguage is not null && (QaAcceptLanguage.Length > 512 ||
            !Regex.IsMatch(QaAcceptLanguage, @"^[A-Za-z0-9*]+(?:-[A-Za-z0-9]+)*(?:\s*;\s*q=(?:0(?:\.\d{0,3})?|1(?:\.0{0,3})?))?(?:\s*,\s*[A-Za-z0-9*]+(?:-[A-Za-z0-9]+)*(?:\s*;\s*q=(?:0(?:\.\d{0,3})?|1(?:\.0{0,3})?))?)*$", RegexOptions.IgnoreCase)))
            throw new ArgumentException("Enter a valid Accept-Language list.");
        if (QaLocale is not null && QaAcceptLanguage is not null &&
            !string.Equals(QaAcceptLanguage.Split(',')[0].Split(';')[0].Trim(), QaLocale, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Accept-Language must start with the QA locale.");
        if (QaLatitude.HasValue != QaLongitude.HasValue ||
            (QaLatitude is double lat && (!double.IsFinite(lat) || lat is < -90 or > 90)) ||
            (QaLongitude is double lon && (!double.IsFinite(lon) || lon is < -180 or > 180)))
            throw new ArgumentException("Enter both latitude (-90 to 90) and longitude (-180 to 180).");
        if (QaAccuracyMeters is double acc && (!double.IsFinite(acc) || acc is <= 0 or > 1_000_000))
            throw new ArgumentException("Enter a valid geolocation accuracy (1 to 1000000 meters).");
    }
}

/// <summary>Atomic profile-local settings; callers hold the profile lease.</summary>
public sealed class QaRegionalSettingsStore(string profileDirectory)
{
    private readonly string path = Path.Combine(profileDirectory, "qa-region.json");
    private bool loadFailed;

    public QaRegionalSettings Load()
    {
        try
        {
            if (!File.Exists(path)) return new();
            var attrs = File.GetAttributes(path);
            if ((attrs & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new IOException("Regional settings must be a regular file.");
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > 65536) throw new InvalidDataException("Regional settings are too large.");
            var result = JsonSerializer.Deserialize<QaRegionalSettings>(stream) ?? throw new InvalidDataException("Regional settings are empty.");
            result.Validate();
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            loadFailed = true;
            throw new IOException("Could not load regional QA settings; the original file is preserved.", ex);
        }
    }

    public void Save(QaRegionalSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        if (loadFailed) throw new IOException("Repair regional QA settings before saving.");
        if (!Directory.Exists(profileDirectory)) throw new IOException("The profile directory is unavailable.");
        if (File.Exists(path) && (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("Regional settings must be a regular file.");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, settings, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
