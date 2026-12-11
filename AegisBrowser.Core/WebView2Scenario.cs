namespace AegisBrowser.Core;

// Explicitly selected, synthetic-only qualification scenarios. These are not
// a claim that observed native browser activity is completely accounted for.
public enum WebView2Scenario
{
    Normal, OnePending, BothPending, RepeatedClose, PartialInitializationFailure, DrainTimeout
}

// Explicit one-shot release; neither a deadline nor close request completes it.
public sealed class WebView2ScenarioBarrier
{
    private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Completion => release.Task;
    public bool TryRelease() => release.TrySetResult();
}
