using SkeinLink.Core.Mirror;
using SkeinLink.Core.Protocol;
using SkeinLink.Core.Routing;
using Xunit;

namespace SkeinLink.Core.Tests;

public sealed class Stage3CMirrorTests
{
    private static byte[] Fixture(string name) => Convert.FromHexString(File.ReadAllText(
        Path.Combine(GoldenFixtureLocator.GetGoldenDirectory(), $"message_{name}_v1.hex")).Trim());

    [Fact]
    public void AndroidAndSwiftDefaultsAndFeedback()
    {
        var probe = new Message.RemoteControl("","mac_probe");
        Assert.Equal(Fixture("remote_control_minimal"),MessageCodec.Encode(probe));
        var swift = Assert.IsType<Message.RemoteControl>(MessageCodec.Decode(Fixture("remote_control_minimal_swift")));
        Assert.Equal(probe.Action,swift.Action);
        Assert.Equal(0,swift.EndX);
        var feedback = new Message.MirrorFeedback("mac_to_android",42,20,2,1000);
        Assert.Equal(Fixture("mirror_feedback"),MessageCodec.Encode(feedback));
        Assert.Equal(feedback,MessageCodec.Decode(Fixture("mirror_feedback")));
    }

    [Fact]
    public void ControlRoundTripsAndNeverUsesBle()
    {
        Message[] messages = [new Message.MirrorRequest("1"), new Message.MirrorRequest("2","mac_to_android"),
            new Message.MirrorState("mac_to_android","streaming",12345,"PC"),
            new Message.MirrorFeedback("android_to_mac",123,56,1,1000),
            new Message.RemoteControl("3","swipe",100,200,0,350,240),
            new Message.RemoteControl("4","mac_pointer_move",EndX:-200,EndY:50),
            new Message.RemoteControlResult("5",false,"accessibility_disabled")];
        foreach (var m in messages)
        {
            Assert.Equal(m,MessageCodec.Decode(MessageCodec.Encode(m)));
            bool expectedBle = m is Message.RemoteControl { Action: "mac_pointer_move" } or Message.RemoteControlResult;
            Assert.Equal(expectedBle, TransportRoutingPolicy.IsAllowedOverBle(m));
        }
        Assert.DoesNotContain("private",new Message.RemoteControl("6","secure_text",Text:"private").ToString());
    }

    [Theory]
    [InlineData(0,1000,2500)]
    [InlineData(90,2500,9000)]
    [InlineData(180,9000,7500)]
    [InlineData(270,7500,1000)]
    public void TapsFollowClockwiseImage(int angle,int x,int y) =>
        Assert.Equal((x,y),MirrorHeader.Map(.1,.25,angle));

    [Fact]
    public void CodecDetectorIdentifiesHevcAndAvcCorrectly()
    {
        Assert.True(MirrorCodecDetector.IsHevc([0, 0, 0, 1, 0x40, 0x01, 0x0C, 0x01]));
        Assert.True(MirrorCodecDetector.IsHevc([0, 0, 1, 0x42, 0x01, 0x01]));
        Assert.True(MirrorCodecDetector.IsHevc([0, 0, 0, 1, 0x46, 0x01, 0x50, 0, 0, 0, 1, 0x44, 0x01, 0xC1]));
        Assert.True(MirrorCodecDetector.IsHevc([0, 0, 1, 0x4E, 0x01, 0x05, 0, 0, 0, 1, 0x26, 0x01, 0xAF]));
        Assert.False(MirrorCodecDetector.IsHevc([0, 0, 0, 1, 0x67, 0x42, 0x00, 0x1F, 0, 0, 0, 1, 0x68, 0xCE]));
        Assert.False(MirrorCodecDetector.IsHevc([0, 0, 0, 1, 0x65, 0x88, 0x84]));
        Assert.False(MirrorCodecDetector.IsHevc([]));
        Assert.False(MirrorCodecDetector.IsHevc([0, 0, 1]));
        Assert.False(MirrorCodecDetector.IsHevc([0, 0, 0, 1, 0x40, 0x00]));
        Assert.False(MirrorCodecDetector.IsHevc([0, 0, 0, 1, 0xC0, 0x01]));
    }

    [Fact]
    public async Task NetworkByteOrderAndTruncatedFrame()
    {
        var h = new MirrorHeader(572,1280);
        Assert.Equal("534B4D52000000010000023C0000050000000000",Convert.ToHexString(h.Encode()));
        Assert.Equal(h,MirrorHeader.Parse(h.Encode()));
        Assert.True(MirrorHeader.Parse(new MirrorHeader(0,0,true).Encode()).Viewer);
        Assert.Throws<InvalidDataException>(()=>MirrorHeader.Parse(new MirrorHeader(9000,8).Encode()));
        using var s = new MemoryStream();
        await new MirrorFrame([1,2],42,1).WriteAsync(s,default);
        Assert.Equal("00000002000000000000002A000000010102",Convert.ToHexString(s.ToArray()));
        s.Position = 0;
        Assert.Equal(42,(await MirrorFrame.ReadAsync(s,default)).Pts);
        s.SetLength(17);
        s.Position = 0;
        await Assert.ThrowsAsync<EndOfStreamException>(()=>MirrorFrame.ReadAsync(s,default));
        await Assert.ThrowsAsync<InvalidDataException>(()=>MirrorFrame.ReadAsync(new MemoryStream(new byte[16]),default));
    }

    [Fact]
    public void AdaptOnlyToCurrentSessionAndRecoverGradually()
    {
        var q = new MirrorQuality(false);
        q.Sent(10,0);
        var bad = new Message.MirrorFeedback("mac_to_android",10,10,5,1000);
        q.Report(bad with { Direction="android_to_mac" },10);
        Assert.Equal(8000000,q.Rate(10));
        q.Report(bad,30);
        Assert.Equal(4000000,q.Rate(30));
        for (int i=1;i<=11;i++)
        {
            q.Sent(10+i,1000*i);
            q.Report(bad with { PresentationTimeUs=10+i, DroppedFrames=0 },1000*i+30);
        }
        Assert.Equal(6000000,q.Rate(11030));
        Assert.Equal(4000000,q.Rate(15000));
    }
}
