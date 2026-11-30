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
var mechanisms = new[] { "cookie", "localStorage", "sessionStorage", "indexedDB", "cacheStorage" };
var write = mechanisms.ToDictionary(x => x, _ => new { status = "POSITIVE_CONTROL_PASS" });
var writeJson = JsonSerializer.Serialize(new { id = requestId.ToString("D"), status = "ok", result = write });
Check(Parse(source, writeJson, WebView2StorageProbe.Operation.Write, out var positive) && positive!.Observations.Count == 5, "valid positive controls");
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
Console.WriteLine($"PASS: {checks} offline storage helper checks; no WebView2 runtime was used.");
