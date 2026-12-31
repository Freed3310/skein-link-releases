using System.Buffers.Binary;

namespace SkeinLink.Core.Protocol;

public static class MicrophonePcm
{
    private static readonly byte[] Header = Convert.FromHexString("534B4155000000010000BB800000000100000002");
    public const int MaxFrameBytes = 256 * 1024;

    public static async Task ReadAsync(Stream input, Action<ReadOnlyMemory<byte>> sink, CancellationToken stop)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(5000);
        byte[] prefix = new byte[Header.Length];
        await input.ReadExactlyAsync(prefix, deadline.Token).ConfigureAwait(false);
        if (!prefix.AsSpan().SequenceEqual(Header)) throw new InvalidDataException("Invalid SKAU header");

        var buffer = new byte[MaxFrameBytes];
        try
        {
            while (true)
            {
                deadline.CancelAfter(5000);
                await input.ReadExactlyAsync(prefix.AsMemory(0, 4), deadline.Token).ConfigureAwait(false);
                int length = BinaryPrimitives.ReadInt32BigEndian(prefix);
                if (length <= 0 || length > MaxFrameBytes || (length & 1) != 0)
                    throw new InvalidDataException("Invalid SKAU frame size");
                var frame = buffer.AsMemory(0, length);
                await input.ReadExactlyAsync(frame, deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                sink(frame);
            }
        }
        finally { Array.Clear(buffer); }
    }

    public static int Peak(ReadOnlySpan<byte> pcm)
    {
        int peak = 0;
        for (int i = 0; i < pcm.Length; i += 2)
            peak = Math.Max(peak, Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(pcm[i..])));
        return peak;
    }
}
