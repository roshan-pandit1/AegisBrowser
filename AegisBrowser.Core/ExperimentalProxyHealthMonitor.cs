using System.Net;

namespace AegisBrowser.Core;

/// <summary>Health observations from one synthetic gateway lifetime.</summary>
public enum ExperimentalProxyHealthState { Reachable, Degraded, Unavailable, TimedOut }
public readonly record struct ExperimentalProxyHealthObservation(Guid Generation, long Sequence,
    long MonotonicTicks, ExperimentalProxyHealthState State, int? HttpStatus);

/// <summary>
/// Bounded, single-flight monitoring for a caller-owned loopback gateway.
/// A response is not proof of destination receipt, authentication or network
/// containment. The caller must compare generation and gateway identity after
/// posting to the owning UI thread. DisposeAsync waits for actual completion;
/// cancellation or a caller's timeout does not mean the monitor has stopped.
/// </summary>
public sealed class ExperimentalProxyHealthMonitor : IAsyncDisposable
{
    private readonly CancellationTokenSource stopping = new();
    private readonly object gate = new();
    private readonly Guid generation;
    private readonly TimeSpan interval;
    private readonly Func<CancellationToken, Task<ExperimentalProxyProbeResult>> probe;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private readonly Action<ExperimentalProxyHealthObservation> publish;
    private readonly Task loop;
    private Task? shutdown;
    private long sequence;
    private int observerFaulted;

    private ExperimentalProxyHealthMonitor(Guid generation, TimeSpan interval,
        Func<CancellationToken, Task<ExperimentalProxyProbeResult>> probe,
        Func<TimeSpan, CancellationToken, Task> delay,
        Action<ExperimentalProxyHealthObservation> publish)
    {
        if (generation == Guid.Empty) throw new ArgumentException("A gateway generation is required.", nameof(generation));
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(delay);
        ArgumentNullException.ThrowIfNull(publish);
        this.generation = generation; this.interval = interval; this.probe = probe; this.delay = delay; this.publish = publish;
        loop = RunAsync();
    }

    public bool ObserverFaulted => Volatile.Read(ref observerFaulted) != 0;

    public static ExperimentalProxyHealthMonitor Start(LoopbackProxyGateway gateway, IPEndPoint destination,
        Guid generation, Action<ExperimentalProxyHealthObservation> publish,
        TimeSpan? interval = null, TimeSpan? deadline = null)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(destination);
        if (!IPAddress.IsLoopback(destination.Address) || destination.Port is < 1 or > 65535)
            throw new ArgumentException("A literal loopback fixture destination is required.", nameof(destination));
        var period = interval ?? TimeSpan.FromSeconds(30);
        var timeout = deadline ?? TimeSpan.FromSeconds(5);
        if (period < TimeSpan.FromSeconds(5) || period > TimeSpan.FromMinutes(5)) throw new ArgumentOutOfRangeException(nameof(interval));
        if (timeout < TimeSpan.FromMilliseconds(100) || timeout > TimeSpan.FromSeconds(60)) throw new ArgumentOutOfRangeException(nameof(deadline));
        // Copy the mutable endpoint so a caller cannot redirect later probes.
        var fixture = new IPEndPoint(destination.Address, destination.Port);
        return new(generation, period, token => ExperimentalProxyHealthProbe.CheckAsync(gateway, fixture, timeout, token),
            Task.Delay, publish);
    }

    internal static ExperimentalProxyHealthMonitor StartForTest(Guid generation,
        Func<CancellationToken, Task<ExperimentalProxyProbeResult>> probe,
        Func<TimeSpan, CancellationToken, Task> delay, Action<ExperimentalProxyHealthObservation> publish) =>
        new(generation, TimeSpan.FromSeconds(5), probe, delay, publish);

    private async Task RunAsync()
    {
        try
        {
            while (true)
            {
                await delay(interval, stopping.Token).ConfigureAwait(false);
                stopping.Token.ThrowIfCancellationRequested();
                var observation = await probe(stopping.Token).ConfigureAwait(false);
                if (stopping.IsCancellationRequested || observation.Outcome == ExperimentalProxyProbeOutcome.Cancelled) break;
                var state = observation.Outcome switch
                {
                    ExperimentalProxyProbeOutcome.ResponseObserved when observation.HttpStatus is >= 200 and < 400 => ExperimentalProxyHealthState.Reachable,
                    ExperimentalProxyProbeOutcome.ResponseObserved or ExperimentalProxyProbeOutcome.ProxyFailure or ExperimentalProxyProbeOutcome.InvalidResponse => ExperimentalProxyHealthState.Degraded,
                    ExperimentalProxyProbeOutcome.Timeout => ExperimentalProxyHealthState.TimedOut,
                    _ => ExperimentalProxyHealthState.Unavailable
                };
                var record = new ExperimentalProxyHealthObservation(generation, ++sequence,
                    System.Diagnostics.Stopwatch.GetTimestamp(), state, observation.HttpStatus);
                try { publish(record); }
                catch (Exception) { Volatile.Write(ref observerFaulted, 1); }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (Exception)
        {
            // Unexpected monitor failure must fail closed rather than silently
            // leaving its last successful observation in the UI.
            Volatile.Write(ref observerFaulted, 1);
            if (!stopping.IsCancellationRequested)
            {
                var failed = new ExperimentalProxyHealthObservation(generation, ++sequence,
                    System.Diagnostics.Stopwatch.GetTimestamp(), ExperimentalProxyHealthState.Unavailable, null);
                try { publish(failed); }
                catch (Exception) { /* The consumer is no longer reachable. */ }
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (gate) return new ValueTask(shutdown ??= StopAsync());
    }

    private async Task StopAsync()
    {
        stopping.Cancel();
        await loop.ConfigureAwait(false);
        stopping.Dispose();
    }
}
