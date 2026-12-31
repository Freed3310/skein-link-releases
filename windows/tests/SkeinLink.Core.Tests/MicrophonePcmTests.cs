using System.Buffers.Binary;
using SkeinLink.Core.Protocol;
using Xunit;

namespace SkeinLink.Core.Tests;

public sealed class MicrophonePcmTests
{
    private static byte[] Packet() => Convert.FromHexString("534B4155000000010000BB800000000100000002000000040180FF7F");

    private sealed class Fragmented(byte[] data) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
            => base.ReadAsync(buffer[..1], token);
    }

    [Fact]
    public async Task SingleByteReadsAndPartialTailNeverEmitIncompleteSamples()
    {
        byte[] packet = Packet();
        using var stream = new Fragmented([.. packet, .. packet[20..], .. packet[20..^1]]);
        int count = 0;
        await Assert.ThrowsAsync<EndOfStreamException>(() => MicrophonePcm.ReadAsync(stream, frame =>
        {
            Assert.True(frame.Span.SequenceEqual(packet.AsSpan(24)));
            Assert.Equal(32767, MicrophonePcm.Peak(frame.Span));
            count++;
        }, default));
        Assert.Equal(2, count);
        Assert.Equal(32768, MicrophonePcm.Peak([0, 128]));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(4, 2)]
    [InlineData(8, 44100)]
    [InlineData(12, 2)]
    [InlineData(16, 4)]
    [InlineData(20, -1)]
    [InlineData(20, 0)]
    [InlineData(20, 3)]
    [InlineData(20, 262146)]
    public async Task RejectsMalformedInputBeforeDelivery(int offset, int value)
    {
        var packet = Packet();
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(offset), value);
        using var stream = new MemoryStream(packet);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            MicrophonePcm.ReadAsync(stream, _ => Assert.Fail("Unexpected PCM"), default));
    }
}
