namespace AegisBrowser.Core;

// An allowlisted record format: no URLs, headers, paths, exception messages or
// page content can be supplied. These records are observations, not evidence
// that a WebView2 subprocess has stopped.
public sealed class WebView2Diagnostics
{
    public enum Event
    {
        Initializing, Ready, InitializationFailed, DeferralTrackingStarted,
        DeferralAcquired, DeferralAcquireFailed, DeferralResponseFailed, DeferralCompleted,
        DeferralCompletionFailed, DeferralTrackingReleased, CloseRequested,
        DrainStarted, DrainCompleted, DrainTimedOut, DrainRefused,
        DisposalStarted, Disposed, DisposalFailed, StorageProbeStarted,
        StorageProbeCompleted, StorageProbeTimedOut, StorageProbeNavigationChanged,
        StorageProbeScriptFailed, StorageProbeClosing, ResourceHoldArmed,
        ResourceHeld, ResourceReleaseRequested, ResourceResumed, ResourceHoldDisarmed,
        ControlCreated, OperationAcquired, OperationReleased, NavigationStartingObserved,
        NavigationCompletedObserved, RepeatedCloseRequested, FormCloseRequested,
        FormCloseRepeated, FormClosed, MessageLoopReturned, ProcessExitIntent,
        ScenarioRequested, ScenarioPreconditionsMet, ScenarioPreconditionsFailed,
        ScenarioCompleted, ScenarioIncomplete, InjectedInitializationFailure,
        ScenarioBarrierAcquired, ScenarioBarrierReleaseRequested, ScenarioBarrierReleased,
        BrowserProcessExitObserved,
        // ErrorCode contains only WorkerFailureStage (1..5), never exception
        // text, URLs, marker values or content.
        StorageWorkerFailureStage
    }
    public readonly record struct Record(long Sequence, Event Kind, int? ErrorCode,
        DateTimeOffset TimestampUtc, long MonotonicTicks, int ManagedThreadId,
        int? OwnerThreadId, int? Operations, int? Deferrals, int? ObservedNavigations, int? HostId,
        Guid? ProfileId, WebView2Scenario? RequestedScenario, bool IsSta);
    private readonly object gate = new();
    private readonly Queue<Record> records = new();
    private readonly int capacity;
    private long sequence;
    private readonly Guid? profileId;
    private readonly WebView2Scenario? requestedScenario;

    public WebView2Diagnostics(int capacity = 128, Guid? profileId = null, WebView2Scenario? requestedScenario = null)
    {
        if (capacity is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(capacity));
        this.capacity = capacity;
        if (profileId == Guid.Empty) throw new ArgumentException("Profile identity must be nonempty.", nameof(profileId));
        if (requestedScenario is { } scenario && !Enum.IsDefined(scenario)) throw new ArgumentOutOfRangeException(nameof(requestedScenario));
        this.profileId = profileId;
        this.requestedScenario = requestedScenario;
    }

    public void Add(Event kind, int? errorCode = null, int? ownerThreadId = null,
        (int Operations, int Deferrals, int ObservedNavigations)? counts = null, int? hostId = null)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        if (kind == Event.StorageWorkerFailureStage && errorCode is not (>= 1 and <= 5))
            throw new ArgumentOutOfRangeException(nameof(errorCode));
        lock (gate)
        {
            if (records.Count == capacity) records.Dequeue();
            records.Enqueue(new Record(++sequence, kind, errorCode, DateTimeOffset.UtcNow,
                System.Diagnostics.Stopwatch.GetTimestamp(), Environment.CurrentManagedThreadId,
                ownerThreadId, counts?.Operations, counts?.Deferrals, counts?.ObservedNavigations, hostId, profileId, requestedScenario,
                Thread.CurrentThread.GetApartmentState() == ApartmentState.STA));
        }
    }

    public Record[] Snapshot() { lock (gate) return records.ToArray(); }
}
