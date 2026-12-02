using AegisBrowser.Core;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using L = AegisBrowser.Core.WebView2Lifecycle;
int count = 0;
void Check(bool value) { if (!value) throw new Exception("Scenario check failed: " + (count + 1)); count++; }
void Reject(params string[] args) { try { BrowserEngineSelection.Parse(args); } catch (ArgumentException) { count++; return; } throw new Exception("Expected scenario refusal: " + (count + 1)); }
var profile = Guid.NewGuid();
var profileArg = "--qualification-profile=" + profile.ToString("D");
Check(BrowserEngineSelection.Parse([]).Engine == BrowserEngine.CefSharp);
Check(BrowserEngineSelection.Parse(["--engine=webview2", profileArg]).Scenario is null);
foreach (var scenario in Enum.GetValues<WebView2Scenario>())
    Check(BrowserEngineSelection.Parse(["--engine=webview2", profileArg, "--lifecycle-scenario=" + scenario]).Scenario == scenario);
var storage = BrowserEngineSelection.Parse(["--engine=webview2", profileArg, "--storage-qualification=true", "--storage-inprivate=true"]);
Check(storage.StorageQualification && storage.StorageInPrivate);
Reject("--engine=webview2", profileArg, "--storage-inprivate=true");
Reject("--engine=webview2", profileArg, "--lifecycle-scenario=9");
Reject("--engine=webview2", profileArg, "--lifecycle-scenario=normal");
Reject("--engine=webview2", profileArg, "--lifecycle-scenario=Normal", "--lifecycle-scenario=OnePending");
Reject("--engine=webview2-main", profileArg, "--lifecycle-scenario=Normal");
Reject("--engine=webview2-main", profileArg, "--storage-qualification=true");
Reject("--engine=webview2", profileArg, "--storage-qualification=true", "--storage-qualification=true");
var lifecycle = new L();
Check(lifecycle.BeginInitialization() && lifecycle.FinishInitialization(true));
var operation = lifecycle.TryBeginWork(L.WorkKind.ApplicationOperation)!;
var barrier = new WebView2ScenarioBarrier();
var continuation = ContinueAsync();
async Task ContinueAsync() { await barrier.Completion; operation.Dispose(); }
Check(lifecycle.BeginClose());
Check(await lifecycle.WaitForDrainAsync(TimeSpan.Zero) == L.DrainResult.TimedOut);
Check(!barrier.Completion.IsCompleted && !lifecycle.TryBeginDisposal());
Check(barrier.TryRelease() && !barrier.TryRelease());
await continuation;
Check(await lifecycle.WaitForDrainAsync(TimeSpan.FromSeconds(1)) == L.DrainResult.Drained);
Check(lifecycle.TryBeginDisposal());
lifecycle.FinishDisposal(true);
// Independent controls can drain in sequence without releasing the other
// control's application-owned work.
var first = new L(); var second = new L();
Check(first.BeginInitialization() && first.FinishInitialization(true));
Check(second.BeginInitialization() && second.FinishInitialization(true));
var workA = first.TryBeginWork(L.WorkKind.ApplicationOperation)!;
var workB = second.TryBeginWork(L.WorkKind.ApplicationOperation)!;
Check(first.BeginClose() && second.BeginClose());
Check(await first.WaitForDrainAsync(TimeSpan.Zero) == L.DrainResult.TimedOut &&
      await second.WaitForDrainAsync(TimeSpan.Zero) == L.DrainResult.TimedOut);
workA.Dispose(); workA.Dispose();
Check(await first.WaitForDrainAsync(TimeSpan.Zero) == L.DrainResult.Drained &&
      await second.WaitForDrainAsync(TimeSpan.Zero) == L.DrainResult.TimedOut);
Check(first.TryBeginDisposal() && !second.TryBeginDisposal());
first.FinishDisposal(true); workB.Dispose();
Check(await second.WaitForDrainAsync(TimeSpan.Zero) == L.DrainResult.Drained && second.TryBeginDisposal());
second.FinishDisposal(true);
var journal = new WebView2Diagnostics(3, profile, WebView2Scenario.OnePending);
journal.Add(WebView2Diagnostics.Event.ScenarioRequested, ownerThreadId: Environment.CurrentManagedThreadId);
journal.Add(WebView2Diagnostics.Event.ScenarioPreconditionsMet, ownerThreadId: Environment.CurrentManagedThreadId);
journal.Add(WebView2Diagnostics.Event.FormCloseRequested, ownerThreadId: Environment.CurrentManagedThreadId);
journal.Add(WebView2Diagnostics.Event.FormCloseRepeated, ownerThreadId: Environment.CurrentManagedThreadId);
var records = journal.Snapshot();
Check(records.Length == 3 && records[0].Sequence == 2 && records[2].Sequence == 4);
Check(records.All(x => x.ProfileId == profile && x.RequestedScenario == WebView2Scenario.OnePending));
Check(records.Zip(records.Skip(1), (a,b) => b.MonotonicTicks >= a.MonotonicTicks).All(x => x));
if (args.Length == 2)
{
    using var app = new PEReader(File.OpenRead(args[0]));
    var metadata = app.GetMetadataReader();
    var types = metadata.TypeDefinitions.Select(h => metadata.GetString(metadata.GetTypeDefinition(h).Name)).ToHashSet();
    Check(types.Contains("WebView2QualificationHost") && types.Contains("WebView2QualificationForm"));
    Check(types.Contains("WebView2StorageResources") && types.Contains("WebView2StorageProbe"));
    Check(metadata.ManifestResources.Any(h => metadata.GetString(metadata.GetManifestResource(h).Name) == "AegisBrowser.WebView2StorageProbe.js"));
    using var core = new PEReader(File.OpenRead(args[1]));
    var coreMetadata = core.GetMetadataReader();
    var coreTypes = coreMetadata.TypeDefinitions.Select(h => coreMetadata.GetString(coreMetadata.GetTypeDefinition(h).Name)).ToHashSet();
    Check(coreTypes.Contains("WebView2Scenario") && coreTypes.Contains("WebView2ProfileReservation"));
}
Console.WriteLine("V42_SCENARIO_CHECKS=" + count);
