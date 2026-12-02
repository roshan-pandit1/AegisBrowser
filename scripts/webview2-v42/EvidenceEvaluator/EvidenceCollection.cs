using System.Text.Json;
using AegisBrowser.Core;

namespace AegisBrowser.V42Evidence;

// Repackages only known typed fields from captured app output and an external
// process observation. It cannot establish that either input is authentic.
public static class EvidenceCollection
{
    private const long MaxBytes = 2 * 1024 * 1024;
    private sealed record Scenario(string RequestedScenario, string? ActualScenario,
        bool PreconditionsVerified, string ScenarioOutcome, bool InjectedFailure);

    public static string Collect(string stdoutPath, string observerPath)
    {
        var stdout = ReadBounded(stdoutPath);
        var observerText = ReadBounded(observerPath);
        using var observation = JsonDocument.Parse(observerText, new JsonDocumentOptions { MaxDepth = 8 });
        if (!UniqueKeys(observation.RootElement)) throw new InvalidDataException();
        var o = observation.RootElement;
        var p = o.GetProperty("process");
        var exitValue = p.GetProperty("exitCode");
        int? exitCode = exitValue.ValueKind == JsonValueKind.Null ? null : exitValue.GetInt32();
        var observer = new
        {
            attempted = o.GetProperty("attempted").GetBoolean(),
            blocked = o.GetProperty("blocked").GetBoolean(),
            failed = o.GetProperty("failed").GetBoolean(),
            captureComplete = o.GetProperty("captureComplete").GetBoolean(),
            forcedTermination = o.GetProperty("forcedTermination").GetBoolean(),
            manifestVerified = o.GetProperty("manifestVerified").GetBoolean(),
            process = new { identityVerified = p.GetProperty("identityVerified").GetBoolean(),
                started = p.GetProperty("started").GetBoolean(), exited = p.GetProperty("exited").GetBoolean(), exitCode,
                pid = p.GetProperty("pid").GetInt32(), startTimeUtc = ParseTime(p.GetProperty("startTimeUtc")),
                executableSha256 = ParseHash(p.GetProperty("executableSha256")), profileId = ParseProfile(p.GetProperty("profileId")) }
        };
        var events = new List<WebView2Diagnostics.Record>();
        Scenario? scenario = null;
        using var reader = new StringReader(stdout);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 65536) throw new InvalidDataException();
            const string eventPrefix = "QUALIFICATION_EVENT ";
            const string scenarioPrefix = "QUALIFICATION_SCENARIO ";
            if (line.StartsWith(eventPrefix, StringComparison.Ordinal))
            {
                if (events.Count == 1024) throw new InvalidDataException();
                using var item = JsonDocument.Parse(line[eventPrefix.Length..], new JsonDocumentOptions { MaxDepth = 4 });
                if (!UniqueKeys(item.RootElement)) throw new InvalidDataException();
                var record = item.RootElement.Deserialize<WebView2Diagnostics.Record>();
                if (!Enum.IsDefined(record.Kind)) throw new InvalidDataException();
                events.Add(record);
            }
            else if (line.StartsWith(scenarioPrefix, StringComparison.Ordinal))
            {
                if (scenario is not null) throw new InvalidDataException();
                using var item = JsonDocument.Parse(line[scenarioPrefix.Length..], new JsonDocumentOptions { MaxDepth = 4 });
                if (!UniqueKeys(item.RootElement)) throw new InvalidDataException();
                var value = item.RootElement;
                var requested = value.GetProperty("requestedScenario").GetString();
                var actualValue = value.GetProperty("actualScenario");
                var actual = actualValue.ValueKind == JsonValueKind.Null ? null : actualValue.GetString();
                if (!ValidScenario(requested) || (actual is not null && !ValidScenario(actual))) throw new InvalidDataException();
                var outcome = value.GetProperty("scenarioOutcome").GetString();
                if (outcome is not ("COMPLETED" or "INCOMPLETE")) throw new InvalidDataException();
                scenario = new(requested!, actual, value.GetProperty("preconditionsVerified").GetBoolean(),
                    outcome, value.GetProperty("injectedFailure").GetBoolean());
            }
        }
        if (scenario is null) throw new InvalidDataException();
        return JsonSerializer.Serialize(new
        {
            schema = "aegisbrowser-v42-evidence-v1", observer,
            scenario = new { requestedScenario = scenario.RequestedScenario, actualScenario = scenario.ActualScenario,
                preconditionsVerified = scenario.PreconditionsVerified, scenarioOutcome = scenario.ScenarioOutcome,
                injectedFailure = scenario.InjectedFailure },
            events
        });
    }

    private static bool ValidScenario(string? value) => value is "Normal" or "OnePending" or "BothPending" or
        "RepeatedClose" or "PartialInitializationFailure" or "DrainTimeout";
    private static string ParseTime(JsonElement property)
    {
        var value = property.GetString();
        if (!DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out var time) || time.Year < 2000 || time.Offset != TimeSpan.Zero)
            throw new InvalidDataException();
        return time.ToString("O");
    }
    private static string ParseHash(JsonElement property)
    {
        var value = property.GetString();
        if (value is not { Length: 64 } || !value.All(Uri.IsHexDigit)) throw new InvalidDataException();
        return value.ToUpperInvariant();
    }
    private static string ParseProfile(JsonElement property)
    {
        if (!Guid.TryParse(property.GetString(), out var id) || id == Guid.Empty) throw new InvalidDataException();
        return id.ToString("D");
    }
    private static string ReadBounded(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length > MaxBytes) throw new InvalidDataException();
        using var reader = new StreamReader(file, new System.Text.UTF8Encoding(false, true), true);
        return reader.ReadToEnd();
    }
    private static bool UniqueKeys(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array) return value.EnumerateArray().All(UniqueKeys);
        if (value.ValueKind != JsonValueKind.Object) return true;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in value.EnumerateObject()) if (!seen.Add(p.Name) || !UniqueKeys(p.Value)) return false;
        return true;
    }
}
