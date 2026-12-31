using System.Buffers.Binary;

namespace SkeinLink.Core.Protocol;

public static class Framing
{
    public const int MaxFrameSize = 16 * 1024 * 1024;

    public static byte[] Frame(ReadOnlySpan<byte> payload)
    {
        if (payload.Length > MaxFrameSize)
        {
            throw new InvalidOperationException($"Frame payload too large: {payload.Length} bytes.");
        }

        var output = new byte[4 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(0, 4), (uint)payload.Length);
        payload.CopyTo(output.AsSpan(4));
        return output;
    }

    public static bool TryParseLength(ReadOnlySpan<byte> header, out int length, int maxFrameSize = MaxFrameSize)
    {
        length = 0;
        if (header.Length != 4) return false;
        uint raw = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (raw > (uint)maxFrameSize) return false;
        length = (int)raw;
        return true;
    }

    public static async Task WriteFrameAsync(Stream stream, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
    {
        var framed = Frame(payload.Span);
        await stream.WriteAsync(framed, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<byte[]?> ReadFrameAsync(
        Stream stream,
        int maxFrameSize = MaxFrameSize,
        CancellationToken cancellationToken = default)
    {
        var header = new byte[4];
        int headerRead = await ReadExactOrEofAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (headerRead == 0) return null;
        if (headerRead < 4) throw new EndOfStreamException("Truncated frame length header.");
        if (!TryParseLength(header, out int length, maxFrameSize))
        {
            throw new ProtocolException($"Frame length exceeds limit ({maxFrameSize}).");
        }

        var payload = new byte[length];
        if (length > 0)
        {
            int bodyRead = await ReadExactOrEofAsync(stream, payload, cancellationToken).ConfigureAwait(false);
            if (bodyRead < length) throw new EndOfStreamException("Truncated frame payload.");
        }
        return payload;
    }

    private static async Task<int> ReadExactOrEofAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), cancellationToken).ConfigureAwait(false);
            if (read == 0) return total;
            total += read;
        }
        return total;
    }
}
