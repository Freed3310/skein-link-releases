namespace SkeinLink.Core.Control;

public readonly record struct RemoteControlResult(bool Accepted, string? Error = null)
{
    public static readonly RemoteControlResult AcceptedOk = new(true, null);
    public static readonly RemoteControlResult SystemEventFailed = new(false, "system_event_failed");
}

public interface IRemoteControlDispatcher
{
    RemoteControlResult Dispatch(Protocol.Message.RemoteControl command);
    void ReleaseHeldInput();
}

public enum UniversalControlPhoneSide
{
    Left,
    Right
}

public static class UniversalControlPhoneSideCodec
{
    public static UniversalControlPhoneSide Parse(string? raw) =>
        string.Equals(raw?.Trim(), "left", StringComparison.OrdinalIgnoreCase)
            ? UniversalControlPhoneSide.Left
            : UniversalControlPhoneSide.Right;

    public static string ToWire(this UniversalControlPhoneSide side) =>
        side == UniversalControlPhoneSide.Left ? "left" : "right";
}

public enum UniversalControlPhase
{
    Idle,
    Activating,
    Active
}

public sealed record UniversalControlState(
    bool Enabled,
    UniversalControlPhoneSide PhoneSide,
    bool PeerConnected,
    UniversalControlPhase Phase,
    string? LastError,
    bool HookAvailable);
