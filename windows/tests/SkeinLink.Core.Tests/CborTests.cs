using SkeinLink.Core.Protocol;
using Xunit;

namespace SkeinLink.Core.Tests;

public sealed class CborTests
{
    [Fact]
    public void RoundTripsIntegersMinimalWidthAndBoundaries()
    {
        long[] values = [0, 1, 23, 24, 255, 256, 65535, 65536, int.MaxValue, long.MaxValue, -1, -24, -25, -256, int.MinValue, long.MinValue];
        foreach (var v in values)
        {
            var encoded = Cbor.Encode(CborValue.Signed(v));
            var decoded = Cbor.Decode(encoded);
            Assert.Equal(v, decoded.AsInt64());
        }
    }

    [Fact]
    public void RejectsDuplicateMapKeys()
    {
        byte[] dup = [0xBF, 0x61, (byte)'a', 0x01, 0x61, (byte)'a', 0x02, 0xFF];
        Assert.Throws<CborException>(() => Cbor.Decode(dup));
    }

    [Fact]
    public void RejectsTrailingBytes()
    {
        byte[] trailing = [0x01, 0x02];
        Assert.Throws<CborException>(() => Cbor.Decode(trailing));
    }

    [Fact]
    public void FramingRoundTripsAndRejectsOversize()
    {
        byte[] payload = [1, 2, 3, 4, 5];
        var framed = Protocol.Framing.Frame(payload);
        Assert.Equal(9, framed.Length);
        Assert.True(Protocol.Framing.TryParseLength(framed.AsSpan(0, 4), out int len));
        Assert.Equal(5, len);
        Assert.Equal(payload, framed.AsSpan(4).ToArray());

        byte[] hugeHeader = [0x02, 0x00, 0x00, 0x00]; // 32 MiB > 16 MiB cap
        Assert.False(Protocol.Framing.TryParseLength(hugeHeader, out _));
    }
}
