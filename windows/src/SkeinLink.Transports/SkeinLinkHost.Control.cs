using SkeinLink.Core.Control;
using SkeinLink.Core.Protocol;
using SkeinLink.Core.Settings;
using SkeinLink.Platform.Windows.Control;

namespace SkeinLink.Transports;

public sealed partial class SkeinLinkHost
{
    private const int ControlLogMaxBytes = 64 * 1024;

    private readonly object _controlLogLock = new();
    private readonly object _ucSendLock = new();
    private IRemoteControlDispatcher _remoteDispatcher = new WindowsRemoteControlDispatcher();
    private IUniversalControlPlatform _ucPlatform = new WindowsUniversalControlHost();
    private RemoteCommandReplayGuard _remoteReplayGuard = new();
    private UniversalControlSessionCoordinator? _universalControl;
    private CancellationTokenSource? _ucTickCts;
    private readonly SemaphoreSlim _ucSendSignal = new(0);
    private readonly Queue<Message.RemoteControl> _pendingUcCommands = new();
    private CancellationTokenSource? _ucSendCts;
    private Message.RemoteControl? _pendingUcMove;

    public UniversalControlState UniversalControlState =>
        _universalControl?.State ?? new UniversalControlState(
            Settings.UniversalControlEnabled,
            UniversalControlPhoneSideCodec.Parse(Settings.UniversalControlPhoneSide),
            IsConnected,
            UniversalControlPhase.Idle,
            null,
            true);

    public UniversalControlExitShortcut UniversalControlExitShortcut { get; private set; } =
        UniversalControlExitShortcut.Default;

    public event Action? UniversalControlStateChanged;

    private void InitializeControlSubsystem(
        IRemoteControlDispatcher? remoteDispatcher,
        IUniversalControlPlatform? ucPlatform)
    {
        if (remoteDispatcher is not null) _remoteDispatcher = remoteDispatcher;
        if (ucPlatform is not null) _ucPlatform = ucPlatform;

        UniversalControlExitShortcut = UniversalControlExitShortcut.ParseOrDefault(Settings.UniversalControlExitShortcut);
        _ucPlatform.SetExitShortcut(UniversalControlExitShortcut);

        var side = UniversalControlPhoneSideCodec.Parse(Settings.UniversalControlPhoneSide);
        _universalControl = new UniversalControlSessionCoordinator(
            enabled: Settings.UniversalControlEnabled,
            phoneSide: side,
            send: EnqueueUniversalControlSend,
            onEnterCapture: (mon, s) =>
            {
                LogControl($"uc_capture_enter side={s.ToWire()} transport={ActiveTransportId ?? "none"}");
                _ucPlatform.EnterCapture(mon, s);
            },
            onReleaseCapture: (mon, s, y) =>
            {
                LogControl($"uc_capture_release side={s.ToWire()}");
                _ucPlatform.ReleaseCapture(mon, s, y);
            },
            onStateChanged: state =>
            {
                UpdateUniversalControlMonitoring(state);
                UniversalControlStateChanged?.Invoke();
                NotifyStateChanged();
            });

        _ucPlatform.EventReceived += OnUniversalControlPlatformEvent;
        _ucPlatform.HookAvailabilityChanged += (ok, err) =>
        {
            LogControl($"uc_hook available={ok} error={err ?? "none"}");
            _universalControl?.SetHookAvailable(ok, err);
        };
    }

    private void StartControlSubsystem()
    {
        if (_universalControl is null) return;
        _universalControl.PeerConnectionChanged(IsConnected);
        UpdateUniversalControlMonitoring(_universalControl.State);
        StartUcSendLoop();
        StartUcTickLoop();
    }

    private void StopControlSubsystem()
    {
        StopUcTickLoop();
        StopUcSendLoop();
        _universalControl?.PeerConnectionChanged(false);
        _ucPlatform.SetMonitoringActive(false);
        _ucPlatform.ForceReleaseLocalCapture();
        _remoteDispatcher.ReleaseHeldInput();
        lock (_ucSendLock)
        {
            _pendingUcMove = null;
            _pendingUcCommands.Clear();
        }
    }

    private void DisposeControlSubsystem()
    {
        StopControlSubsystem();
        _ucPlatform.Dispose();
    }

    public void ReleaseAllControlInputSync()
    {
        try { _ucPlatform.ForceReleaseLocalCapture(); } catch { }
        try { _remoteDispatcher.ReleaseHeldInput(); } catch { }
    }

    public void SetRemoteControlFromAndroidEnabled(bool enabled)
    {
        if (Settings.RemoteControlFromAndroidEnabled == enabled) return;
        Settings.RemoteControlFromAndroidEnabled = enabled;
        _settingsStore.Save(Settings);
        if (!enabled) _remoteDispatcher.ReleaseHeldInput();
        LogControl($"setting remote_control_from_android={enabled}");
        NotifyStateChanged();
    }

    public void SetUniversalControlEnabled(bool enabled)
    {
        if (Settings.UniversalControlEnabled == enabled && _universalControl?.State.Enabled == enabled) return;
        Settings.UniversalControlEnabled = enabled;
        _settingsStore.Save(Settings);
        LogControl($"setting universal_control={enabled}");
        _universalControl?.SetEnabled(enabled);
        UpdateUniversalControlMonitoring(UniversalControlState);
        NotifyStateChanged();
    }

    public void SetUniversalControlPhoneSide(UniversalControlPhoneSide side)
    {
        var wire = side.ToWire();
        if (string.Equals(Settings.UniversalControlPhoneSide, wire, StringComparison.OrdinalIgnoreCase) &&
            _universalControl?.State.PhoneSide == side) return;
        Settings.UniversalControlPhoneSide = wire;
        _settingsStore.Save(Settings);
        LogControl($"setting universal_control_side={wire}");
        _universalControl?.SetPhoneSide(side);
        NotifyStateChanged();
    }

    public (bool Saved, string? ErrorCode) SetUniversalControlExitShortcut(UniversalControlExitShortcut shortcut)
    {
        var (ok, error) = shortcut.Validate();
        if (!ok) return (false, error);
        UniversalControlExitShortcut = shortcut;
        Settings.UniversalControlExitShortcut = shortcut.ToStorageString();
        _settingsStore.Save(Settings);
        _ucPlatform.SetExitShortcut(shortcut);
        LogControl($"setting universal_control_exit_shortcut={shortcut.ToStorageString()}");
        NotifyStateChanged();
        return (true, null);
    }

    public void ResetUniversalControlExitShortcut()
    {
        _ = SetUniversalControlExitShortcut(UniversalControlExitShortcut.Default);
    }

    public void SetUniversalControlHintText(string hintText)
    {
        _ucPlatform.SetHintText(hintText);
    }

    public void BeginUniversalControlShortcutRecording(
        Action<uint, bool, bool, bool, bool> onCaptured,
        Action onCancelled)
    {
        _universalControl?.SetRecordingShortcut(true);
        _ucPlatform.BeginShortcutRecording(
            (vk, ctrl, alt, shift, win) =>
            {
                _universalControl?.SetRecordingShortcut(false);
                onCaptured(vk, ctrl, alt, shift, win);
            },
            () =>
            {
                _universalControl?.SetRecordingShortcut(false);
                onCancelled();
            });
    }

    public void EndUniversalControlShortcutRecording()
    {
        _universalControl?.SetRecordingShortcut(false);
        _ucPlatform.EndShortcutRecording();
    }

    public void SetMirrorControlActive(bool active)
    {
        _universalControl?.SetMirrorControlActive(active);
    }

    private void OnControlConnectionChanged(bool connected)
    {
        if (!connected)
        {
            _remoteDispatcher.ReleaseHeldInput();
            lock (_ucSendLock) _pendingUcMove = null;
        }
        _universalControl?.PeerConnectionChanged(connected);
        UpdateUniversalControlMonitoring(UniversalControlState);
    }

    private void OnPeerChangedOrUnpaired()
    {
        _remoteReplayGuard.Clear();
        _remoteDispatcher.ReleaseHeldInput();
        lock (_ucSendLock) _pendingUcMove = null;
        _universalControl?.PeerConnectionChanged(false);
        UpdateUniversalControlMonitoring(UniversalControlState);
    }

    private void UpdateUniversalControlMonitoring(UniversalControlState state)
    {
        bool shouldMonitor = IsListening && state.Enabled && state.PeerConnected && state.HookAvailable;
        _ucPlatform.SetMonitoringActive(shouldMonitor);
    }

    private void StartUcTickLoop()
    {
        if (_ucTickCts is not null) return;
        var cts = new CancellationTokenSource();
        _ucTickCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                while (!cts.Token.IsCancellationRequested)
                {
                    await Task.Delay(250, cts.Token).ConfigureAwait(false);
                    _universalControl?.Tick();
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    private void StopUcTickLoop()
    {
        var cts = Interlocked.Exchange(ref _ucTickCts, null);
        if (cts is null) return;
        cts.Cancel();
        cts.Dispose();
    }

    private void OnUniversalControlPlatformEvent(UcPlatformEvent evt)
    {
        var uc = _universalControl;
        if (uc is null) return;

        switch (evt.Kind)
        {
            case UcPlatformEventKind.EdgeMove:
                uc.ObserveEdgeMove(evt.X, evt.Y, evt.DeltaX, _ucPlatform.GetMonitors(), evt.AnyButtonDown);
                break;
            case UcPlatformEventKind.ActivePointerDelta:
                uc.OnActivePointerDelta(evt.DeltaX, evt.DeltaY, evt.AnyButtonDown);
                break;
            case UcPlatformEventKind.LeftDown:
                uc.OnLeftButtonDown();
                break;
            case UcPlatformEventKind.LeftUp:
                uc.OnLeftButtonUp();
                break;
            case UcPlatformEventKind.RightUp:
                uc.OnRightButtonUp();
                break;
            case UcPlatformEventKind.Wheel:
                uc.OnWheel(evt.X, evt.Y);
                break;
            case UcPlatformEventKind.KeyAction:
                uc.OnKeyAction(evt.Action, evt.Text);
                break;
            case UcPlatformEventKind.EmergencyExit:
                LogControl("uc_emergency_exit");
                uc.EmergencyExit();
                break;
            case UcPlatformEventKind.SystemInterrupt:
                LogControl($"uc_system_interrupt reason={(string.IsNullOrEmpty(evt.Action) ? "cooldown" : evt.Action)}");
                uc.SystemInterrupt(string.IsNullOrEmpty(evt.Action) ? null : evt.Action);
                break;
        }
    }

    private void HandleIncomingRemoteControl(Message.RemoteControl rc, string sourceTransportId)
    {
        if (!IsPaired || !IsConnected)
        {
            return;
        }

        if (!rc.Action.StartsWith("mac_", StringComparison.Ordinal))
        {
            if (rc.Action.StartsWith("uc_", StringComparison.Ordinal))
            {
                if (rc.RequestId.Length > 0)
                    _ = ReplyRemoteControlResultAsync(new Message.RemoteControlResult(rc.RequestId, false, "unsupported_direction"), sourceTransportId);
                return;
            }
            if (sourceTransportId != TransportPriorityDefaults.Ble && HasBulkConnection)
                MirrorCommand?.Invoke(rc);
            return;
        }

        _ = Task.Run(async () =>
        {
            RemoteControlResult result;
            if (!Settings.RemoteControlFromAndroidEnabled)
            {
                result = new RemoteControlResult(false, "remote_control_disabled");
            }
            else if (UniversalControlState.Phase == UniversalControlPhase.Active)
            {
                result = new RemoteControlResult(false, "universal_control_active");
            }
            else
            {
                result = _remoteReplayGuard.ExecuteOnce(rc.RequestId, () => _remoteDispatcher.Dispatch(rc));
            }

            if (rc.Action is not ("mac_pointer_move" or "mac_scroll"))
            {
                LogControl($"in transport={sourceTransportId} action={rc.Action} id={ShortId(rc.RequestId)} ok={result.Accepted} err={result.Error ?? "none"}");
            }

            if (rc.RequestId.Length > 0)
            {
                await ReplyRemoteControlResultAsync(
                    new Message.RemoteControlResult(rc.RequestId, result.Accepted, result.Error),
                    sourceTransportId).ConfigureAwait(false);
            }
        });
    }

    private void HandleIncomingRemoteControlResult(Message.RemoteControlResult res, string sourceTransportId)
    {
        if (_universalControl?.ApplyRemoteControlResult(res.RequestId, res.Accepted, res.Error) == true)
        {
            LogControl($"uc_ack transport={sourceTransportId} id={ShortId(res.RequestId)} ok={res.Accepted} err={res.Error ?? "none"}");
            return;
        }
        if (sourceTransportId != TransportPriorityDefaults.Ble && HasBulkConnection)
        {
            MirrorCommand?.Invoke(res);
        }
    }

    private async Task ReplyRemoteControlResultAsync(Message.RemoteControlResult result, string sourceTransportId)
    {
        var router = _router;
        if (router is null) return;
        try
        {
            await router.SendOnAsync(sourceTransportId, result).ConfigureAwait(false);
        }
        catch
        {
            try
            {
                await router.SendLightAsync(result).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    private void EnqueueUniversalControlSend(Message.RemoteControl message)
    {
        lock (_ucSendLock)
        {
            if (message.Action == "uc_move")
            {
                _pendingUcMove = message;
            }
            else if (message.Action == "uc_exit")
            {
                _pendingUcMove = null;
                _pendingUcCommands.Enqueue(message);
            }
            else
            {
                _pendingUcCommands.Enqueue(message);
            }
        }

        if (message.Action is "uc_enter" or "uc_exit")
        {
            LogControl($"out transport={ActiveTransportId ?? "none"} action={message.Action} id={ShortId(message.RequestId)} x={message.StartX} y={message.StartY}");
        }
        else if (message.Action is "uc_tap" or "uc_long_press" or "uc_swipe" or "uc_text"
            or "uc_delete_backward" or "uc_delete_forward" or "uc_enter_key" or "uc_back"
            or "uc_select_all" or "uc_copy" or "uc_cut" or "uc_paste")
        {
            LogControl($"uc_evt transport={ActiveTransportId ?? "none"} action={message.Action}");
        }

        _ucSendSignal.Release();
    }

    private void StartUcSendLoop()
    {
        if (_ucSendCts is not null) return;
        var cts = new CancellationTokenSource();
        _ucSendCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                while (!cts.Token.IsCancellationRequested)
                {
                    await _ucSendSignal.WaitAsync(cts.Token).ConfigureAwait(false);
                    while (!cts.Token.IsCancellationRequested)
                    {
                        Message.RemoteControl? nextMove = null;
                        Message.RemoteControl? nextCmd = null;
                        lock (_ucSendLock)
                        {
                            if (_pendingUcCommands.Count > 0)
                            {
                                var peek = _pendingUcCommands.Peek();
                                if (_pendingUcMove is not null && peek.Action is "uc_tap" or "uc_long_press" or "uc_swipe" or "uc_scroll")
                                {
                                    nextMove = _pendingUcMove;
                                    _pendingUcMove = null;
                                }
                                else
                                {
                                    nextCmd = _pendingUcCommands.Dequeue();
                                }
                            }
                            else if (_pendingUcMove is not null)
                            {
                                nextMove = _pendingUcMove;
                                _pendingUcMove = null;
                            }
                        }

                        var toSend = nextMove ?? nextCmd;
                        if (toSend is null) break;
                        await SendUniversalMessageAsync(toSend).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    private void StopUcSendLoop()
    {
        var cts = Interlocked.Exchange(ref _ucSendCts, null);
        if (cts is null) return;
        cts.Cancel();
        cts.Dispose();
    }

    private async Task SendUniversalMessageAsync(Message.RemoteControl message)
    {
        var router = _router;
        if (router is null || ActiveTransportId is null)
        {
            if (message.Action == "uc_enter")
                _universalControl?.PeerConnectionChanged(false);
            return;
        }
        try
        {
            await router.SendLightAsync(message).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (message.Action is "uc_enter" or "uc_heartbeat")
                LogControl($"out_fail transport={ActiveTransportId ?? "none"} action={message.Action} err={ex.GetType().Name}");
        }
    }

    private static string ShortId(string id) => id.Length <= 8 ? id : id[..8];

    private void LogControl(string line)
    {
        try
        {
            lock (_controlLogLock)
            {
                var path = Path.Combine(_dataDirectory, "control.log");
                if (File.Exists(path) && new FileInfo(path).Length > ControlLogMaxBytes)
                {
                    var backup = path + ".old";
                    File.Move(path, backup, overwrite: true);
                }
                File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} {line}{Environment.NewLine}");
            }
        }
        catch
        {
        }
    }
}
