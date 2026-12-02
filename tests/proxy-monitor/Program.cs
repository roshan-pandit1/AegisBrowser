using System.Threading.Channels;
using System.Net;
using System.Net.Sockets;
using AegisBrowser.Core;

var checks = 0;
void Check(bool value) { if (!value) throw new Exception("Monitor check failed: " + (checks + 1)); checks++; }
var maxWait = TimeSpan.FromSeconds(5);
var ticks = Channel.CreateUnbounded<bool>();
var results = Channel.CreateUnbounded<ExperimentalProxyProbeResult>();
var published = Channel.CreateUnbounded<ExperimentalProxyHealthObservation>();
var generation = Guid.NewGuid();
int probes = 0, active = 0, maxActive = 0;
var firstProbeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
async Task<ExperimentalProxyProbeResult> Probe(CancellationToken token)
{
    Interlocked.Increment(ref probes);
    var now = Interlocked.Increment(ref active);
    if (now > maxActive) maxActive = now;
    firstProbeStarted.TrySetResult();
    try { return await results.Reader.ReadAsync(token); }
    finally { Interlocked.Decrement(ref active); }
}
Task Delay(TimeSpan _, CancellationToken token) => ticks.Reader.ReadAsync(token).AsTask();
var monitor = ExperimentalProxyHealthMonitor.StartForTest(generation, Probe, Delay, result => published.Writer.TryWrite(result));
Check(probes == 0);
ticks.Writer.TryWrite(true); ticks.Writer.TryWrite(true);
await firstProbeStarted.Task.WaitAsync(maxWait);
Check(probes == 1 && active == 1); // A queued tick cannot overlap a running probe.
results.Writer.TryWrite(new(ExperimentalProxyProbeOutcome.ResponseObserved, 200));
var first = await published.Reader.ReadAsync().AsTask().WaitAsync(maxWait);
Check(first.Generation == generation && first.Sequence == 1 && first.State == ExperimentalProxyHealthState.Reachable && first.HttpStatus == 200);
results.Writer.TryWrite(new(ExperimentalProxyProbeOutcome.ProxyFailure, 502));
var second = await published.Reader.ReadAsync().AsTask().WaitAsync(maxWait);
Check(second.Generation == generation && second.Sequence == 2 && second.State == ExperimentalProxyHealthState.Degraded && second.MonotonicTicks >= first.MonotonicTicks);
Check(probes == 2 && maxActive == 1);
ticks.Writer.TryWrite(true); results.Writer.TryWrite(new(ExperimentalProxyProbeOutcome.Timeout, null));
var third = await published.Reader.ReadAsync().AsTask().WaitAsync(maxWait);
Check(third.Sequence == 3 && third.State == ExperimentalProxyHealthState.TimedOut && third.HttpStatus is null);
await monitor.DisposeAsync().AsTask().WaitAsync(maxWait);
await monitor.DisposeAsync().AsTask().WaitAsync(maxWait);
Check(!monitor.ObserverFaulted);

// A probe that ignores cancellation illustrates why DisposeAsync must await
// completion, and why a late response after cancellation is not published.
var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var release = new TaskCompletionSource<ExperimentalProxyProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
var blockedTicks = Channel.CreateUnbounded<bool>();
var late = 0;
var pending = ExperimentalProxyHealthMonitor.StartForTest(Guid.NewGuid(), _ => { start.TrySetResult(); return release.Task; },
    (_, token) => blockedTicks.Reader.ReadAsync(token).AsTask(), _ => Interlocked.Increment(ref late));
blockedTicks.Writer.TryWrite(true);
await start.Task.WaitAsync(maxWait);
var stop = pending.DisposeAsync().AsTask();
Check(!stop.IsCompleted);
release.TrySetResult(new(ExperimentalProxyProbeOutcome.ResponseObserved, 200));
await stop.WaitAsync(maxWait);
Check(late == 0);

// A callback failure is contained and visible without stopping subsequent ticks.
var faultTicks = Channel.CreateUnbounded<bool>();
var deliveries = 0;
var twice = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var faulty = ExperimentalProxyHealthMonitor.StartForTest(Guid.NewGuid(), _ => Task.FromResult(new ExperimentalProxyProbeResult(ExperimentalProxyProbeOutcome.Unavailable, null)),
    (_, token) => faultTicks.Reader.ReadAsync(token).AsTask(), _ => { if (Interlocked.Increment(ref deliveries) == 2) twice.TrySetResult(); throw new InvalidOperationException(); });
faultTicks.Writer.TryWrite(true); faultTicks.Writer.TryWrite(true);
await twice.Task.WaitAsync(maxWait);
Check(faulty.ObserverFaulted && deliveries == 2);
await faulty.DisposeAsync().AsTask().WaitAsync(maxWait);

// An unexpected probe exception emits unavailable instead of preserving a
// stale reachable status, then terminates the monitor.
var failingTick = Channel.CreateUnbounded<bool>();
var failureObserved = new TaskCompletionSource<ExperimentalProxyHealthObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
var failing = ExperimentalProxyHealthMonitor.StartForTest(Guid.NewGuid(), _ => Task.FromException<ExperimentalProxyProbeResult>(new InvalidOperationException()),
    (_, token) => failingTick.Reader.ReadAsync(token).AsTask(), item => failureObserved.TrySetResult(item));
failingTick.Writer.TryWrite(true);
var failure = await failureObserved.Task.WaitAsync(maxWait);
Check(failure.State == ExperimentalProxyHealthState.Unavailable && failure.HttpStatus is null && failing.ObserverFaulted);
await failing.DisposeAsync().AsTask().WaitAsync(maxWait);

// A real controlled upstream returns 200 without touching the destination.
// Reachable is only a response observation, never independent route proof.
var upstream = new TcpListener(IPAddress.Loopback, 0); upstream.Start();
var destination = new TcpListener(IPAddress.Loopback, 0); destination.Start();
var fixtureEndpoint = (IPEndPoint)destination.LocalEndpoint;
var upstreamTask = Task.Run(async () =>
{
    using var client = await upstream.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(10));
    using var stream = client.GetStream();
    var buffer = new byte[4096];
    _ = await stream.ReadAsync(buffer).AsTask().WaitAsync(maxWait);
    await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
});
var draft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", ((IPEndPoint)upstream.LocalEndpoint).Port, false, null, "fixture", true);
await using (var gateway = LoopbackProxyGateway.Start(draft, [fixtureEndpoint]))
{
    var observed = new TaskCompletionSource<ExperimentalProxyHealthObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
    await using var live = ExperimentalProxyHealthMonitor.Start(gateway, fixtureEndpoint, Guid.NewGuid(), result => observed.TrySetResult(result),
        TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(3));
    var item = await observed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    Check(item.State == ExperimentalProxyHealthState.Reachable && item.HttpStatus == 200);
    Check(!destination.Pending());
    try { _ = ExperimentalProxyHealthMonitor.Start(gateway, new IPEndPoint(IPAddress.Parse("192.0.2.1"), 80), Guid.NewGuid(), _ => { }); Check(false); }
    catch (ArgumentException) { Check(true); }
    await upstreamTask;
}
upstream.Stop(); destination.Stop();
Console.WriteLine("PROXY_MONITOR_CHECKS=" + checks);
