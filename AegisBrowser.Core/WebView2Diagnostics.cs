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
        ResourceHeld, ResourceReleaseRequested, ResourceResumed, ResourceHoldDisarmed
    }
    public readonly record struct Record(long Sequence, Event Kind, int? ErrorCode,
        DateTimeOffset TimestampUtc, long MonotonicTicks, int ManagedThreadId,
        int? OwnerThreadId, int? Operations, int? Deferrals, int? ObservedNavigations, int? HostId);
    private readonly object gate = new();
    private readonly Queue<Record> records = new();
    private readonly int capacity;
    private long sequence;

    public WebView2Diagnostics(int capacity = 128)
    {
        if (capacity is < 1 or > 1024) throw new ArgumentOutOfRangeException(nameof(capacity));
        this.capacity = capacity;
    }

    public void Add(Event kind, int? errorCode = null, int? ownerThreadId = null,
        (int Operations, int Deferrals, int ObservedNavigations)? counts = null, int? hostId = null)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        lock (gate)
        {
            if (records.Count == capacity) records.Dequeue();
            records.Enqueue(new Record(++sequence, kind, errorCode, DateTimeOffset.UtcNow,
                System.Diagnostics.Stopwatch.GetTimestamp(), Environment.CurrentManagedThreadId,
                ownerThreadId, counts?.Operations, counts?.Deferrals, counts?.ObservedNavigations, hostId));
        }
    }

    public Record[] Snapshot() { lock (gate) return records.ToArray(); }
}
