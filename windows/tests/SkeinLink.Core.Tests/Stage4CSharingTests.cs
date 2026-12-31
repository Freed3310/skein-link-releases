using SkeinLink.Core.Control;
using SkeinLink.Core.Protocol;
using SkeinLink.Core.Routing;
using Xunit;

namespace SkeinLink.Core.Tests;

public sealed class Stage4CSharingTests
{
    [Fact]
    public void HomeHintFollowsSelectedRouteAndSessionDismissal()
    {
        foreach (var route in new string?[] { null, "usb", "lan", "cloud" })
            Assert.False(HotspotCoordinator.ShowHint(route, HotspotState.Idle, false, false));
        Assert.False(HotspotCoordinator.ShowHint("ble", HotspotState.Idle, false, true));
        Assert.False(HotspotCoordinator.ShowHint("ble", HotspotState.Active, true, false));
        Assert.True(HotspotCoordinator.ShowHint("ble", HotspotState.Idle, true, false));
        foreach (var state in Enum.GetValues<HotspotState>())
            Assert.True(HotspotCoordinator.ShowHint("ble", state, false, false));
    }

    [Fact]
    public void ReopenFromHomeDoesNotCancelOrAcceptPreviousRequest()
    {
        var c = new HotspotCoordinator();
        var id = c.Begin()!.RequestId;
        Assert.Null(c.Begin(reopen: true));
        c.Answer(id, false);
        var next = c.Begin(reopen: true)!.RequestId;
        Assert.NotEqual(id, next);
        c.Answer(id, true);
        Assert.Equal(HotspotState.Requesting, c.State);
        Assert.Equal(next, c.Cancel()!.RequestId);
    }

    [Fact]
    public void HotspotFramesRoundTripIncludingAndroidDefaults()
    {
        Message[] messages = [new Message.HotspotRequest("1"), new Message.HotspotStop("1"),
            new Message.HotspotCredentials(""), new Message.HotspotCredentials("1", Error: "denied"),
            new Message.HotspotStatus(true), new Message.HotspotStatus(false)];
        foreach (var m in messages)
        {
            Assert.True(TransportRoutingPolicy.IsAllowedOverBle(m));
            Assert.Equal(m, MessageCodec.Decode(MessageCodec.Encode(m)));
        }
        var invalid = new Message.Unknown("hotspot_status", CborValue.MakeMap());
        Assert.Throws<ProtocolException>(() => MessageCodec.Decode(MessageCodec.Encode(invalid)));
        Assert.DoesNotContain("secret", new Message.HotspotCredentials("a", "net", "secret").ToString());
    }

    [Fact]
    public void SettingsAreNotTetheringAndLateRepliesCannotOverrideStatus()
    {
        var c = new HotspotCoordinator();
        var id = c.Begin()!.RequestId;
        Assert.Null(c.Begin());
        c.Answer("stale", false);
        Assert.Equal(HotspotState.Requesting, c.State);
        c.Answer(id, false);
        Assert.Equal(HotspotState.AwaitingUser, c.State);
        c.Answer(id, true);
        Assert.Equal(HotspotState.AwaitingUser, c.State);
        Assert.Equal(id, c.Cancel()!.RequestId);
        Assert.Equal(HotspotState.Idle, c.State);
        var next = c.Begin()!.RequestId;
        c.Answer(id, true);
        Assert.Equal(HotspotState.Requesting, c.State);
        c.Answer(next, true);
        Assert.Equal(HotspotState.Failed, c.State);
        var last = c.Begin()!.RequestId;
        c.Status(true);
        c.Answer(last, true);
        Assert.Equal(HotspotState.Active, c.State);
        Assert.Null(c.Cancel());
        c.Status(false);
        Assert.Equal(HotspotState.Idle, c.State);
    }
}
