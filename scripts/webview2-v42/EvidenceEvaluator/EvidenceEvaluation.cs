using System.Text.Json;
using AegisBrowser.Core;

namespace AegisBrowser.V42Evidence;

public sealed record Result(string Status, string Reason);

/// <summary>
/// Interprets captured observations. It does not authenticate a host, a process,
/// a log producer, an isolated VM, or prove native subprocess quiescence.
/// </summary>
public static class EvidenceEvaluation
{
    private const int MaxBytes = 1024 * 1024;
    private static readonly HashSet<string> Scenarios = new(StringComparer.Ordinal)
    { "Normal", "OnePending", "BothPending", "RepeatedClose", "PartialInitializationFailure", "DrainTimeout" };

    public static Result EvaluateFile(string path)
    {
        if (!File.Exists(path)) return new("NOT_RUN", "EVIDENCE_MISSING");
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxBytes) return new("INCONCLUSIVE", "EVIDENCE_TOO_LARGE");
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 16 });
            return Evaluate(document.RootElement);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { return new("INCONCLUSIVE", "EVIDENCE_UNREADABLE"); }
    }

    public static Result Evaluate(JsonElement root)
    {
        try
        {
            if (!UniqueKeys(root)) return new("INCONCLUSIVE", "DUPLICATE_FIELD");
            if (root.ValueKind != JsonValueKind.Object || Text(root, "schema") != "aegisbrowser-v42-evidence-v1")
                return new("INCONCLUSIVE", "INVALID_SCHEMA");
            var observer = Object(root, "observer");
            if (Bool(observer, "attempted") == false) return new("NOT_RUN", "NOT_ATTEMPTED");
            if (Bool(observer, "blocked") == true) return new("BLOCKED", "OBSERVER_BLOCKED");
            if (Bool(observer, "failed") == true) return new("FAIL", "OBSERVER_REPORTED_FAILURE");
            if (Bool(observer, "attempted") != true || Bool(observer, "blocked") != false || Bool(observer, "failed") != false)
                return new("INCONCLUSIVE", "OBSERVER_STATE_UNVERIFIED");
            if (Bool(observer, "captureComplete") != true) return new("INCONCLUSIVE", "CAPTURE_INCOMPLETE");
            if (Bool(observer, "forcedTermination") == true) return new("FAIL", "FORCED_TERMINATION");
            if (Bool(observer, "forcedTermination") != false) return new("INCONCLUSIVE", "TERMINATION_UNKNOWN");
            if (Bool(observer, "manifestVerified") != true) return new("INCONCLUSIVE", "MANIFEST_UNVERIFIED");
            var process = Object(observer, "process");
            var processHash = Text(process, "executableSha256");
            var processStart = Text(process, "startTimeUtc");
            if (Bool(process, "identityVerified") != true || Bool(process, "started") != true ||
                Number(process, "pid") is not long pid || pid <= 0 || pid > int.MaxValue ||
                !Guid.TryParse(Text(process, "profileId"), out var expectedProfile) || expectedProfile == Guid.Empty ||
                processHash is not { Length: 64 } || !processHash.All(Uri.IsHexDigit) ||
                !DateTimeOffset.TryParse(processStart, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var startTime) || startTime.Year < 2000 || startTime.Offset != TimeSpan.Zero)
                return new("INCONCLUSIVE", "PROCESS_IDENTITY_UNVERIFIED");
            if (Bool(process, "exited") != true) return new("INCONCLUSIVE", "PROCESS_EXIT_UNOBSERVED");
            var exitCode = Number(process, "exitCode");
            if (exitCode is null) return new("INCONCLUSIVE", "EXIT_CODE_UNAVAILABLE");
            if (exitCode != 0) return new("FAIL", "NONZERO_PROCESS_EXIT");
            var scenario = Object(root, "scenario");
            var requested = Text(scenario, "requestedScenario");
            var actual = Text(scenario, "actualScenario");
            if (requested is null || !Scenarios.Contains(requested) || actual != requested)
                return new("INCONCLUSIVE", "SCENARIO_IDENTITY_UNVERIFIED");
            if (Bool(scenario, "preconditionsVerified") != true)
                return new("INCONCLUSIVE", "PRECONDITIONS_UNVERIFIED");
            if (Text(scenario, "scenarioOutcome") != "COMPLETED")
                return new("INCONCLUSIVE", "SCENARIO_NOT_COMPLETED");
            var injected = Bool(scenario, "injectedFailure");
            if (injected != (requested == "PartialInitializationFailure"))
                return new("INCONCLUSIVE", "FAILURE_KIND_UNVERIFIED");
            if (!root.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array ||
                events.GetArrayLength() is < 1 or > 1024)
                return new("INCONCLUSIVE", "EVENTS_MISSING_OR_TRUNCATED");

            long previousSequence = 0, previousTicks = -1;
            var records = new List<Item>();
            Guid? profile = null;
            long? ownerThread = null;
            var scenarioValue = (int)Enum.Parse<WebView2Scenario>(requested);
            foreach (var e in events.EnumerateArray())
            {
                var sequence = Number(e, "Sequence");
                var ticks = Number(e, "MonotonicTicks");
                var rawKind = Number(e, "Kind");
                var host = Number(e, "HostId");
                var owner = Number(e, "OwnerThreadId");
                var managed = Number(e, "ManagedThreadId");
                var rawProfile = Text(e, "ProfileId");
                var rawTime = Text(e, "TimestampUtc");
                if (sequence is null || ticks is null || rawKind is null || sequence != previousSequence + 1 || ticks < previousTicks ||
                    rawKind < int.MinValue || rawKind > int.MaxValue || !Enum.IsDefined(typeof(WebView2Diagnostics.Event), (int)rawKind))
                    return new("INCONCLUSIVE", "EVENT_ORDER_OR_KIND_INVALID");
                if (!Guid.TryParse(rawProfile, out var parsedProfile) || parsedProfile != expectedProfile ||
                    !DateTimeOffset.TryParse(rawTime, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.RoundtripKind, out var timestamp) || timestamp.Year < 2000 || timestamp.Offset != TimeSpan.Zero ||
                    (profile is not null && profile != parsedProfile) || Number(e, "RequestedScenario") != scenarioValue ||
                    owner is null || owner <= 0 || managed != owner || Bool(e, "IsSta") != true || (ownerThread is not null && ownerThread != owner) ||
                    (host is not null && host is not (1 or 2)))
                    return new("INCONCLUSIVE", "EVENT_IDENTITY_OR_THREAD_UNVERIFIED");
                profile = parsedProfile;
                ownerThread = owner;
                previousSequence = sequence.Value; previousTicks = ticks.Value;
                records.Add(new Item((WebView2Diagnostics.Event)(int)rawKind.Value, host,
                    Number(e, "Operations"), Number(e, "Deferrals"), Number(e, "ErrorCode")));
            }
            var kinds = records.Select(r => r.Kind).ToList();
            if (!HasInOrder(kinds, WebView2Diagnostics.Event.ScenarioRequested,
                WebView2Diagnostics.Event.ScenarioPreconditionsMet, WebView2Diagnostics.Event.FormCloseRequested,
                WebView2Diagnostics.Event.FormClosed, WebView2Diagnostics.Event.ScenarioCompleted,
                WebView2Diagnostics.Event.MessageLoopReturned, WebView2Diagnostics.Event.ProcessExitIntent) ||
                records.Any(r => r.Kind is WebView2Diagnostics.Event.ScenarioPreconditionsFailed or WebView2Diagnostics.Event.ScenarioIncomplete))
                return new("INCONCLUSIVE", "FORM_SEQUENCE_NOT_OBSERVED");
            foreach (var terminal in new[] { WebView2Diagnostics.Event.ScenarioRequested, WebView2Diagnostics.Event.ScenarioPreconditionsMet,
                WebView2Diagnostics.Event.FormClosed, WebView2Diagnostics.Event.ScenarioCompleted,
                WebView2Diagnostics.Event.MessageLoopReturned, WebView2Diagnostics.Event.ProcessExitIntent })
                if (records.Count(r => r.Kind == terminal && r.Host is null) != 1)
                    return new("INCONCLUSIVE", "FORM_EVENT_COUNT_UNVERIFIED");
            if (records.Last(r => r.Kind == WebView2Diagnostics.Event.ProcessExitIntent).ErrorCode != 0)
                return new("INCONCLUSIVE", "EXIT_INTENT_UNVERIFIED");
            if (requested == "DrainTimeout")
                return new("INCONCLUSIVE", "TIMEOUT_IS_NOT_SUCCESSFUL_SHUTDOWN");
            if (kinds.Contains(WebView2Diagnostics.Event.DrainTimedOut))
                return new("FAIL", "UNEXPECTED_DRAIN_TIMEOUT");
            if (kinds.Contains(WebView2Diagnostics.Event.DisposalFailed)) return new("FAIL", "DISPOSAL_FAILED");
            if (requested == "RepeatedClose" && !kinds.Contains(WebView2Diagnostics.Event.FormCloseRepeated))
                return new("INCONCLUSIVE", "REPEATED_CLOSE_NOT_OBSERVED");
            foreach (var hostId in new long[] { 1, 2 })
            {
                var host = records.Where(r => r.Host == hostId).Select(r => r.Kind).ToList();
                if (host.Count(k => k == WebView2Diagnostics.Event.ControlCreated) != 1 ||
                    host.Count(k => k == WebView2Diagnostics.Event.Initializing) != 1 ||
                    host.Count(k => k == WebView2Diagnostics.Event.DisposalStarted) != 1 ||
                    host.Count(k => k == WebView2Diagnostics.Event.Disposed) != 1 ||
                    !HasInOrder(host, WebView2Diagnostics.Event.ControlCreated, WebView2Diagnostics.Event.Initializing,
                        WebView2Diagnostics.Event.CloseRequested, WebView2Diagnostics.Event.DrainStarted,
                        WebView2Diagnostics.Event.DrainCompleted, WebView2Diagnostics.Event.DisposalStarted,
                        WebView2Diagnostics.Event.Disposed))
                    return new("INCONCLUSIVE", "HOST_SHUTDOWN_SEQUENCE_UNVERIFIED");
                var drained = records.Single(r => r.Host == hostId && r.Kind == WebView2Diagnostics.Event.DrainCompleted);
                if (drained.Operations != 0 || drained.Deferrals != 0)
                    return new("INCONCLUSIVE", "TRACKED_DRAIN_UNVERIFIED");
                if (requested == "PartialInitializationFailure" && hostId == 1)
                {
                    if (!HasInOrder(host, WebView2Diagnostics.Event.InjectedInitializationFailure, WebView2Diagnostics.Event.InitializationFailed))
                        return new("INCONCLUSIVE", "INJECTED_FAILURE_NOT_OBSERVED");
                }
                else if (!host.Contains(WebView2Diagnostics.Event.Ready) || host.Contains(WebView2Diagnostics.Event.InitializationFailed))
                    return new("INCONCLUSIVE", "HOST_INITIALIZATION_UNVERIFIED");
                var initialized = requested == "PartialInitializationFailure" && hostId == 1
                    ? WebView2Diagnostics.Event.InitializationFailed : WebView2Diagnostics.Event.Ready;
                if (records.FindIndex(r => r.Host == hostId && r.Kind == initialized) >=
                    records.FindIndex(r => r.Kind == WebView2Diagnostics.Event.ScenarioPreconditionsMet))
                    return new("INCONCLUSIVE", "INITIALIZATION_PRECONDITION_ORDER_UNVERIFIED");
                var barrierRequired = hostId == 1 && requested is "OnePending" or "BothPending" or "RepeatedClose" ||
                    hostId == 2 && requested == "BothPending";
                if (barrierRequired && !HasInOrder(host, WebView2Diagnostics.Event.ScenarioBarrierAcquired,
                    WebView2Diagnostics.Event.CloseRequested, WebView2Diagnostics.Event.DrainStarted,
                    WebView2Diagnostics.Event.ScenarioBarrierReleaseRequested, WebView2Diagnostics.Event.ScenarioBarrierReleased,
                    WebView2Diagnostics.Event.DrainCompleted))
                    return new("INCONCLUSIVE", "PENDING_WORK_NOT_OBSERVED");
                if (barrierRequired && !records.Any(r => r.Host == hostId && r.Kind == WebView2Diagnostics.Event.ScenarioBarrierAcquired && r.Operations > 0))
                    return new("INCONCLUSIVE", "BARRIER_WORK_NOT_OBSERVED");
                if (barrierRequired && records.FindIndex(r => r.Host == hostId && r.Kind == WebView2Diagnostics.Event.ScenarioBarrierAcquired) >=
                    records.FindIndex(r => r.Kind == WebView2Diagnostics.Event.ScenarioPreconditionsMet))
                    return new("INCONCLUSIVE", "BARRIER_PRECONDITION_ORDER_UNVERIFIED");
            }
            var firstDisposed = records.FindIndex(r => r.Host == 1 && r.Kind == WebView2Diagnostics.Event.Disposed);
            var secondDisposing = records.FindIndex(r => r.Host == 2 && r.Kind == WebView2Diagnostics.Event.DisposalStarted);
            var formClosed = records.FindIndex(r => r.Kind == WebView2Diagnostics.Event.FormClosed);
            var secondDisposed = records.FindIndex(r => r.Host == 2 && r.Kind == WebView2Diagnostics.Event.Disposed);
            if (firstDisposed < 0 || secondDisposing <= firstDisposed || formClosed <= secondDisposed)
                return new("INCONCLUSIVE", "SEQUENTIAL_DISPOSAL_UNVERIFIED");
            return new("PASS", "OBSERVATIONS_CONSISTENT_NOT_NATIVE_QUIESCENCE");
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or OverflowException)
        { return new("INCONCLUSIVE", "INVALID_EVIDENCE"); }
    }

    private sealed record Item(WebView2Diagnostics.Event Kind, long? Host, long? Operations, long? Deferrals, long? ErrorCode);

    private static bool UniqueKeys(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array) return value.EnumerateArray().All(UniqueKeys);
        if (value.ValueKind != JsonValueKind.Object) return true;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in value.EnumerateObject()) if (!seen.Add(p.Name) || !UniqueKeys(p.Value)) return false;
        return true;
    }
    private static JsonElement Object(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Object ? p : default;
    private static string? Text(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    private static bool? Bool(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var p) && p.ValueKind is JsonValueKind.True or JsonValueKind.False ? p.GetBoolean() : null;
    private static long? Number(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt64(out var n) ? n : null;
    private static bool HasInOrder(List<WebView2Diagnostics.Event> values, params WebView2Diagnostics.Event[] required)
    {
        var next = 0;
        foreach (var value in values) if (value == required[next] && ++next == required.Length) return true;
        return false;
    }
}
