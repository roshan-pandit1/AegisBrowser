using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace AegisBrowser.GatewayDev;

// The bootstrap is sent over the dedicated inherited standard-input pipe, not
// argv, environment, disk or diagnostics. Its confidentiality and exclusive
// handle inheritance are assumptions that must be established by the launcher.
// Current-user-only pipe ACLs and process-handle checks do not defend against
// an attacker able to inspect either process or duplicate its handles.
internal sealed class GatewayBootstrap : IDisposable
{
    internal const int Size = 76;
    internal Guid PipeId { get; init; }
    internal int ParentPid { get; init; }
    internal long ParentStartTicks { get; init; }
    internal int ChildPid { get; init; }
    internal long ChildStartTicks { get; init; }
    internal byte[] Key { get; init; } = [];
    internal string PipeName => "AegisGatewayDev-" + PipeId.ToString("N");

    internal byte[] Encode()
    {
        if (PipeId == Guid.Empty || ParentPid <= 0 || ChildPid <= 0 || ParentPid == ChildPid ||
            ParentStartTicks <= 0 || ChildStartTicks <= 0 || Key.Length != 32)
            throw new ArgumentException("Invalid gateway bootstrap.");
        byte[] data = new byte[Size];
        "AGI1"u8.CopyTo(data); PipeId.TryWriteBytes(data.AsSpan(4, 16));
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(20), ParentPid);
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(24), ParentStartTicks);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(32), ChildPid);
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(36), ChildStartTicks);
        Key.CopyTo(data, 44);
        return data;
    }

    internal static GatewayBootstrap Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length != Size || !data[..4].SequenceEqual("AGI1"u8))
            throw new ArgumentException("Invalid gateway bootstrap.");
        var value = new GatewayBootstrap { PipeId = new Guid(data.Slice(4, 16)),
            ParentPid = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(20, 4)),
            ParentStartTicks = BinaryPrimitives.ReadInt64LittleEndian(data.Slice(24, 8)),
            ChildPid = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(32, 4)),
            ChildStartTicks = BinaryPrimitives.ReadInt64LittleEndian(data.Slice(36, 8)),
            Key = data.Slice(44, 32).ToArray() };
        try { var check = value.Encode(); CryptographicOperations.ZeroMemory(check); return value; }
        catch { value.Dispose(); throw; }
    }

    internal byte[] Transcript(byte role, ReadOnlySpan<byte> serverNonce, ReadOnlySpan<byte> clientNonce)
    {
        if (serverNonce.Length != 32 || clientNonce.Length != 32 || Key.Length != 32)
            throw new ArgumentException("Invalid gateway challenge.");
        byte[] bytes = new byte[1 + 44 + 64];
        bytes[0] = role;
        var header = Encode();
        try { header.AsSpan(0, 44).CopyTo(bytes.AsSpan(1)); }
        finally { CryptographicOperations.ZeroMemory(header); }
        serverNonce.CopyTo(bytes.AsSpan(45, 32)); clientNonce.CopyTo(bytes.AsSpan(77, 32));
        try { return HMACSHA256.HashData(Key, bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Dispose() => CryptographicOperations.ZeroMemory(Key);
}

internal static class GatewayAuthenticatedIpc
{
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    // The retained Process owns a kernel process handle. Start time and PID are
    // checked against that handle, not accepted as proof by themselves.
    private static bool MatchesLiveProcess(Process retained, int expectedPid, long expectedTicks)
    {
        try { return retained.Id == expectedPid && !retained.SafeHandle.IsInvalid && !retained.HasExited &&
                     retained.StartTime.ToUniversalTime().Ticks == expectedTicks; }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return false; }
    }

    internal static async Task AuthenticateServerAsync(NamedPipeServerStream pipe, Process retainedChild,
        GatewayBootstrap bootstrap, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsWindows() || !GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid) ||
            pid != (uint)bootstrap.ChildPid || !MatchesLiveProcess(retainedChild, bootstrap.ChildPid, bootstrap.ChildStartTicks))
            throw new IOException("Gateway peer identity could not be verified.");
        byte[] serverNonce = RandomNumberGenerator.GetBytes(32), response = new byte[64];
        await pipe.WriteAsync(serverNonce, cancellation);
        await pipe.ReadExactlyAsync(response, cancellation);
        byte[] expected = bootstrap.Transcript(1, serverNonce, response.AsSpan(0, 32));
        try
        {
            if (!CryptographicOperations.FixedTimeEquals(expected, response.AsSpan(32, 32)) ||
                !MatchesLiveProcess(retainedChild, bootstrap.ChildPid, bootstrap.ChildStartTicks))
                throw new IOException("Gateway peer authentication failed.");
            byte[] proof = bootstrap.Transcript(2, serverNonce, response.AsSpan(0, 32));
            try { await pipe.WriteAsync(proof, cancellation); await pipe.FlushAsync(cancellation); }
            finally { CryptographicOperations.ZeroMemory(proof); }
        }
        finally { CryptographicOperations.ZeroMemory(expected); CryptographicOperations.ZeroMemory(response); CryptographicOperations.ZeroMemory(serverNonce); }
    }

    internal static async Task AuthenticateClientAsync(NamedPipeClientStream pipe, Process retainedParent,
        GatewayBootstrap bootstrap, CancellationToken cancellation)
    {
        using var self = Process.GetCurrentProcess();
        if (!OperatingSystem.IsWindows() || !GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid) ||
            pid != (uint)bootstrap.ParentPid || !MatchesLiveProcess(retainedParent, bootstrap.ParentPid, bootstrap.ParentStartTicks) ||
            !MatchesLiveProcess(self, bootstrap.ChildPid, bootstrap.ChildStartTicks))
            throw new IOException("Gateway controller identity could not be verified.");
        byte[] serverNonce = new byte[32], clientNonce = RandomNumberGenerator.GetBytes(32);
        await pipe.ReadExactlyAsync(serverNonce, cancellation);
        byte[] proof = bootstrap.Transcript(1, serverNonce, clientNonce);
        byte[] response = new byte[64];
        try
        {
            clientNonce.CopyTo(response, 0); proof.CopyTo(response, 32);
            await pipe.WriteAsync(response, cancellation); await pipe.FlushAsync(cancellation);
            byte[] parentProof = new byte[32];
            await pipe.ReadExactlyAsync(parentProof, cancellation);
            byte[] expected = bootstrap.Transcript(2, serverNonce, clientNonce);
            try
            {
                if (!CryptographicOperations.FixedTimeEquals(expected, parentProof) ||
                    !MatchesLiveProcess(retainedParent, bootstrap.ParentPid, bootstrap.ParentStartTicks))
                    throw new IOException("Gateway controller authentication failed.");
            }
            finally { CryptographicOperations.ZeroMemory(expected); CryptographicOperations.ZeroMemory(parentProof); }
        }
        finally { CryptographicOperations.ZeroMemory(serverNonce); CryptographicOperations.ZeroMemory(clientNonce); CryptographicOperations.ZeroMemory(proof); CryptographicOperations.ZeroMemory(response); }
    }
}
