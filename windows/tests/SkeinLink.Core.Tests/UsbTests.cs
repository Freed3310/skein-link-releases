using SkeinLink.Core.Usb;
using SkeinLink.Core.Routing;
using SkeinLink.Core.Settings;
using Xunit;

namespace SkeinLink.Core.Tests;

public sealed class UsbTests
{
    [Fact]
    public void MuxMatchesSwiftAndAndroid()
    {
        Assert.Equal("0100000003E28D", Convert.ToHexString(new MuxFrame(MuxKind.Open, 3, [0xE2, 0x8D]).Encode()));
        Assert.Equal("0000000000", Convert.ToHexString(new MuxFrame(MuxKind.Control, 0, []).Encode()));
        foreach (var kind in Enum.GetValues<MuxKind>())
        foreach (uint id in new uint[] { 0, 1, 2, 255, 256, 65535, 16777216, int.MaxValue, uint.MaxValue })
        {
            var frame = MuxFrame.Decode(new MuxFrame(kind, id, [7]).Encode());
            Assert.Equal((kind, id, (byte)7), (frame.Kind, frame.Id, frame.Payload.Single()));
        }
        Assert.Equal(2u, MuxFrame.FirstStreamId(true));
        Assert.Equal(3u, MuxFrame.FirstStreamId(false));
        Assert.Equal(1u, MuxFrame.NextStreamId(uint.MaxValue));
        Assert.Empty(MuxFrame.Decode([3,0,0,0,4]).Payload);
    }

    [Fact]
    public void RejectsUnknownAndOversizeBeforeEncryption()
    {
        for (int i = 0; i < 5; i++)
            Assert.Throws<InvalidDataException>(() => MuxFrame.Decode(new byte[i]));
        Assert.Throws<InvalidDataException>(() => MuxFrame.Decode([4,0,0,0,0]));
        Assert.Throws<InvalidDataException>(() => new MuxFrame(MuxKind.Data, 3, new byte[MuxFrame.MaxPayload + 1]).Encode());
        Assert.Equal(16777216 - 28, new MuxFrame(MuxKind.Data, 3, new byte[MuxFrame.MaxPayload]).Encode().Length);
    }

    [Fact]
    public void AccessoryContract()
    {
        Assert.True(AoaProtocol.IsAccessory(0x18D1, 0x2D00));
        Assert.True(AoaProtocol.IsAccessory(0x18D1, 0x2D01));
        Assert.False(AoaProtocol.IsAccessory(0, 0x2D01));
        Assert.False(AoaProtocol.IsAccessory(0x18D1, 0x2D02));
        Assert.False(AoaProtocol.Supported([1]));
        Assert.False(AoaProtocol.Supported([0,0]));
        Assert.True(AoaProtocol.Supported([1,0]));
        Assert.Equal("Skein Link Android\0"u8.ToArray(), AoaProtocol.Payload(1));
        Assert.Equal("0000000000000001\0"u8.ToArray(), AoaProtocol.Payload(5));
        Assert.Equal(6, AoaProtocol.Strings.Count);
    }

    [Fact]
    public void CablePreferredUntilRemoved()
    {
        HashSet<string> links = ["lan","cloud","usb","ble"];
        Assert.Equal("usb", TransportRoutingPolicy.SelectedBulkTransportId(null, links, false));
        Assert.Equal("ble", TransportRoutingPolicy.SelectedTransportId(["ble","usb"], links));
        links.Remove("usb");
        Assert.Equal("lan", TransportRoutingPolicy.SelectedBulkTransportId(null, links, true));
    }
}
