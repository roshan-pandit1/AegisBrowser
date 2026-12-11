using AegisBrowser.Core;
using L = AegisBrowser.Core.WebView2Lifecycle;

int checks = 0;
void Check(bool condition) { checks++; if (!condition) throw new Exception($"check {checks} failed"); }
var a = new L();
var b = new L();
Check(a.BeginInitialization());
Check(!a.BeginInitialization());
Check(a.Counts.Operations == 1);
Check(a.TryBeginWork(L.WorkKind.ApplicationOperation) is null);
Check(a.FinishInitialization(true));
Check(!a.FinishInitialization(true));
Check(a.State == L.Phase.Ready && b.State == L.Phase.Created);
var operation = a.TryBeginWork(L.WorkKind.ApplicationOperation)!;
var deferral = a.TryBeginWork(L.WorkKind.ResourceDeferral)!;
a.NavigationObservedStarting();
Check(a.Counts == (1, 1, 1));
Check(a.BeginClose());
Check(!a.BeginClose());
Check(a.TryBeginWork(L.WorkKind.ApplicationOperation) is null);
Check(await a.WaitForDrainAsync(TimeSpan.Zero) == L.DrainResult.TimedOut);
Check(!a.TryBeginDisposal());
operation.Dispose(); operation.Dispose();
Check(a.Counts == (0, 1, 1));
deferral.Dispose(); deferral.Dispose();
Check(await a.WaitForDrainAsync(TimeSpan.Zero) == L.DrainResult.Drained);
Check(a.Counts.ObservedNavigations == 1); // Observations are not native quiescence.
Check(a.TryBeginDisposal());
Check(!a.TryBeginDisposal());
a.FinishDisposal(true);
Check(a.State == L.Phase.Closed && !a.BeginClose());
Check(b.BeginInitialization());
Check(b.BeginClose());
Check(await b.WaitForDrainAsync(TimeSpan.Zero) == L.DrainResult.TimedOut);
Check(b.FinishInitialization(false));
Check(b.State == L.Phase.Closing);
Check(await b.WaitForDrainAsync(TimeSpan.Zero) == L.DrainResult.Drained);
Check(b.TryBeginDisposal());
b.FinishDisposal(false);
Check(b.State == L.Phase.Failed && !b.BeginClose());
Check(b.DisposalFailed && !b.TryBeginDisposal());
var c = new L();
Check(c.BeginInitialization() && c.FinishInitialization(false));
Check(!c.DisposalFailed); // Initialization failure still allows normal cleanup.
Check(c.State == L.Phase.Failed && c.BeginClose() && c.TryBeginDisposal());
c.FinishDisposal(true);
Check(c.State == L.Phase.Closed);
Check(!c.DisposalFailed);
var journal = new WebView2Diagnostics(2);
journal.Add(WebView2Diagnostics.Event.StorageWorkerFailureStage, 3);
Check(journal.Snapshot().Single().ErrorCode == 3);
try { journal.Add(WebView2Diagnostics.Event.StorageWorkerFailureStage, 6); Check(false); } catch (ArgumentOutOfRangeException) { Check(true); }
try { journal.Add(WebView2Diagnostics.Event.StorageWorkerFailureStage); Check(false); } catch (ArgumentOutOfRangeException) { Check(true); }
journal = new WebView2Diagnostics(2);
journal.Add(WebView2Diagnostics.Event.Initializing);
journal.Add(WebView2Diagnostics.Event.Ready);
journal.Add(WebView2Diagnostics.Event.DisposalFailed, unchecked((int)0x80004005));
var snapshot = journal.Snapshot();
Check(snapshot.Length == 2 && snapshot[0].Sequence == 2 && snapshot[0].Kind == WebView2Diagnostics.Event.Ready);
Check(snapshot[1].Sequence == 3 && snapshot[1].ErrorCode == unchecked((int)0x80004005));
snapshot[0] = default;
Check(journal.Snapshot()[0].Kind == WebView2Diagnostics.Event.Ready);
try { _ = new WebView2Diagnostics(0); Check(false); } catch (ArgumentOutOfRangeException) { Check(true); }
var observation = new WebView2Diagnostics(3);
var owner = Environment.CurrentManagedThreadId;
observation.Add(WebView2Diagnostics.Event.DeferralAcquired, ownerThreadId: owner, counts: (2, 1, 4), hostId: 7);
observation.Add(WebView2Diagnostics.Event.DeferralCompleted, ownerThreadId: owner, counts: (2, 1, 4));
observation.Add(WebView2Diagnostics.Event.DeferralTrackingReleased, ownerThreadId: owner, counts: (2, 0, 4));
var observed = observation.Snapshot();
Check(observed[0].Kind == WebView2Diagnostics.Event.DeferralAcquired && observed[0].ManagedThreadId == owner && observed[0].OwnerThreadId == owner && observed[0].HostId == 7);
Check(observed[0].Operations == 2 && observed[0].Deferrals == 1 && observed[0].ObservedNavigations == 4);
Check(observed[2].Kind == WebView2Diagnostics.Event.DeferralTrackingReleased && observed[2].Deferrals == 0);
Check(observed[0].TimestampUtc.Offset == TimeSpan.Zero && observed[0].MonotonicTicks <= observed[2].MonotonicTicks);
observation.Add(WebView2Diagnostics.Event.DeferralCompletionFailed, unchecked((int)0x80004005), owner, (2, 1, 4), 8);
observed = observation.Snapshot();
Check(observed.Length == 3 && observed[0].Sequence == 2 && observed[2].HostId == 8 && observed[2].ErrorCode == unchecked((int)0x80004005) && observed[2].Deferrals == 1);
var root = Path.GetFullPath(Path.Combine("artifacts", "webview2-v4-path-tests"));
var folderA = WebView2ProfilePaths.FolderFor(root, Guid.Parse("11111111-1111-1111-1111-111111111111"));
var folderB = WebView2ProfilePaths.FolderFor(root, Guid.Parse("22222222-2222-2222-2222-222222222222"));
Check(folderA != folderB && Path.GetDirectoryName(folderA) == root);
WebView2ProfilePaths.RequireDistinct([folderA, folderB]); Check(true);
try { WebView2ProfilePaths.RequireDistinct([folderA, folderA]); Check(false); } catch (IOException) { Check(true); }
try { WebView2ProfilePaths.RequireDistinct([folderA, Path.Combine(folderA, "nested")]); Check(false); } catch (IOException) { Check(true); }
try { _ = WebView2ProfilePaths.FolderFor(root, Guid.Empty); Check(false); } catch (ArgumentException) { Check(true); }
Directory.CreateDirectory(folderA);
WebView2ProfilePaths.CheckExistingDirectoryChain(folderA); Check(true);
try { WebView2ProfilePaths.CheckExistingDirectoryChain(Path.Combine(folderA, "missing")); Check(false); } catch (IOException) { Check(true); }
Console.WriteLine($"V4_LIFECYCLE={checks}");
