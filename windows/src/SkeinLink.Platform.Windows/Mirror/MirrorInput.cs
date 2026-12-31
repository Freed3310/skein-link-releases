using SkeinLink.Core.Control;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows.Control;

namespace SkeinLink.Platform.Windows.Mirror;

public sealed class MirrorInput
{
    private readonly WindowsRemoteControlDispatcher _dispatcher = new();
    private readonly RemoteCommandReplayGuard _replayGuard = new();

    public (bool Accepted, string? Error) Dispatch(Message.RemoteControl action)
    {
        var result = _replayGuard.ExecuteOnce(action.RequestId, () => _dispatcher.Dispatch(action));
        return (result.Accepted, result.Error);
    }

    public static int ClampBrightness(int current, int delta) => WindowsRemoteControlDispatcher.ClampBrightness(current, delta);
    public static byte[] MapModifiers(int mask) => WindowsRemoteControlDispatcher.MapModifiers(mask);
    public static byte MapKey(string text) => WindowsRemoteControlDispatcher.MapKey(text);
    public void ReleaseButtons()
    {
        _dispatcher.ReleaseHeldInput();
        _replayGuard.Clear();
    }
}
