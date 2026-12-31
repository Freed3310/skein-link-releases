using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows.Mirror;
using Xunit;

namespace SkeinLink.Integration.Tests;

public sealed class MirrorInputTests
{
    [Fact]
    public void ProbeSucceedsWithoutMirrorWindow()
    {
        var input = new MirrorInput();
        var (accepted, error) = input.Dispatch(new Message.RemoteControl("probe-1", "mac_probe"));
        Assert.True(accepted);
        Assert.Null(error);
    }

    [Fact]
    public void UnknownActionReturnsUnsupportedActionInsteadOfMirrorInactive()
    {
        var input = new MirrorInput();
        var (accepted, error) = input.Dispatch(new Message.RemoteControl("bad-1", "mac_unknown_action"));
        Assert.False(accepted);
        Assert.Equal("unsupported_action", error);
    }

    [Fact]
    public void MapModifiersSeparatesCtrlAltShiftAndWin()
    {
        Assert.Equal(new byte[] { 0x5B }, MirrorInput.MapModifiers(1));
        Assert.Equal(new byte[] { 0x12 }, MirrorInput.MapModifiers(2));
        Assert.Equal(new byte[] { 0x11 }, MirrorInput.MapModifiers(4));
        Assert.Equal(new byte[] { 0x10 }, MirrorInput.MapModifiers(8));
        Assert.Equal(new byte[] { 0x11, 0x5B }, MirrorInput.MapModifiers(4 | 1));
    }

    [Fact]
    public void ClampBrightnessStaysWithinZeroToHundred()
    {
        Assert.Equal(90, MirrorInput.ClampBrightness(100, -10));
        Assert.Equal(0, MirrorInput.ClampBrightness(5, -10));
        Assert.Equal(100, MirrorInput.ClampBrightness(95, 10));
        Assert.Equal(0, MirrorInput.ClampBrightness(0, -10));
    }
}
