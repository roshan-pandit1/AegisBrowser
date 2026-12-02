using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Diagnostics;
using System.IO.Pipes;
using AegisBrowser.GatewayDev;

var checks = 0;
void Check(bool value, string description) { if (!value) throw new InvalidOperationException(description); checks++; }
void Reject(Action action) { try { action(); } catch (ArgumentException) { checks++; return; } throw new InvalidOperationException("Invalid frame was accepted."); }
using var bootstrap = new GatewayBootstrap { PipeId = Guid.NewGuid(), ParentPid = 101, ParentStartTicks = 123,
    ChildPid = 102, ChildStartTicks = 456, Key = RandomNumberGenerator.GetBytes(32) };
byte[] encoded = bootstrap.Encode();
using var decoded = GatewayBootstrap.Decode(encoded);
Check(decoded.PipeId == bootstrap.PipeId && decoded.ParentPid == 101 && decoded.ChildStartTicks == 456, "Bootstrap roundtrip failed.");
Check(decoded.Key.SequenceEqual(bootstrap.Key), "Bootstrap key mismatch.");
Reject(() => GatewayBootstrap.Decode(encoded.AsSpan(0, encoded.Length - 1)));
var bad = (byte[])encoded.Clone(); bad[0] ^= 1;
Reject(() => GatewayBootstrap.Decode(bad));
var challenge = RandomNumberGenerator.GetBytes(32); var peer = RandomNumberGenerator.GetBytes(32);
var proof = bootstrap.Transcript(1, challenge, peer);
Check(CryptographicOperations.FixedTimeEquals(proof, decoded.Transcript(1, challenge, peer)), "Valid proof mismatch.");
Check(!CryptographicOperations.FixedTimeEquals(proof, decoded.Transcript(2, challenge, peer)), "Roles are not bound.");
peer[0] ^= 1;
Check(!CryptographicOperations.FixedTimeEquals(proof, decoded.Transcript(1, challenge, peer)), "Challenge replay accepted.");
using var other = new GatewayBootstrap { PipeId = Guid.NewGuid(), ParentPid = 101, ParentStartTicks = 123,
    ChildPid = 102, ChildStartTicks = 456, Key = (byte[])bootstrap.Key.Clone() };
peer[0] ^= 1;
Check(!CryptographicOperations.FixedTimeEquals(proof, other.Transcript(1, challenge, peer)), "Cross-session replay accepted.");
using var stale = new GatewayBootstrap { PipeId = bootstrap.PipeId, ParentPid = 101, ParentStartTicks = 123,
    ChildPid = 102, ChildStartTicks = 457, Key = (byte[])bootstrap.Key.Clone() };
Check(!CryptographicOperations.FixedTimeEquals(proof, stale.Transcript(1, challenge, peer)), "Reused PID instance accepted.");
CryptographicOperations.ZeroMemory(encoded);
int unitChecks = checks;

if (args.Length == 1 && args[0] == "--unit-only") { Console.WriteLine($"GATEWAY_AUTH_UNIT_CHECKS={checks}"); return; }
if (args.Length != 1 || !Path.IsPathFullyQualified(args[0]) || !File.Exists(args[0]))
    throw new ArgumentException("Supply the absolute compiled synthetic gateway worker executable.");

// The two listeners are test-owned loopback fixtures. Neither opens a public
// address, and no credential is created or written to the logs.
using var origin = new TcpListener(IPAddress.Loopback, 0); origin.Start();
using var proxy = new TcpListener(IPAddress.Loopback, 0); proxy.Start();
int originPort = ((IPEndPoint)origin.LocalEndpoint).Port, proxyPort = ((IPEndPoint)proxy.LocalEndpoint).Port;
using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
var originTask = Task.Run(async () =>
{
    using var socket = await origin.AcceptTcpClientAsync(limit.Token);
    var s = socket.GetStream(); byte[] request = new byte[4096];
    int count = await s.ReadAsync(request, limit.Token);
    if (count == 0) throw new IOException("Origin received no controlled request.");
    await s.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"u8.ToArray(), limit.Token);
});
var proxyTask = Task.Run(async () =>
{
    using var inbound = await proxy.AcceptTcpClientAsync(limit.Token);
    var input = inbound.GetStream(); byte[] request = new byte[8192];
    int count = await input.ReadAsync(request, limit.Token);
    if (count == 0) throw new IOException("Proxy received no controlled request.");
    using var outbound = new TcpClient(); await outbound.ConnectAsync(IPAddress.Loopback, originPort, limit.Token);
    var downstream = outbound.GetStream();
    await downstream.WriteAsync("GET / HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n"u8.ToArray(), limit.Token);
    byte[] response = new byte[4096];
    while ((count = await downstream.ReadAsync(response, limit.Token)) > 0) await input.WriteAsync(response.AsMemory(0, count), limit.Token);
});
GatewayAuthenticatedSupervisor? supervisor = null;
try
{
    supervisor = await GatewayAuthenticatedSupervisor.StartAsync(args[0],
        new GatewaySyntheticRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), checked((ushort)proxyPort), checked((ushort)originPort)), limit.Token);
    Console.WriteLine($"OBSERVED synthetic gateway worker pid={supervisor.ProcessId}");
    bool incomplete = false;
    try { await supervisor.DisposeAsync(); } catch (IOException) { incomplete = true; }
    Check(incomplete, "Live-child disposal did not report incomplete shutdown.");
    Check(!supervisor.TryReleaseAfterExit(), "Live child identity was released.");
    using var browser = new TcpClient(); await browser.ConnectAsync(IPAddress.Loopback, supervisor.GatewayPort, limit.Token);
    var stream = browser.GetStream();
    await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET http://127.0.0.1:{originPort}/ HTTP/1.1\r\nHost: 127.0.0.1:{originPort}\r\nConnection: close\r\n\r\n"), limit.Token);
    byte[] result = new byte[4096]; int read = await stream.ReadAsync(result, limit.Token);
    Check(Encoding.ASCII.GetString(result, 0, read).StartsWith("HTTP/1.1 200", StringComparison.Ordinal), "Gateway route failed.");
    await Task.WhenAll(originTask, proxyTask).WaitAsync(limit.Token);
    Check(originTask.IsCompletedSuccessfully && proxyTask.IsCompletedSuccessfully, "Fixture receipts were not observed.");
    Task firstStop = supervisor.StopAsync(limit.Token);
    Task repeatedStop = supervisor.StopAsync(limit.Token);
    Check(ReferenceEquals(firstStop, repeatedStop), "Repeated shutdown did not share one operation.");
    await firstStop;
    Check(true, "Normal worker shutdown.");
    Check(supervisor.TryReleaseAfterExit(), "Exited worker handles were not released.");
}
catch (GatewaySupervisorException ex)
{
    Console.Error.WriteLine($"INCONCLUSIVE: worker pid={ex.ProcessId} left unforced after failed start.");
    throw;
}
catch
{
    if (supervisor is not null) Console.Error.WriteLine($"INCONCLUSIVE: worker pid={supervisor.ProcessId} left unforced after failed observation.");
    throw;
}
finally
{
    // Disposing closes local observation handles only; no worker is killed.
    if (supervisor is not null && !supervisor.TryReleaseAfterExit())
        Console.Error.WriteLine($"INCOMPLETE worker pid={supervisor.ProcessId}; handles remain retained while observer lives.");
}

// Fault-injection case: an authenticated controller intentionally closes its
// own pipe after readiness. The child must report EOF as incomplete, not 0.
// No browser, profile, WFP policy or public network is involved.
Guid pipeId = Guid.NewGuid();
var server = new NamedPipeServerStream("AegisGatewayDev-" + pipeId.ToString("N"), PipeDirection.InOut, 1,
    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
var start = new ProcessStartInfo(args[0]) { UseShellExecute = false, RedirectStandardInput = true,
    CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
start.ArgumentList.Add("--authenticated-loopback");
var child = Process.Start(start) ?? throw new IOException("Synthetic worker could not start.");
Console.WriteLine($"OBSERVED controller-loss synthetic worker pid={child.Id}");
bool requestedControllerLoss = false;
try
{
    using var parent = Process.GetCurrentProcess(); _ = parent.SafeHandle; _ = child.SafeHandle;
    using var handshake = new GatewayBootstrap { PipeId = pipeId, ParentPid = parent.Id,
        ParentStartTicks = parent.StartTime.ToUniversalTime().Ticks, ChildPid = child.Id,
        ChildStartTicks = child.StartTime.ToUniversalTime().Ticks, Key = RandomNumberGenerator.GetBytes(32) };
    byte[] frame = handshake.Encode();
    try { await child.StandardInput.BaseStream.WriteAsync(frame, limit.Token); await child.StandardInput.BaseStream.FlushAsync(limit.Token); }
    finally { CryptographicOperations.ZeroMemory(frame); }
    child.StandardInput.Close();
    await server.WaitForConnectionAsync(limit.Token);
    await GatewayAuthenticatedIpc.AuthenticateServerAsync(server, child, handshake, limit.Token);
    await server.WriteAsync(new GatewaySyntheticRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        checked((ushort)proxyPort), checked((ushort)originPort)).Encode(), limit.Token);
    byte[] ready = new byte[6]; await server.ReadExactlyAsync(ready, limit.Token);
    Check(ready.AsSpan(0, 4).SequenceEqual("AGB1"u8), "Controller-loss worker did not become ready.");
    requestedControllerLoss = true;
    server.Dispose();
    await child.WaitForExitAsync(limit.Token);
    Check(child.ExitCode == 6, "Controller EOF was counted as successful shutdown.");
    child.Dispose();
}
catch
{
    Console.Error.WriteLine($"INCONCLUSIVE controller-loss worker pid={child.Id} left unforced; injection={requestedControllerLoss}.");
    throw;
}
Console.WriteLine($"GATEWAY_AUTH_UNIT_CHECKS={unitChecks} GATEWAY_AUTH_RUNTIME_CHECKS={checks - unitChecks}");
