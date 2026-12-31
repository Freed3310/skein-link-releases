using SkeinLink.Core.Protocol;

namespace SkeinLink.Core.Control;

public enum HotspotState { Idle, Requesting, AwaitingUser, Active, Failed }

public sealed class HotspotCoordinator
{
    private readonly object _gate = new();
    private string? _pending;
    private volatile HotspotState _state;
    public HotspotState State => _state;

    public static bool ShowHint(string? route, HotspotState state, bool lanConnected, bool dismissed) =>
        route == Settings.TransportPriorityDefaults.Ble && !dismissed && !(state == HotspotState.Active && lanConnected);

    public Message.HotspotRequest? Begin(bool reopen = false)
    {
        lock (_gate)
        {
            if (_state is not (HotspotState.Idle or HotspotState.Failed)
                && !(reopen && _state == HotspotState.AwaitingUser)) return null;
            _state = HotspotState.Requesting;
            return new Message.HotspotRequest(_pending = Guid.NewGuid().ToString());
        }
    }

    public void Answer(string id, bool failed)
    {
        lock (_gate)
        {
            if (_pending != id || _state != HotspotState.Requesting) return;
            _state = failed ? HotspotState.Failed : HotspotState.AwaitingUser;
            if (failed) _pending = null;
        }
    }

    public Message.HotspotStop? Cancel()
    {
        lock (_gate)
        {
            if (_pending is null) return null;
            var stop = new Message.HotspotStop(_pending);
            Status(false);
            return stop;
        }
    }

    public void Status(bool active)
    {
        lock (_gate)
        {
            _pending = null;
            _state = active ? HotspotState.Active : HotspotState.Idle;
        }
    }
}
