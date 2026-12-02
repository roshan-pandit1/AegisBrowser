using System.Text;
using System.Text.Json;
using AegisBrowser.Core;

namespace AegisBrowser;

// Development qualification helper. The host must subscribe to WebMessageReceived
// before executing the script and correlate it with the current tab/navigation.
// These in-page results are functional observations, not a security boundary.
internal static class WebView2StorageProbe
{
    internal enum Operation { Write, Inspect }
    internal enum WorkerFailureStage { Registration = 1, Lookup, Activation, Messaging, WorkerExecution }
    internal sealed record Observation(string Mechanism, string Status, bool? Exists, bool? Matches,
        WorkerFailureStage? FailureStage = null);
    internal sealed record Report(bool ScriptFailed, IReadOnlyList<Observation> Observations);

    internal const string ResourceName = "AegisBrowser.WebView2StorageProbe.js";
    private const int MaxMessageLength = 4096;
    private static readonly string[] Mechanisms = ["cookie", "httpOnlyCookie", "localStorage", "sessionStorage", "indexedDB", "cacheStorage", "serviceWorker"];

    // Only a nonempty GUID marker, nonempty request ID and an enum select behavior;
    // no caller-supplied source code, URL, or arbitrary data is interpolated.
    internal static string BuildScript(Operation operation, Guid marker, Guid requestId)
    {
        if (!Enum.IsDefined(operation)) throw new ArgumentOutOfRangeException(nameof(operation));
        if (marker == Guid.Empty) throw new ArgumentException("A synthetic marker is required.", nameof(marker));
        if (requestId == Guid.Empty) throw new ArgumentException("A request ID is required.", nameof(requestId));
        using var stream = typeof(WebView2StorageProbe).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("Embedded qualification probe is unavailable.");
        if (stream.Length > 32768) throw new InvalidOperationException("Embedded qualification probe is too large.");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var source = reader.ReadToEnd();
        var method = operation == Operation.Write ? "writeWithPositiveControls" : "inspectForMarker";
        var id = requestId.ToString("D");
        var value = marker.ToString("D");
        return source + "\n;(async()=>{try{const result=await globalThis.AegisStorageProbe." + method +
            "('" + value + "');globalThis.chrome.webview.postMessage(JSON.stringify({id:'" + id +
            "',status:'ok',result}));}catch(_){globalThis.chrome.webview.postMessage(JSON.stringify({id:'" + id +
            "',status:'error'}));}})();";
    }

    // Ignore messages from another navigation or request, oversized messages,
    // unknown fields and malformed values. No marker is returned or logged.
    internal static bool TryParse(string? source, string expectedSource, string? message,
        Guid requestId, Operation operation, out Report? report)
    {
        report = null;
        if (requestId == Guid.Empty || !Enum.IsDefined(operation) ||
            !WebView2QualificationPolicy.IsAllowedNavigation(expectedSource) || source != expectedSource ||
            string.IsNullOrEmpty(message) || message.Length > MaxMessageLength) return false;
        try
        {
            using var document = JsonDocument.Parse(message, new JsonDocumentOptions { MaxDepth = 5 });
            var root = document.RootElement;
            if (!OnlyFields(root, "id", "status", "result") ||
                !root.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String ||
                !Guid.TryParseExact(id.GetString(), "D", out var actualId) || actualId != requestId ||
                !root.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String) return false;
            if (status.GetString() == "error")
            {
                if (root.TryGetProperty("result", out _)) return false;
                report = new Report(true, []);
                return true;
            }
            if (status.GetString() != "ok" || !root.TryGetProperty("result", out var result) ||
                !OnlyFields(result, Mechanisms) || result.EnumerateObject().Count() != Mechanisms.Length) return false;
            var observations = new List<Observation>(Mechanisms.Length);
            foreach (var mechanism in Mechanisms)
            {
                if (!result.TryGetProperty(mechanism, out var item) || !OnlyFields(item, "status", "exists", "matches", "failureStage") ||
                    !item.TryGetProperty("status", out var itemStatus) || itemStatus.ValueKind != JsonValueKind.String) return false;
                var value = itemStatus.GetString();
                if (value == "ERROR" || (mechanism == "serviceWorker" && value == "UNSUPPORTED"))
                {
                    WorkerFailureStage? failureStage = null;
                    if (item.EnumerateObject().Count() != 1)
                    {
                        if (mechanism != "serviceWorker" || value != "ERROR" || item.EnumerateObject().Count() != 2 ||
                            !item.TryGetProperty("failureStage", out var stage) || stage.ValueKind != JsonValueKind.String) return false;
                        failureStage = stage.GetString() switch
                        {
                            "registration" => WorkerFailureStage.Registration,
                            "lookup" => WorkerFailureStage.Lookup,
                            "activation" => WorkerFailureStage.Activation,
                            "messaging" => WorkerFailureStage.Messaging,
                            "worker_execution" => WorkerFailureStage.WorkerExecution,
                            _ => null
                        };
                        if (failureStage is null) return false;
                    }
                    observations.Add(new(mechanism, value, null, null, failureStage));
                }
                else if (operation == Operation.Write && value is "POSITIVE_CONTROL_PASS" or "POSITIVE_CONTROL_FAIL")
                {
                    if (item.EnumerateObject().Count() != 1) return false;
                    observations.Add(new(mechanism, value, null, null));
                }
                else if (operation == Operation.Inspect && value == "OBSERVED" && item.EnumerateObject().Count() == 3 &&
                    item.TryGetProperty("exists", out var exists) && exists.ValueKind is JsonValueKind.True or JsonValueKind.False &&
                    item.TryGetProperty("matches", out var matches) && matches.ValueKind is JsonValueKind.True or JsonValueKind.False &&
                    (!matches.GetBoolean() || exists.GetBoolean()))
                {
                    observations.Add(new(mechanism, value, exists.GetBoolean(), matches.GetBoolean()));
                }
                else return false;
            }
            report = new Report(false, observations);
            return true;
        }
        catch (JsonException) { return false; }
    }

    private static bool OnlyFields(JsonElement element, params string[] allowed)
    {
        if (element.ValueKind != JsonValueKind.Object) return false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            if (!allowed.Contains(property.Name, StringComparer.Ordinal) || !names.Add(property.Name)) return false;
        return true;
    }
}
