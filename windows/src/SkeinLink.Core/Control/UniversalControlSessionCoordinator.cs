using SkeinLink.Core.Protocol;

namespace SkeinLink.Core.Control;

public sealed class UniversalControlSessionCoordinator
{
    public const long ActivationTimeoutMs = 3_000;
    public const long HeartbeatIntervalMs = 2_000;
    public const long HeartbeatWatchdogMs = 6_000;
    public const long NormalCooldownMs = 1_000;
    public const long SystemInterruptCooldownMs = 1_500;
    public const long ScrollClickSuppressMs = 500;
    public const int DragMoveThreshold = 150;

    private readonly object _lock = new();
    private readonly Func<long> _nowMs;
    private readonly Func<string> _newId;
    private readonly Action<Message.RemoteControl> _send;
    private readonly Action<DisplayMonitorRect, UniversalControlPhoneSide, int>? _onReleaseCapture;
    private readonly Action<DisplayMonitorRect, UniversalControlPhoneSide>? _onEnterCapture;
    private readonly Action<UniversalControlState>? _onStateChanged;
    private readonly UniversalControlEdgeGate _edgeGate = new();
    private readonly UniversalControlReturnGate _returnGate = new();

    private bool _enabled;
    private UniversalControlPhoneSide _phoneSide;
    private bool _peerConnected;
    private bool _hookAvailable = true;
    private bool _mirrorControlActive;
    private bool _recordingShortcut;
    private UniversalControlPhase _phase = UniversalControlPhase.Idle;
    private string? _lastError;

    private UniversalControlRemotePointer _remotePointer;
    private DisplayMonitorRect _entryMonitor;
    private string? _pendingEnterRequestId;
    private long _activationDeadlineMs;
    private string? _pendingHeartbeatRequestId;
    private long _lastHeartbeatSentMs;
    private long _lastHeartbeatAckMs;
    private long _activationCooldownUntilMs;

    private (int X, int Y, long DownMs)? _pointerDown;
    private long _suppressClickUntilMs;

    public UniversalControlSessionCoordinator(
        bool enabled,
        UniversalControlPhoneSide phoneSide,
        Action<Message.RemoteControl> send,
        Func<long>? nowMs = null,
        Func<string>? newId = null,
        Action<DisplayMonitorRect, UniversalControlPhoneSide>? onEnterCapture = null,
        Action<DisplayMonitorRect, UniversalControlPhoneSide, int>? onReleaseCapture = null,
        Action<UniversalControlState>? onStateChanged = null)
    {
        _enabled = enabled;
        _phoneSide = phoneSide;
        _send = send ?? throw new ArgumentNullException(nameof(send));
        _nowMs = nowMs ?? (() => Environment.TickCount64);
        _newId = newId ?? (() => Guid.NewGuid().ToString());
        _onEnterCapture = onEnterCapture;
        _onReleaseCapture = onReleaseCapture;
        _onStateChanged = onStateChanged;
        _remotePointer = new UniversalControlRemotePointer(phoneSide, 5_000);
    }

    public UniversalControlState State
    {
        get
        {
            lock (_lock) return SnapshotLocked();
        }
    }

    public bool IsCapturingInput
    {
        get
        {
            lock (_lock) return _phase == UniversalControlPhase.Active;
        }
    }

    public bool IsSessionLive
    {
        get
        {
            lock (_lock) return _phase is UniversalControlPhase.Activating or UniversalControlPhase.Active;
        }
    }

    public UniversalControlRemotePointer RemotePointer
    {
        get
        {
            lock (_lock) return _remotePointer;
        }
    }

    public void SetEnabled(bool enabled)
    {
        bool changed = false;
        bool shouldExit = false;
        DisplayMonitorRect monitor = default;
        UniversalControlPhoneSide side = UniversalControlPhoneSide.Right;
        int returnY = 5_000;
        UniversalControlState snapshot;

        lock (_lock)
        {
            if (_enabled == enabled) return;
            _enabled = enabled;
            _lastError = null;
            if (enabled) _hookAvailable = true;
            changed = true;
            if (!enabled)
            {
                (shouldExit, monitor, side, returnY) = ResetSessionLocked(sendExit: true, error: null, cooldownMs: NormalCooldownMs);
            }
            snapshot = SnapshotLocked();
        }

        ApplyExitSideEffects(shouldExit, monitor, side, returnY);
        if (changed) _onStateChanged?.Invoke(snapshot);
    }

    public void SetPhoneSide(UniversalControlPhoneSide side)
    {
        bool shouldExit = false;
        DisplayMonitorRect monitor = default;
        UniversalControlPhoneSide oldSide = UniversalControlPhoneSide.Right;
        int returnY = 5_000;
        UniversalControlState snapshot;

        lock (_lock)
        {
            if (_phoneSide == side) return;
            oldSide = _phoneSide;
            _phoneSide = side;
            _edgeGate.Reset();
            _returnGate.Reset();
            if (_phase != UniversalControlPhase.Idle)
            {
                (shouldExit, monitor, _, returnY) = ResetSessionLocked(sendExit: true, error: null, cooldownMs: NormalCooldownMs);
            }
            snapshot = SnapshotLocked();
        }

        ApplyExitSideEffects(shouldExit, monitor, oldSide, returnY);
        _onStateChanged?.Invoke(snapshot);
    }

    public void SetHookAvailable(bool available, string? error = null)
    {
        bool shouldExit = false;
        DisplayMonitorRect monitor = default;
        UniversalControlPhoneSide side = UniversalControlPhoneSide.Right;
        int returnY = 5_000;
        UniversalControlState snapshot;

        lock (_lock)
        {
            bool stateChanged = _hookAvailable != available || (!available && _lastError != (error ?? "hook_unavailable"));
            _hookAvailable = available;
            if (!available)
            {
                _lastError = error ?? "hook_unavailable";
                (shouldExit, monitor, side, returnY) = ResetSessionLocked(sendExit: true, error: _lastError, cooldownMs: SystemInterruptCooldownMs);
            }
            else if (_lastError == "hook_unavailable")
            {
                _lastError = null;
            }
            if (!stateChanged && !shouldExit) return;
            snapshot = SnapshotLocked();
        }

        ApplyExitSideEffects(shouldExit, monitor, side, returnY);
        _onStateChanged?.Invoke(snapshot);
    }

    public void PeerConnectionChanged(bool connected)
    {
        bool shouldExit = false;
        DisplayMonitorRect monitor = default;
        UniversalControlPhoneSide side = UniversalControlPhoneSide.Right;
        int returnY = 5_000;
        UniversalControlState snapshot;

        lock (_lock)
        {
            if (_peerConnected == connected && connected) return;
            _peerConnected = connected;
            _edgeGate.Reset();
            if (!connected)
            {
                long cooldown = _phase == UniversalControlPhase.Idle ? 0 : SystemInterruptCooldownMs;
                (shouldExit, monitor, side, returnY) = ResetSessionLocked(sendExit: false, error: null, cooldownMs: cooldown);
            }
            snapshot = SnapshotLocked();
        }

        if (shouldExit) _onReleaseCapture?.Invoke(monitor, side, returnY);
        _onStateChanged?.Invoke(snapshot);
    }

    public void SetMirrorControlActive(bool active)
    {
        bool shouldExit = false;
        DisplayMonitorRect monitor = default;
        UniversalControlPhoneSide side = UniversalControlPhoneSide.Right;
        int returnY = 5_000;
        UniversalControlState? snapshot = null;

        lock (_lock)
        {
            _mirrorControlActive = active;
            if (active && _phase != UniversalControlPhase.Idle)
            {
                (shouldExit, monitor, side, returnY) = ResetSessionLocked(sendExit: true, error: null, cooldownMs: NormalCooldownMs);
                snapshot = SnapshotLocked();
            }
        }

        ApplyExitSideEffects(shouldExit, monitor, side, returnY);
        if (snapshot is not null) _onStateChanged?.Invoke(snapshot);
    }

    public void SetRecordingShortcut(bool recording)
    {
        lock (_lock)
        {
            _recordingShortcut = recording;
            if (recording) _edgeGate.Reset();
        }
    }

    public void ObserveEdgeMove(
        int pointerX,
        int pointerY,
        double logicalDeltaX,
        IReadOnlyList<DisplayMonitorRect> monitors,
        bool anyButtonDown)
    {
        Message.RemoteControl? enterMsg = null;
        UniversalControlState? snapshot = null;

        lock (_lock)
        {
            if (!_enabled || !_peerConnected || !_hookAvailable || _mirrorControlActive || _recordingShortcut || _phase != UniversalControlPhase.Idle)
                return;
            long now = _nowMs();
            if (now < _activationCooldownUntilMs) return;

            var monitor = UniversalControlMonitorGeometry.FindContainingMonitor(monitors, pointerX, pointerY);
            if (monitor is null)
            {
                _edgeGate.Reset();
                return;
            }
            bool external = UniversalControlMonitorGeometry.IsExternalEdge(monitors, monitor.Value, pointerY, _phoneSide);
            if (!_edgeGate.Observe(pointerX, pointerY, logicalDeltaX, monitor.Value, external, _phoneSide, anyButtonDown, now))
                return;

            int androidY = UniversalControlMonitorGeometry.NormalizeYToAndroid(monitor.Value, pointerY);
            _entryMonitor = monitor.Value;
            _remotePointer = new UniversalControlRemotePointer(_phoneSide, androidY);
            _phase = UniversalControlPhase.Activating;
            _lastError = null;
            _pendingEnterRequestId = _newId();
            _activationDeadlineMs = now + ActivationTimeoutMs;
            _pendingHeartbeatRequestId = null;
            _pointerDown = null;
            _returnGate.Reset();

            enterMsg = new Message.RemoteControl(
                _pendingEnterRequestId,
                "uc_enter",
                StartX: _remotePointer.X,
                StartY: _remotePointer.Y);
            snapshot = SnapshotLocked();
        }

        _send(enterMsg);
        _onStateChanged?.Invoke(snapshot);
    }

    public bool ApplyRemoteControlResult(string requestId, bool accepted, string? error)
    {
        if (string.IsNullOrEmpty(requestId)) return false;

        bool enterCapture = false;
        bool releaseCapture = false;
        DisplayMonitorRect monitor = default;
        UniversalControlPhoneSide side = UniversalControlPhoneSide.Right;
        int returnY = 5_000;
        UniversalControlState? snapshot = null;

        lock (_lock)
        {
            long now = _nowMs();
            if (requestId == _pendingEnterRequestId)
            {
                _pendingEnterRequestId = null;
                if (!accepted)
                {
                    var err = string.IsNullOrWhiteSpace(error) ? "universal_control_rejected" : error;
                    (_, monitor, side, returnY) = ResetSessionLocked(sendExit: false, error: err, cooldownMs: NormalCooldownMs);
                    releaseCapture = true;
                }
                else
                {
                    _phase = UniversalControlPhase.Active;
                    _lastError = null;
                    _lastHeartbeatAckMs = now;
                    _lastHeartbeatSentMs = now;
                    _pendingHeartbeatRequestId = null;
                    _edgeGate.Reset();
                    _returnGate.Arm(now);
                    monitor = _entryMonitor;
                    side = _phoneSide;
                    enterCapture = true;
                }
                snapshot = SnapshotLocked();
            }
            else if (requestId == _pendingHeartbeatRequestId)
            {
                _pendingHeartbeatRequestId = null;
                if (accepted)
                {
                    _lastHeartbeatAckMs = now;
                    return true;
                }
                var err = string.IsNullOrWhiteSpace(error) ? "universal_control_inactive" : error;
                (_, monitor, side, returnY) = ResetSessionLocked(sendExit: false, error: err, cooldownMs: NormalCooldownMs);
                releaseCapture = true;
                snapshot = SnapshotLocked();
            }
            else
            {
                return false;
            }
        }

        if (enterCapture) _onEnterCapture?.Invoke(monitor, side);
        if (releaseCapture) _onReleaseCapture?.Invoke(monitor, side, returnY);
        if (snapshot is not null) _onStateChanged?.Invoke(snapshot);
        return true;
    }

    public void Tick()
    {
        bool shouldExit = false;
        bool releaseCapture = false;
        DisplayMonitorRect monitor = default;
        UniversalControlPhoneSide side = UniversalControlPhoneSide.Right;
        int returnY = 5_000;
        Message.RemoteControl? heartbeat = null;
        UniversalControlState? snapshot = null;

        lock (_lock)
        {
            long now = _nowMs();
            if (_phase == UniversalControlPhase.Activating)
            {
                if (now >= _activationDeadlineMs)
                {
                    (shouldExit, monitor, side, returnY) = ResetSessionLocked(sendExit: false, error: "universal_control_timeout", cooldownMs: NormalCooldownMs);
                    releaseCapture = true;
                    snapshot = SnapshotLocked();
                }
            }
            else if (_phase == UniversalControlPhase.Active)
            {
                if (now - _lastHeartbeatAckMs >= HeartbeatWatchdogMs)
                {
                    (shouldExit, monitor, side, returnY) = ResetSessionLocked(sendExit: true, error: "universal_control_timeout", cooldownMs: NormalCooldownMs);
                    releaseCapture = true;
                    snapshot = SnapshotLocked();
                }
                else if (now - _lastHeartbeatSentMs >= HeartbeatIntervalMs)
                {
                    _lastHeartbeatSentMs = now;
                    var id = _newId();
                    _pendingHeartbeatRequestId = id;
                    heartbeat = new Message.RemoteControl(id, "uc_heartbeat");
                }
            }
        }

        if (releaseCapture)
        {
            _onReleaseCapture?.Invoke(monitor, side, returnY);
            if (shouldExit) SafeSendExit();
        }
        else if (heartbeat is not null)
        {
            _send(heartbeat);
        }
        if (snapshot is not null) _onStateChanged?.Invoke(snapshot);
    }

    public void OnActivePointerDelta(double logicalDeltaX, double logicalDeltaY, bool anyButtonDown)
    {
        Message.RemoteControl? moveMsg = null;
        bool exitReturn = false;
        DisplayMonitorRect monitor = default;
        UniversalControlPhoneSide side = UniversalControlPhoneSide.Right;
        int returnY = 5_000;
        UniversalControlState? snapshot = null;

        lock (_lock)
        {
            if (_phase != UniversalControlPhase.Active) return;
            long now = _nowMs();
            if (_returnGate.Observe(_remotePointer.X, logicalDeltaX, _phoneSide, anyButtonDown, now))
            {
                (exitReturn, monitor, side, returnY) = ResetSessionLocked(sendExit: true, error: null, cooldownMs: NormalCooldownMs);
                snapshot = SnapshotLocked();
            }
            else
            {
                _remotePointer.Move(logicalDeltaX, logicalDeltaY);
                moveMsg = new Message.RemoteControl("", "uc_move", StartX: _remotePointer.X, StartY: _remotePointer.Y);
            }
        }

        if (exitReturn)
        {
            _onReleaseCapture?.Invoke(monitor, side, returnY);
            SafeSendExit();
            if (snapshot is not null) _onStateChanged?.Invoke(snapshot);
            return;
        }
        if (moveMsg is not null) _send(moveMsg);
    }

    public void OnLeftButtonDown()
    {
        lock (_lock)
        {
            if (_phase != UniversalControlPhase.Active) return;
            long now = _nowMs();
            if (now < _suppressClickUntilMs) return;
            _pointerDown = (_remotePointer.X, _remotePointer.Y, now);
        }
    }

    public void OnLeftButtonUp()
    {
        Message.RemoteControl? msg = null;
        lock (_lock)
        {
            if (_phase != UniversalControlPhase.Active) return;
            long now = _nowMs();
            if (now < _suppressClickUntilMs)
            {
                _pointerDown = null;
                return;
            }
            if (_pointerDown is not { } down) return;
            _pointerDown = null;

            int dist = Math.Max(Math.Abs(_remotePointer.X - down.X), Math.Abs(_remotePointer.Y - down.Y));
            if (dist > DragMoveThreshold)
            {
                int duration = (int)Math.Clamp(now - down.DownMs, 80, 2_000);
                msg = new Message.RemoteControl(
                    "",
                    "uc_swipe",
                    StartX: down.X,
                    StartY: down.Y,
                    EndX: _remotePointer.X,
                    EndY: _remotePointer.Y,
                    DurationMs: duration);
            }
            else
            {
                msg = new Message.RemoteControl("", "uc_tap", StartX: _remotePointer.X, StartY: _remotePointer.Y);
            }
        }
        if (msg is not null) _send(msg);
    }

    public void OnRightButtonUp()
    {
        Message.RemoteControl? msg = null;
        lock (_lock)
        {
            if (_phase != UniversalControlPhase.Active) return;
            msg = new Message.RemoteControl("", "uc_long_press", StartX: _remotePointer.X, StartY: _remotePointer.Y);
        }
        _send(msg);
    }

    public void OnWheel(int horizontalDelta, int verticalDelta)
    {
        Message.RemoteControl? msg = null;
        lock (_lock)
        {
            if (_phase != UniversalControlPhase.Active) return;
            _pointerDown = null;
            _suppressClickUntilMs = _nowMs() + ScrollClickSuppressMs;
            int endX = -horizontalDelta * 10;
            int endY = verticalDelta * 10;
            if (endX == 0 && endY == 0) return;
            msg = new Message.RemoteControl("", "uc_scroll", EndX: endX, EndY: endY);
        }
        if (msg is not null) _send(msg);
    }

    public void OnKeyAction(string action, string text = "")
    {
        Message.RemoteControl? msg = null;
        lock (_lock)
        {
            if (_phase != UniversalControlPhase.Active) return;
            msg = new Message.RemoteControl("", action, Text: text);
        }
        _send(msg);
    }

    public void EmergencyExit()
    {
        FinishSession(sendExit: true, error: null, cooldownMs: NormalCooldownMs);
    }

    public void SystemInterrupt(string? reason = null)
    {
        FinishSession(sendExit: true, error: reason, cooldownMs: SystemInterruptCooldownMs, recordErrorOnlyIfLive: true);
    }

    private void FinishSession(bool sendExit, string? error, long cooldownMs, bool recordErrorOnlyIfLive = false)
    {
        bool shouldExit;
        bool wasLive;
        DisplayMonitorRect monitor;
        UniversalControlPhoneSide side;
        int returnY;
        UniversalControlState? snapshot = null;

        lock (_lock)
        {
            wasLive = _phase != UniversalControlPhase.Idle;
            string? effectiveError = recordErrorOnlyIfLive && !wasLive ? null : error;
            (shouldExit, monitor, side, returnY) = ResetSessionLocked(sendExit, effectiveError, cooldownMs);
            if (wasLive || effectiveError is not null) snapshot = SnapshotLocked();
        }

        if (wasLive) _onReleaseCapture?.Invoke(monitor, side, returnY);
        if (shouldExit) SafeSendExit();
        if (snapshot is not null) _onStateChanged?.Invoke(snapshot);
    }

    private (bool ShouldSendExit, DisplayMonitorRect Monitor, UniversalControlPhoneSide Side, int ReturnY)
        ResetSessionLocked(bool sendExit, string? error, long cooldownMs)
    {
        bool wasLive = _phase is UniversalControlPhase.Activating or UniversalControlPhase.Active;
        _phase = UniversalControlPhase.Idle;
        _pendingEnterRequestId = null;
        _pendingHeartbeatRequestId = null;
        _pointerDown = null;
        _suppressClickUntilMs = 0;
        _edgeGate.Reset();
        _returnGate.Reset();
        _activationCooldownUntilMs = _nowMs() + cooldownMs;
        if (error is not null) _lastError = error;
        return (sendExit && wasLive, _entryMonitor, _phoneSide, _remotePointer.Y);
    }

    private void ApplyExitSideEffects(bool shouldExit, DisplayMonitorRect monitor, UniversalControlPhoneSide side, int returnY)
    {
        if (shouldExit)
        {
            _onReleaseCapture?.Invoke(monitor, side, returnY);
            SafeSendExit();
        }
    }

    private void SafeSendExit()
    {
        try
        {
            _send(new Message.RemoteControl("", "uc_exit"));
        }
        catch
        {
        }
    }

    private UniversalControlState SnapshotLocked() =>
        new(_enabled, _phoneSide, _peerConnected, _phase, _lastError, _hookAvailable);
}
