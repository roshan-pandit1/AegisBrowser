using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;

namespace AegisBrowser.GatewayDev;

// Synthetic-only supervisor. Its retained child handle and current-user pipe
// do not establish an OS network boundary. The worker is not integrated into
// protected-profile startup, and the supplied request contains no credentials.
internal sealed class GatewayAuthenticatedSupervisor : IAsyncDisposable
{
    private readonly Process child;
    private readonly NamedPipeServerStream pipe;
    private readonly object stopGate = new();
    private Task? shutdown;
    private bool released;
    internal int ProcessId => child.Id;
    internal int GatewayPort { get; }

    private GatewayAuthenticatedSupervisor(Process child, NamedPipeServerStream pipe, int port)
    { this.child = child; this.pipe = pipe; GatewayPort = port; }

    internal static async Task<GatewayAuthenticatedSupervisor> StartAsync(string executable,
        GatewaySyntheticRequest request, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(executable) ||
            !string.Equals(Path.GetExtension(executable), ".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("An absolute Windows gateway executable is required.");
        request.Validate();
        using var startupDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        startupDeadline.CancelAfter(TimeSpan.FromSeconds(10));
        cancellation = startupDeadline.Token;
        Guid pipeId = Guid.NewGuid();
        var pipe = new NamedPipeServerStream("AegisGatewayDev-" + pipeId.ToString("N"),
            PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 4096, 4096);
        Process? child = null;
        try
        {
            var start = new ProcessStartInfo(executable) { UseShellExecute = false,
                RedirectStandardInput = true, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            start.ArgumentList.Add("--authenticated-loopback"); // No key or credential in arguments.
            child = Process.Start(start) ?? throw new IOException("Gateway worker could not start.");
            // Acquire and retain both handles before constructing the identity
            // transcript. A PID or timestamp by itself is never sufficient.
            using var parent = Process.GetCurrentProcess();
            _ = parent.SafeHandle; _ = child.SafeHandle;
            using var bootstrap = new GatewayBootstrap { PipeId = pipeId,
                ParentPid = parent.Id, ParentStartTicks = parent.StartTime.ToUniversalTime().Ticks,
                ChildPid = child.Id, ChildStartTicks = child.StartTime.ToUniversalTime().Ticks,
                Key = RandomNumberGenerator.GetBytes(32) };
            byte[] encoded = bootstrap.Encode();
            try
            {
                await child.StandardInput.BaseStream.WriteAsync(encoded, cancellation);
                await child.StandardInput.BaseStream.FlushAsync(cancellation);
                child.StandardInput.Close();
            }
            finally { CryptographicOperations.ZeroMemory(encoded); }
            await pipe.WaitForConnectionAsync(cancellation);
            await GatewayAuthenticatedIpc.AuthenticateServerAsync(pipe, child, bootstrap, cancellation);
            await pipe.WriteAsync(request.Encode(), cancellation);
            byte[] ready = new byte[6];
            await pipe.ReadExactlyAsync(ready, cancellation);
            if (!ready.AsSpan(0, 4).SequenceEqual("AGB1"u8)) throw new IOException("Gateway readiness response was invalid.");
            int port = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(ready.AsSpan(4));
            if (port == 0 || child.HasExited) throw new IOException("Gateway worker exited before readiness.");
            return new GatewayAuthenticatedSupervisor(child, pipe, port);
        }
        catch (Exception ex)
        {
            // The exception retains the process and pipe handles until the
            // caller independently observes exit. No EOF, close or termination
            // is requested on an uncertain startup.
            if (child is null) pipe.Dispose();
            throw new GatewaySupervisorException("Gateway startup was not authenticated or did not complete.", child, child is null ? null : pipe, ex);
        }
    }

    internal Task StopAsync(CancellationToken cancellation)
    {
        lock (stopGate) return shutdown ??= StopOnceAsync(cancellation);
    }

    private async Task StopOnceAsync(CancellationToken cancellation)
    {
        using var stopDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        stopDeadline.CancelAfter(TimeSpan.FromSeconds(10));
        cancellation = stopDeadline.Token;
        await pipe.WriteAsync(new byte[] { 0 }, cancellation);
        await pipe.FlushAsync(cancellation);
        await child.WaitForExitAsync(cancellation);
        if (child.ExitCode != 0) throw new IOException("Gateway worker reported incomplete shutdown.");
    }

    public ValueTask DisposeAsync()
    {
        // Never release the retained identity or send pipe EOF on an
        // incomplete shutdown. The caller must retain this supervisor and
        // retry release only after independently observing worker exit.
        return TryReleaseAfterExit() ? ValueTask.CompletedTask :
            ValueTask.FromException(new IOException("Gateway shutdown incomplete; retained process and pipe handles remain held."));
    }

    internal bool TryReleaseAfterExit()
    {
        lock (stopGate)
        {
            if (released) return true;
            try { if (!child.HasExited) return false; }
            catch (InvalidOperationException) { return false; }
            pipe.Dispose(); child.Dispose(); released = true; return true;
        }
    }
}

internal sealed class GatewaySupervisorException(string message, Process? retainedChild, NamedPipeServerStream? retainedPipe, Exception inner) : IOException(message, inner)
{
    private bool released;
    internal int? ProcessId { get; } = retainedChild?.Id;
    // The caller must retain this exception on an incomplete start. A PID
    // alone cannot substitute for the held process handle and creation time.
    internal bool TryReleaseAfterExit()
    {
        if (released || retainedChild is null) return true;
        try { if (!retainedChild.HasExited) return false; }
        catch (InvalidOperationException) { return false; }
        retainedPipe?.Dispose(); retainedChild.Dispose(); released = true; return true;
    }
}
