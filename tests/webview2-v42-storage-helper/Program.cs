using AegisBrowser;
using AegisBrowser.Core;
using System.Text.Json;

var requestId = Guid.NewGuid();
var marker = Guid.NewGuid();
var source = WebView2QualificationPolicy.First;
var checks = 0;
void Check(bool value, string name) { if (!value) throw new Exception(name); checks++; }
bool Parse(string from, string json, WebView2StorageProbe.Operation operation, out WebView2StorageProbe.Report? report) =>
    WebView2StorageProbe.TryParse(from, source, json, requestId, operation, out report);
var script = WebView2StorageProbe.BuildScript(WebView2StorageProbe.Operation.Write, marker, requestId);
Check(script.Contains("globalThis.AegisStorageProbe", StringComparison.Ordinal), "embedded probe available");
Check(script.Contains("writeWithPositiveControls", StringComparison.Ordinal), "write operation selected");
var mechanisms = new[] { "cookie", "httpOnlyCookie", "localStorage", "sessionStorage", "indexedDB", "cacheStorage", "serviceWorker" };
var write = mechanisms.ToDictionary(x => x, _ => new { status = "POSITIVE_CONTROL_PASS" });
var writeJson = JsonSerializer.Serialize(new { id = requestId.ToString("D"), status = "ok", result = write });
Check(Parse(source, writeJson, WebView2StorageProbe.Operation.Write, out var positive) && positive!.Observations.Count == 7, "valid positive controls");
Check(!Parse(WebView2QualificationPolicy.Second, writeJson, WebView2StorageProbe.Operation.Write, out _), "wrong navigation rejected");
Check(!Parse(source, writeJson, WebView2StorageProbe.Operation.Inspect, out _), "wrong operation rejected");
Check(!Parse(source, writeJson.Replace(requestId.ToString("D"), Guid.NewGuid().ToString("D")), WebView2StorageProbe.Operation.Write, out _), "wrong request rejected");
Check(!Parse(source, new string(' ', 4097), WebView2StorageProbe.Operation.Write, out _), "oversized message rejected");
var inspect = mechanisms.ToDictionary(x => x, _ => new { status = "OBSERVED", exists = true, matches = false });
var inspectJson = JsonSerializer.Serialize(new { id = requestId.ToString("D"), status = "ok", result = inspect });
Check(Parse(source, inspectJson, WebView2StorageProbe.Operation.Inspect, out var observed) && observed!.Observations.All(x => x.Exists == true && x.Matches == false), "valid negative observations");
Check(!Parse(source, inspectJson.Replace("\"exists\":true,\"matches\":false", "\"exists\":false,\"matches\":true"), WebView2StorageProbe.Operation.Inspect, out _), "inconsistent result rejected");
Check(!Parse(source, writeJson.Replace("\"status\":\"ok\"", "\"status\":\"ok\",\"status\":\"ok\""), WebView2StorageProbe.Operation.Write, out _), "duplicate field rejected");
Check(!Parse(source, writeJson.Replace("\"status\":\"ok\"", "\"status\":\"ok\",\"url\":\"private\""), WebView2StorageProbe.Operation.Write, out _), "unexpected content rejected");
var error = JsonSerializer.Serialize(new { id = requestId.ToString("D"), status = "error" });
Check(Parse(source, error, WebView2StorageProbe.Operation.Write, out var failure) && failure!.ScriptFailed, "script failure reported");
var unsupported = mechanisms.ToDictionary(x => x, x => new { status = x == "serviceWorker" ? "UNSUPPORTED" : "POSITIVE_CONTROL_PASS" });
Check(Parse(source, JsonSerializer.Serialize(new { id = requestId.ToString("D"), status = "ok", result = unsupported }), WebView2StorageProbe.Operation.Write, out var unsupportedResult) && unsupportedResult!.Observations.Single(x => x.Mechanism == "serviceWorker").Status == "UNSUPPORTED", "worker unsupported preserved");
var badUnsupported = mechanisms.ToDictionary(x => x, x => new { status = x == "httpOnlyCookie" ? "UNSUPPORTED" : "POSITIVE_CONTROL_PASS" });
Check(!Parse(source, JsonSerializer.Serialize(new { id = requestId.ToString("D"), status = "ok", result = badUnsupported }), WebView2StorageProbe.Operation.Write, out _), "unexpected unsupported refused");
foreach (var entry in new[] {
    ("registration", WebView2StorageProbe.WorkerFailureStage.Registration),
    ("lookup", WebView2StorageProbe.WorkerFailureStage.Lookup),
    ("activation", WebView2StorageProbe.WorkerFailureStage.Activation),
    ("messaging", WebView2StorageProbe.WorkerFailureStage.Messaging),
    ("worker_execution", WebView2StorageProbe.WorkerFailureStage.WorkerExecution) })
{
    var staged = mechanisms.ToDictionary(x => x, x => x == "serviceWorker"
        ? (object)new { status = "ERROR", failureStage = entry.Item1 } : new { status = "POSITIVE_CONTROL_PASS" });
    var stagedJson = JsonSerializer.Serialize(new { id = requestId.ToString("D"), status = "ok", result = staged });
    Check(Parse(source, stagedJson, WebView2StorageProbe.Operation.Write, out var stageReport) &&
        stageReport!.Observations.Single(x => x.Mechanism == "serviceWorker").FailureStage == entry.Item2,
        "allowlisted worker failure stage");
    Check(!Parse(source, stagedJson.Replace(entry.Item1, "https://private.invalid/secret"), WebView2StorageProbe.Operation.Write, out _),
        "arbitrary worker failure stage rejected");
}
var wrongStage = mechanisms.ToDictionary(x => x, x => x == "cookie"
    ? (object)new { status = "ERROR", failureStage = "registration" } : new { status = "POSITIVE_CONTROL_PASS" });
Check(!Parse(source, JsonSerializer.Serialize(new { id = requestId.ToString("D"), status = "ok", result = wrongStage }), WebView2StorageProbe.Operation.Write, out _),
    "stage refused for other mechanism");
bool Respond(string? uri, string? method, WebView2StorageProbe.Operation op, Guid value, string? cookie, out WebView2StorageResources.Response? r) => WebView2StorageResources.TryRespond(uri, method, op, value, cookie, out r);
Check(Respond(WebView2StorageResources.WriteUrl, "GET", WebView2StorageProbe.Operation.Write, marker, null, out var set) && set!.StatusCode == 200 && set.Headers.Contains("HttpOnly;", StringComparison.Ordinal) && set.Headers.Contains("Secure;", StringComparison.Ordinal), "fixed HttpOnly response");
Check(!Respond(WebView2StorageResources.WriteUrl, "GET", WebView2StorageProbe.Operation.Inspect, marker, null, out _), "inspect cannot write cookie");
Check(!Respond(WebView2StorageResources.WriteUrl + "?x=1", "GET", WebView2StorageProbe.Operation.Write, marker, null, out _), "query rejected");
Check(!Respond(WebView2StorageResources.WriteUrl, "POST", WebView2StorageProbe.Operation.Write, marker, null, out _), "unsupported method rejected");
Check(!Respond(WebView2StorageResources.WriteUrl, "GET", WebView2StorageProbe.Operation.Write, Guid.Empty, null, out _), "empty marker rejected");
Check(Respond(WebView2StorageResources.ReadUrl, "GET", WebView2StorageProbe.Operation.Inspect, marker, null, out var missingHeader) && missingHeader!.StatusCode == 503, "missing sentinel inconclusive");
var sentinel = WebView2StorageResources.SentinelName + "=1";
Check(Respond(WebView2StorageResources.ReadUrl, "GET", WebView2StorageProbe.Operation.Inspect, marker, sentinel, out var absent) && System.Text.Encoding.UTF8.GetString(absent!.Body) == "{\"exists\":false,\"matches\":false}", "proven absent cookie");
var cookie = sentinel + "; " + WebView2StorageResources.CookieName + "=" + marker.ToString("D");
Check(Respond(WebView2StorageResources.ReadUrl, "GET", WebView2StorageProbe.Operation.Write, marker, cookie, out var match) && System.Text.Encoding.UTF8.GetString(match!.Body) == "{\"exists\":true,\"matches\":true}", "matching cookie observed");
Check(Respond(WebView2StorageResources.ReadUrl, "GET", WebView2StorageProbe.Operation.Inspect, Guid.NewGuid(), cookie, out var other) && System.Text.Encoding.UTF8.GetString(other!.Body) == "{\"exists\":true,\"matches\":false}", "other marker not matched");
Check(Respond(WebView2StorageResources.ReadUrl, "GET", WebView2StorageProbe.Operation.Inspect, marker, cookie + "; " + WebView2StorageResources.CookieName + "=x", out var dup) && dup!.StatusCode == 400, "duplicate cookie rejected");
Check(Respond(WebView2StorageResources.ReadUrl, "GET", WebView2StorageProbe.Operation.Inspect, marker, new string('a', 8193), out var tooLong) && tooLong!.StatusCode == 400, "oversized header rejected");
Check(Respond(WebView2StorageResources.WorkerUrl, "GET", WebView2StorageProbe.Operation.Write, marker, null, out var worker) && worker!.ContentType.StartsWith("text/javascript", StringComparison.Ordinal), "fixed worker script served");
Check(WebView2StorageResources.TryRespondWorkerScript(WebView2StorageResources.WorkerUrl, "GET", out var betweenProbes) &&
    betweenProbes!.StatusCode == 200 &&
    betweenProbes.Headers.Contains("Service-Worker-Allowed: /__aegis-v42/", StringComparison.Ordinal),
    "worker script remains available for Chromium update checks between probes");
Check(!WebView2StorageResources.TryRespondWorkerScript(WebView2StorageResources.ReadUrl, "GET", out _) &&
    !WebView2StorageResources.TryRespondWorkerScript(WebView2StorageResources.WorkerUrl, "POST", out _),
    "worker-only helper rejects non-worker endpoints and methods");
var inspectUnsupported = mechanisms.ToDictionary(x => x, x => x == "serviceWorker"
    ? (object)new { status = "UNSUPPORTED" } : new { status = "OBSERVED", exists = false, matches = false });
Check(Parse(source, JsonSerializer.Serialize(new { id = requestId.ToString("D"), status = "ok", result = inspectUnsupported }),
    WebView2StorageProbe.Operation.Inspect, out var inspectUnsupportedReport) &&
    inspectUnsupportedReport!.Observations.Single(x => x.Mechanism == "serviceWorker").Status == "UNSUPPORTED",
    "worker unsupported preserved during inspect (e.g. InPrivate SecurityError)");
Check(!Respond("https://example.com/__aegis-v42/sw.js", "GET", WebView2StorageProbe.Operation.Write, marker, null, out _), "external origin rejected");
Check(WebView2StorageResources.IsResourceUrl(WebView2StorageResources.ReadUrl) && !WebView2StorageResources.IsResourceUrl(WebView2StorageResources.ReadUrl + "?x=1"), "only exact storage endpoints classified");
Check(WebView2StorageResources.StorageCsp.Contains("default-src 'none'", StringComparison.Ordinal) &&
    WebView2StorageResources.StorageCsp.Contains("connect-src " + WebView2StorageResources.WriteUrl, StringComparison.Ordinal) &&
    !WebView2StorageResources.StorageCsp.Contains("connect-src 'self'", StringComparison.Ordinal), "qualification CSP has fixed endpoint allowances");
Console.WriteLine($"PASS: {checks} offline storage helper checks; no WebView2 runtime was used.");
