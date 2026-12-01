using System.Text.Json;
using System.Text.Json.Nodes;
using AegisBrowser.Core;
using AegisBrowser.V42Evidence;

int checks = 0;
void Check(bool condition) { checks++; if (!condition) throw new Exception("Evidence check " + checks + " failed."); }
JsonObject Normal()
{
    var events = new List<(WebView2Diagnostics.Event Kind, int? Host)>
    {
        (WebView2Diagnostics.Event.ScenarioRequested, null),
        (WebView2Diagnostics.Event.ControlCreated, 1), (WebView2Diagnostics.Event.Initializing, 1), (WebView2Diagnostics.Event.Ready, 1),
        (WebView2Diagnostics.Event.ControlCreated, 2), (WebView2Diagnostics.Event.Initializing, 2), (WebView2Diagnostics.Event.Ready, 2),
        (WebView2Diagnostics.Event.ScenarioPreconditionsMet, null), (WebView2Diagnostics.Event.FormCloseRequested, null),
        (WebView2Diagnostics.Event.CloseRequested, 1), (WebView2Diagnostics.Event.DrainStarted, 1),
        (WebView2Diagnostics.Event.DrainCompleted, 1), (WebView2Diagnostics.Event.DisposalStarted, 1), (WebView2Diagnostics.Event.Disposed, 1),
        (WebView2Diagnostics.Event.CloseRequested, 2), (WebView2Diagnostics.Event.DrainStarted, 2),
        (WebView2Diagnostics.Event.DrainCompleted, 2), (WebView2Diagnostics.Event.DisposalStarted, 2), (WebView2Diagnostics.Event.Disposed, 2),
        (WebView2Diagnostics.Event.FormClosed, null), (WebView2Diagnostics.Event.ScenarioCompleted, null),
        (WebView2Diagnostics.Event.MessageLoopReturned, null), (WebView2Diagnostics.Event.ProcessExitIntent, null)
    };
    return JsonNode.Parse(JsonSerializer.Serialize(new
    {
        schema = "aegisbrowser-v42-evidence-v1",
        observer = new { attempted = true, blocked = false, failed = false, captureComplete = true, manifestVerified = true,
            forcedTermination = false, process = new { identityVerified = true, started = true, exited = true, exitCode = 0,
                pid = 123, startTimeUtc = "2026-11-30T00:00:00+00:00", executableSha256 = new string('A', 64),
                profileId = "11111111-1111-1111-1111-111111111111" } },
        scenario = new { requestedScenario = "Normal", actualScenario = "Normal", preconditionsVerified = true,
            scenarioOutcome = "COMPLETED", injectedFailure = false },
        events = events.Select((value, i) => new { Sequence = i + 1, MonotonicTicks = i + 1, Kind = (int)value.Kind,
            HostId = value.Host, OwnerThreadId = 1, ManagedThreadId = 1, IsSta = true, ProfileId = "11111111-1111-1111-1111-111111111111",
            TimestampUtc = "2026-11-30T00:00:00+00:00",
            RequestedScenario = 0, Operations = value.Host is null ? (int?)null : 0,
            Deferrals = value.Host is null ? (int?)null : 0, ErrorCode = value.Kind == WebView2Diagnostics.Event.ProcessExitIntent ? (int?)0 : null })
    }))!.AsObject();
}
Result Eval(JsonObject value) => EvidenceEvaluation.Evaluate(JsonSerializer.SerializeToElement(value));
JsonObject Scenario(string name, int scenarioNumber, params int[] barrierHosts)
{
    var result = Normal();
    result["scenario"]!["requestedScenario"] = name;
    result["scenario"]!["actualScenario"] = name;
    var items = result["events"]!.AsArray();
    int Find(WebView2Diagnostics.Event kind, int? host = null) =>
        Enumerable.Range(0, items.Count).Single(i => items[i]!["Kind"]!.GetValue<int>() == (int)kind &&
            (host is null || items[i]!["HostId"]?.GetValue<int>() == host));
    JsonNode NewEvent(WebView2Diagnostics.Event kind, int? host, int operations = 0)
    {
        var template = items[1]!.DeepClone();
        template["Kind"] = (int)kind; template["HostId"] = host;
        template["Operations"] = operations; return template;
    }
    foreach (var host in barrierHosts)
    {
        var before = Find(WebView2Diagnostics.Event.ScenarioPreconditionsMet);
        items.Insert(before, NewEvent(WebView2Diagnostics.Event.OperationAcquired, host, 1));
        items.Insert(before + 1, NewEvent(WebView2Diagnostics.Event.ScenarioBarrierAcquired, host, 1));
        var after = Find(WebView2Diagnostics.Event.DrainStarted, host) + 1;
        if (name == "RepeatedClose" && host == 1) items.Insert(after++, NewEvent(WebView2Diagnostics.Event.FormCloseRepeated, null));
        items.Insert(after++, NewEvent(WebView2Diagnostics.Event.ScenarioBarrierReleaseRequested, host, 1));
        items.Insert(after++, NewEvent(WebView2Diagnostics.Event.OperationReleased, host));
        items.Insert(after, NewEvent(WebView2Diagnostics.Event.ScenarioBarrierReleased, host));
    }
    if (name == "PartialInitializationFailure")
    {
        result["scenario"]!["injectedFailure"] = true;
        var ready = Find(WebView2Diagnostics.Event.Ready, 1);
        items[ready]!["Kind"] = (int)WebView2Diagnostics.Event.InjectedInitializationFailure;
        items.Insert(ready + 1, NewEvent(WebView2Diagnostics.Event.InitializationFailed, 1));
    }
    for (var i = 0; i < items.Count; i++)
    {
        items[i]!["Sequence"] = i + 1; items[i]!["MonotonicTicks"] = i + 1;
        items[i]!["RequestedScenario"] = scenarioNumber;
    }
    return result;
}

Check(Eval(Normal()).Status == "PASS");
Check(Eval(Scenario("OnePending", 1, 1)).Status == "PASS");
Check(Eval(Scenario("BothPending", 2, 1, 2)).Status == "PASS");
Check(Eval(Scenario("RepeatedClose", 3, 1)).Status == "PASS");
Check(Eval(Scenario("PartialInitializationFailure", 4)).Status == "PASS");
var missing = Normal(); missing["events"] = null;
Check(Eval(missing).Status == "INCONCLUSIVE");
var notRun = Normal(); notRun["observer"]!["attempted"] = false;
Check(Eval(notRun).Status == "NOT_RUN");
var blocked = Normal(); blocked["observer"]!["blocked"] = true;
Check(Eval(blocked).Status == "BLOCKED");
var failed = Normal(); failed["observer"]!["failed"] = true;
Check(Eval(failed).Status == "FAIL");
var truncated = Normal(); truncated["observer"]!["captureComplete"] = false;
Check(Eval(truncated).Status == "INCONCLUSIVE");
var badManifest = Normal(); badManifest["observer"]!["manifestVerified"] = false;
Check(Eval(badManifest).Status == "INCONCLUSIVE");
var unknownProcess = Normal(); unknownProcess["observer"]!["process"]!["pid"] = 0;
Check(Eval(unknownProcess).Status == "INCONCLUSIVE");
var badBinary = Normal(); badBinary["observer"]!["process"]!["executableSha256"] = "not-a-sha256";
Check(Eval(badBinary).Status == "INCONCLUSIVE");
var wrongTarget = Normal(); wrongTarget["observer"]!["process"]!["profileId"] = Guid.NewGuid().ToString("D");
Check(Eval(wrongTarget).Status == "INCONCLUSIVE");
var timeout = Normal(); timeout["observer"]!["process"]!["exited"] = false;
Check(Eval(timeout).Status == "INCONCLUSIVE");
var incomplete = Normal(); incomplete["scenario"]!["scenarioOutcome"] = "INCOMPLETE";
Check(Eval(incomplete).Status == "INCONCLUSIVE");
var unknownExit = Normal(); unknownExit["observer"]!["process"]!["exitCode"] = null;
Check(Eval(unknownExit).Status == "INCONCLUSIVE");
var nonzero = Normal(); nonzero["observer"]!["process"]!["exitCode"] = 1;
Check(Eval(nonzero).Status == "FAIL");
var forced = Normal(); forced["observer"]!["forcedTermination"] = true;
Check(Eval(forced).Status == "FAIL");
var mismatch = Normal(); mismatch["scenario"]!["actualScenario"] = "OnePending";
Check(Eval(mismatch).Status == "INCONCLUSIVE");
var noPrecondition = Normal(); noPrecondition["scenario"]!["preconditionsVerified"] = false;
Check(Eval(noPrecondition).Status == "INCONCLUSIVE");
var outOfOrder = Normal(); outOfOrder["events"]![2]!["Sequence"] = 1;
Check(Eval(outOfOrder).Status == "INCONCLUSIVE");
var wrongOwner = Normal(); wrongOwner["events"]![2]!["ManagedThreadId"] = 2;
Check(Eval(wrongOwner).Status == "INCONCLUSIVE");
var notSta = Normal(); notSta["events"]![2]!["IsSta"] = false;
Check(Eval(notSta).Status == "INCONCLUSIVE");
var wrongProfile = Normal(); wrongProfile["events"]![2]!["ProfileId"] = Guid.NewGuid().ToString("D");
Check(Eval(wrongProfile).Status == "INCONCLUSIVE");
var wrongIntent = Normal(); wrongIntent["events"]!.AsArray()[^1]!["ErrorCode"] = 1;
Check(Eval(wrongIntent).Status == "INCONCLUSIVE");
var missingLoopReturn = Normal();
var loopEvent = missingLoopReturn["events"]!.AsArray().Single(e => e!["Kind"]!.GetValue<int>() == (int)WebView2Diagnostics.Event.MessageLoopReturned)!;
loopEvent["Kind"] = (int)WebView2Diagnostics.Event.FormCloseRepeated;
Check(Eval(missingLoopReturn).Status == "INCONCLUSIVE");
var doubleDispose = Normal(); doubleDispose["events"]![12]!["Kind"] = (int)WebView2Diagnostics.Event.Disposed;
Check(Eval(doubleDispose).Status == "INCONCLUSIVE");
var drainTimeout = Normal(); drainTimeout["scenario"]!["requestedScenario"] = "DrainTimeout";
drainTimeout["scenario"]!["actualScenario"] = "DrainTimeout";
Check(Eval(drainTimeout).Status == "INCONCLUSIVE");
var unrelated = Normal(); unrelated["scenario"]!["requestedScenario"] = "OnePending";
unrelated["scenario"]!["actualScenario"] = "OnePending";
Check(Eval(unrelated).Status == "INCONCLUSIVE");
using var duplicate = JsonDocument.Parse("{\"schema\":\"aegisbrowser-v42-evidence-v1\",\"schema\":\"aegisbrowser-v42-evidence-v1\"}");
Check(EvidenceEvaluation.Evaluate(duplicate.RootElement).Status == "INCONCLUSIVE");
Check(EvidenceEvaluation.EvaluateFile(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).Status == "NOT_RUN");
var fixtureRoot = Path.Combine(Environment.CurrentDirectory, "artifacts", "v42-evidence-tests", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(fixtureRoot);
var stdoutPath = Path.Combine(fixtureRoot, "synthetic-stdout.txt");
var observerPath = Path.Combine(fixtureRoot, "synthetic-observer.json");
var fixture = Normal();
var lines = fixture["events"]!.AsArray().Select(x => "QUALIFICATION_EVENT " + x!.ToJsonString()).ToList();
lines.Add("QUALIFICATION_SCENARIO " + fixture["scenario"]!.ToJsonString());
File.WriteAllLines(stdoutPath, lines);
File.WriteAllText(observerPath, fixture["observer"]!.ToJsonString());
var collected = EvidenceCollection.Collect(stdoutPath, observerPath);
using (var evidence = JsonDocument.Parse(collected)) Check(EvidenceEvaluation.Evaluate(evidence.RootElement).Status == "PASS");
File.AppendAllText(stdoutPath, Environment.NewLine + lines[^1]);
try { _ = EvidenceCollection.Collect(stdoutPath, observerPath); Check(false); }
catch (InvalidDataException) { Check(true); }
Console.WriteLine("V42_EVIDENCE_CHECKS=" + checks);
