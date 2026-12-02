using AegisBrowser.Core;
using AegisBrowser.GatewayDev;
using System.Buffers.Binary;
using System.Net;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;

// Explicit, standalone *gateway process*, not a browser fixture. Not invoked
// by the application. The parent must redirect both standard streams. The
// channel is unauthenticated and same-user callers may impersonate it; only
// fresh controlled loopback fixtures and non-secret inputs are supported.
if (args.Length == 1 && args[0] == "--authenticated-loopback")
{
    try { return await RunAuthenticatedAsync(); }
    catch (OperationCanceledException) { return 4; }
    catch (Exception) { return 5; }
}
if (args.Length != 1 || args[0] != "--synthetic-loopback") return 2;
try
{
    using var startDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var input = Console.OpenStandardInput();
    var output = Console.OpenStandardOutput();
    byte[] frame = new byte[GatewaySyntheticRequest.FrameLength];
    await input.ReadExactlyAsync(frame, startDeadline.Token);
    var request = GatewaySyntheticRequest.Decode(frame);
    // The existing gateway enforces literal loopback upstream and destination
    // addresses and bounds connections. No credential or direct fallback mode.
    var draft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", request.UpstreamPort,
        false, null, "Synthetic process fixture", true);
    await using var gateway = LoopbackProxyGateway.Start(draft,
        [new IPEndPoint(IPAddress.Loopback, request.DestinationPort)], connectionLimit: 8,
        connectTimeout: TimeSpan.FromSeconds(5), idleTimeout: TimeSpan.FromSeconds(10));
    byte[] ready = new byte[6];
    "AGB1"u8.CopyTo(ready);
    BinaryPrimitives.WriteUInt16LittleEndian(ready.AsSpan(4), checked((ushort)gateway.Endpoint.Port));
    await output.WriteAsync(ready, startDeadline.Token);
    await output.FlushAsync(startDeadline.Token);
    // A successful read of zero means the controller closed its pipe. On an
    // explicit 0x00 or EOF, dispose and drain; invalid input and deadline are
    // errors. A timeout is not evidence of completion or OS enforcement.
    using var lifetime = new CancellationTokenSource(TimeSpan.FromMinutes(2));
    byte[] close = new byte[1];
    int count = await input.ReadAsync(close, lifetime.Token);
    if (count != 0 && close[0] != 0) return 3;
    return 0;
}
catch (OperationCanceledException) { return 4; }
catch (Exception) { return 5; } // Do not print input, credentials or exception data.

static async Task<int> RunAuthenticatedAsync()
{
    if (!OperatingSystem.IsWindows()) return 2;
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    byte[] incoming = new byte[GatewayBootstrap.Size];
    try
    {
        await Console.OpenStandardInput().ReadExactlyAsync(incoming, deadline.Token);
        using var bootstrap = GatewayBootstrap.Decode(incoming);
        CryptographicOperations.ZeroMemory(incoming);
        using var parent = Process.GetProcessById(bootstrap.ParentPid);
        _ = parent.SafeHandle; // Retain this exact process object during authentication and use.
        await using var pipe = new NamedPipeClientStream(".", bootstrap.PipeName,
            PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(deadline.Token);
        await GatewayAuthenticatedIpc.AuthenticateClientAsync(pipe, parent, bootstrap, deadline.Token);
        bootstrap.Dispose(); // Authentication key is no longer needed after the handshake.
        byte[] requestBytes = new byte[GatewaySyntheticRequest.FrameLength];
        await pipe.ReadExactlyAsync(requestBytes, deadline.Token);
        var request = GatewaySyntheticRequest.Decode(requestBytes);
        var draft = new ProxyDraft(ProxyProtocol.Http, "127.0.0.1", request.UpstreamPort,
            false, null, "Authenticated synthetic process fixture", true);
        await using var gateway = LoopbackProxyGateway.Start(draft,
            [new IPEndPoint(IPAddress.Loopback, request.DestinationPort)], connectionLimit: 8,
            connectTimeout: TimeSpan.FromSeconds(5), idleTimeout: TimeSpan.FromSeconds(10));
        byte[] ready = new byte[6];
        "AGB1"u8.CopyTo(ready);
        BinaryPrimitives.WriteUInt16LittleEndian(ready.AsSpan(4), checked((ushort)gateway.Endpoint.Port));
        await pipe.WriteAsync(ready, deadline.Token); await pipe.FlushAsync(deadline.Token);
        using var lifetime = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        byte[] close = new byte[1];
        int count = await pipe.ReadAsync(close, lifetime.Token);
        // EOF means the controller disappeared, not an orderly shutdown.
        return count == 0 ? 6 : close[0] == 0 ? 0 : 3;
    }
    finally { CryptographicOperations.ZeroMemory(incoming); }
}
