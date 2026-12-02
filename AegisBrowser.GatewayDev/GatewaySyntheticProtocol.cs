using System.Buffers.Binary;

namespace AegisBrowser.GatewayDev;

// Fixed-format, synthetic-only observation tags and loopback fixture ports.
// This channel is not authenticated, conveys no credentials, and does not
// bind a Windows process or user identity to any browser or proxy profile.
internal readonly record struct GatewaySyntheticRequest(Guid ProfileTag, Guid SessionTag,
    Guid GenerationTag, ushort UpstreamPort, ushort DestinationPort)
{
    internal const int FrameLength = 56;
    private const uint Magic = 0x31424741; // AGB1, little-endian

    internal void Validate()
    {
        if (ProfileTag == Guid.Empty || SessionTag == Guid.Empty || GenerationTag == Guid.Empty ||
            UpstreamPort == 0 || DestinationPort == 0 || UpstreamPort == DestinationPort)
            throw new ArgumentException("Invalid synthetic gateway fixture request.");
    }

    internal byte[] Encode()
    {
        Validate();
        byte[] frame = new byte[FrameLength];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, Magic);
        ProfileTag.TryWriteBytes(frame.AsSpan(4, 16));
        SessionTag.TryWriteBytes(frame.AsSpan(20, 16));
        GenerationTag.TryWriteBytes(frame.AsSpan(36, 16));
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(52), UpstreamPort);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(54), DestinationPort);
        return frame;
    }

    internal static GatewaySyntheticRequest Decode(ReadOnlySpan<byte> frame)
    {
        if (frame.Length != FrameLength || BinaryPrimitives.ReadUInt32LittleEndian(frame) != Magic)
            throw new ArgumentException("Invalid synthetic gateway frame.");
        var request = new GatewaySyntheticRequest(new Guid(frame.Slice(4, 16)), new Guid(frame.Slice(20, 16)),
            new Guid(frame.Slice(36, 16)), BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(52, 2)),
            BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(54, 2)));
        request.Validate();
        return request;
    }
}
