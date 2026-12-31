using System.Buffers.Binary;
using SkeinLink.Core.Protocol;

namespace SkeinLink.Core.Usb;

public enum MuxKind : byte { Control, Open, Data, Close }

public readonly record struct MuxFrame(MuxKind Kind, uint Id, byte[] Payload)
{
    public const int HeaderSize = 5;
    public const int MaxPayload = Protocol.Framing.MaxFrameSize - HeaderSize - Crypto.BleSessionCipher.MinFrameSizeBytes;

    public static uint FirstStreamId(bool initiator) => initiator ? 2u : 3u;
    public static uint NextStreamId(uint previous) => unchecked(previous + 2);

    public byte[] Encode()
    {
        if (Kind > MuxKind.Close || Payload.Length > MaxPayload)
            throw new InvalidDataException("Invalid USB frame.");
        var bytes = new byte[HeaderSize + Payload.Length];
        bytes[0] = (byte)Kind;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(1), Id);
        Payload.CopyTo(bytes, HeaderSize);
        return bytes;
    }

    public static MuxFrame Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < HeaderSize || bytes.Length > HeaderSize + MaxPayload || bytes[0] > (byte)MuxKind.Close)
            throw new InvalidDataException("Invalid USB frame.");
        return new((MuxKind)bytes[0], BinaryPrimitives.ReadUInt32BigEndian(bytes[1..]), bytes[HeaderSize..].ToArray());
    }
}
