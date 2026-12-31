using System.Buffers.Binary;
using System.Security.Cryptography;
using SkeinLink.Core.Protocol;

namespace SkeinLink.Core.Framing;

public sealed class BleFrameException : Exception
{
    public BleFrameException(string message) : base(message) { }
}

public sealed record BleFrame(ushort MessageId, ushort Sequence, ushort Total, byte[] Data)
{
    public bool Equals(BleFrame? other) =>
        other is not null &&
        MessageId == other.MessageId &&
        Sequence == other.Sequence &&
        Total == other.Total &&
        Data.AsSpan().SequenceEqual(other.Data);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(MessageId);
        hash.Add(Sequence);
        hash.Add(Total);
        hash.AddBytes(Data);
        return hash.ToHashCode();
    }
}

public static class BleFrameCodec
{
    public const int HeaderSize = 6;

    public static byte[] Encode(BleFrame frame)
    {
        var output = new byte[HeaderSize + frame.Data.Length];
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(0, 2), frame.MessageId);
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(2, 2), frame.Sequence);
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(4, 2), frame.Total);
        frame.Data.CopyTo(output, HeaderSize);
        return output;
    }

    public static BleFrame Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize)
            throw new BleFrameException("Malformed BLE frame: shorter than 6-byte header.");

        return new BleFrame(
            MessageId: BinaryPrimitives.ReadUInt16BigEndian(data.Slice(0, 2)),
            Sequence: BinaryPrimitives.ReadUInt16BigEndian(data.Slice(2, 2)),
            Total: BinaryPrimitives.ReadUInt16BigEndian(data.Slice(4, 2)),
            Data: data.Slice(HeaderSize).ToArray());
    }

    public static IReadOnlyList<BleFrame> Chunk(ushort messageId, ReadOnlySpan<byte> payload, int maxChunkDataSize)
    {
        if (maxChunkDataSize <= 0)
            throw new BleFrameException("Malformed BLE frame: chunk capacity must be positive.");

        if (payload.IsEmpty)
            return [new BleFrame(messageId, 0, 1, [])];

        int count = (payload.Length + maxChunkDataSize - 1) / maxChunkDataSize;
        if (count > ushort.MaxValue)
            throw new BleFrameException("Malformed BLE frame: too many chunks.");

        var frames = new BleFrame[count];
        for (int seq = 0; seq < count; seq++)
        {
            int start = seq * maxChunkDataSize;
            int length = Math.Min(maxChunkDataSize, payload.Length - start);
            frames[seq] = new BleFrame(messageId, (ushort)seq, (ushort)count, payload.Slice(start, length).ToArray());
        }
        return frames;
    }
}

public sealed class BleFrameReassembler
{
    private readonly int _maximumPendingMessages;
    private readonly int _maximumChunksPerMessage;
    private readonly int _maximumPayloadSize;
    private readonly Dictionary<ushort, byte[]?[]> _pending = [];

    public BleFrameReassembler(
        int maximumPendingMessages = 8,
        int maximumChunksPerMessage = 4096,
        int maximumPayloadSize = 16 * 1024 * 1024)
    {
        _maximumPendingMessages = maximumPendingMessages;
        _maximumChunksPerMessage = maximumChunksPerMessage;
        _maximumPayloadSize = maximumPayloadSize;
    }

    public byte[]? Accept(BleFrame frame)
    {
        if (frame.Total == 0)
            throw new BleFrameException("Malformed BLE frame: total must be positive.");
        if (frame.Sequence >= frame.Total)
            throw new BleFrameException("Malformed BLE frame: sequence is out of range.");
        if (frame.Total > _maximumChunksPerMessage)
            throw new BleFrameException("Malformed BLE frame: chunk count exceeds limit.");

        if (!_pending.TryGetValue(frame.MessageId, out var slots))
        {
            if (_pending.Count >= _maximumPendingMessages)
                throw new BleFrameException("Malformed BLE frame: too many incomplete messages.");
            slots = new byte[]?[frame.Total];
            _pending[frame.MessageId] = slots;
        }
        else if (slots.Length != frame.Total)
        {
            slots = new byte[]?[frame.Total];
            _pending[frame.MessageId] = slots;
        }

        slots[frame.Sequence] = frame.Data;

        long accumulated = 0;
        bool complete = true;
        for (int i = 0; i < slots.Length; i++)
        {
            var chunk = slots[i];
            if (chunk is null) complete = false;
            else accumulated += chunk.Length;
        }

        if (accumulated > _maximumPayloadSize)
        {
            _pending.Remove(frame.MessageId);
            throw new BleFrameException("Malformed BLE frame: payload exceeds limit.");
        }

        if (!complete) return null;

        _pending.Remove(frame.MessageId);
        var result = new byte[accumulated];
        int offset = 0;
        for (int i = 0; i < slots.Length; i++)
        {
            var chunk = slots[i]!;
            chunk.CopyTo(result, offset);
            offset += chunk.Length;
        }
        return result;
    }

    public void Reset() => _pending.Clear();
}

public static class BleGattProfile
{
    public const int AttHeaderOverhead = 3;
    public const int DefaultAttMtu = 23;
    public const int MaximumGattAttributeValueBytes = 512;

    private static readonly byte[] DiscoveryPrefix = "skeinlink-ble-discovery/1"u8.ToArray();

    public static Guid DiscoveryUuid(ReadOnlySpan<byte> nonce)
    {
        if (nonce.Length != 32)
            throw new ArgumentException("Pairing nonce must be 32 bytes.", nameof(nonce));

        var input = new byte[DiscoveryPrefix.Length + nonce.Length];
        DiscoveryPrefix.CopyTo(input, 0);
        nonce.CopyTo(input.AsSpan(DiscoveryPrefix.Length));
        var digest = SHA256.HashData(input);
        return new Guid(digest.AsSpan(0, 16), bigEndian: true);
    }

    public static int MaximumChunkDataSize(int negotiatedMtu)
    {
        int maxValueSize = Math.Min(Math.Max(negotiatedMtu, DefaultAttMtu) - AttHeaderOverhead, MaximumGattAttributeValueBytes);
        return Math.Max(1, maxValueSize - BleFrameCodec.HeaderSize);
    }
}

public struct BleStartupSyncGate
{
    public bool IsWaitingForCatalog { get; private set; }

    public bool Begin(bool hasActiveLanConnection)
    {
        IsWaitingForCatalog = !hasActiveLanConnection;
        return !IsWaitingForCatalog;
    }

    public bool CatalogCompleted()
    {
        if (!IsWaitingForCatalog) return false;
        IsWaitingForCatalog = false;
        return true;
    }

    public bool FallbackExpired() => CatalogCompleted();

    public void Reset() => IsWaitingForCatalog = false;
}
