namespace AegisBrowser.Core;

// One instance belongs to one control. Counts describe only work registered by
// the application; they do not establish native browser or process quiescence.
public sealed class WebView2Lifecycle
{
    public enum Phase { Created, Initializing, Ready, Closing, Disposing, Closed, Failed }
    public enum WorkKind { ApplicationOperation, ResourceDeferral }
    public enum DrainResult { Drained, TimedOut, NotClosing }

    private readonly object gate = new();
    private Phase phase = Phase.Created;
    private int operations, deferrals, observedNavigations;
    private bool initializationPending;
    private bool disposalAttempted;
    private TaskCompletionSource drained = NewSignal();

    public Phase State { get { lock (gate) return phase; } }
    // A failed Dispose is terminal: repeating a potentially partial native
    // disposal is not safe merely because the user asks to close again.
    public bool DisposalFailed { get { lock (gate) return disposalAttempted && phase == Phase.Failed; } }
    public (int Operations, int Deferrals, int ObservedNavigations) Counts
    { get { lock (gate) return (operations, deferrals, observedNavigations); } }

    public bool BeginInitialization()
    {
        lock (gate)
        {
            if (phase != Phase.Created) return false;
            phase = Phase.Initializing;
            initializationPending = true;
            Add(WorkKind.ApplicationOperation);
            return true;
        }
    }

    public bool FinishInitialization(bool succeeded)
    {
        lock (gate)
        {
            if (!initializationPending) return false;
            initializationPending = false;
            if (phase == Phase.Initializing) phase = succeeded ? Phase.Ready : Phase.Failed;
            Remove(WorkKind.ApplicationOperation);
            return true;
        }
    }

    public IDisposable? TryBeginWork(WorkKind kind)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        lock (gate)
        {
            if (phase != Phase.Ready) return null;
            Add(kind);
            return new WorkLease(this, kind);
        }
    }

    // Observations are deliberately not correlated with application dispatches.
    public void NavigationObservedStarting() { lock (gate) { if (phase is Phase.Initializing or Phase.Ready or Phase.Closing) observedNavigations++; } }
    public void NavigationObservedCompleted() { lock (gate) { if (observedNavigations > 0) observedNavigations--; } }

    public bool BeginClose()
    {
        lock (gate)
        {
            if (disposalAttempted || phase is Phase.Closing or Phase.Disposing or Phase.Closed) return false;
            phase = Phase.Closing;
            return true;
        }
    }

    public async Task<DrainResult> WaitForDrainAsync(TimeSpan timeout)
    {
        if (timeout < TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan) throw new ArgumentOutOfRangeException(nameof(timeout));
        Task pending;
        lock (gate)
        {
            if (phase != Phase.Closing) return DrainResult.NotClosing;
            pending = operations == 0 && deferrals == 0 ? Task.CompletedTask : drained.Task;
        }
        try { await pending.WaitAsync(timeout).ConfigureAwait(false); return DrainResult.Drained; }
        catch (TimeoutException) { return DrainResult.TimedOut; }
    }

    public bool TryBeginDisposal()
    {
        lock (gate)
        {
            if (phase != Phase.Closing || operations != 0 || deferrals != 0) return false;
            disposalAttempted = true;
            phase = Phase.Disposing;
            return true;
        }
    }

    public void FinishDisposal(bool succeeded)
    {
        lock (gate)
        {
            if (phase != Phase.Disposing) throw new InvalidOperationException("Disposal was not reserved.");
            phase = succeeded ? Phase.Closed : Phase.Failed;
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private void Add(WorkKind kind)
    {
        if (operations == 0 && deferrals == 0) drained = NewSignal();
        if (kind == WorkKind.ApplicationOperation) operations++; else deferrals++;
    }
    private void Remove(WorkKind kind)
    {
        if (kind == WorkKind.ApplicationOperation) operations--; else deferrals--;
        if (operations == 0 && deferrals == 0) drained.TrySetResult();
    }
    private sealed class WorkLease(WebView2Lifecycle owner, WorkKind kind) : IDisposable
    {
        private WebView2Lifecycle? current = owner;
        public void Dispose()
        {
            var target = Interlocked.Exchange(ref current, null);
            if (target is not null) lock (target.gate) target.Remove(kind);
        }
    }
}
