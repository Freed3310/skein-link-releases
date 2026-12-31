using SkeinLink.Core.Control;
using SkeinLink.Core.Protocol;
using SkeinLink.Core.Routing;
using Xunit;

namespace SkeinLink.Core.Tests;

public sealed class Stage4BControlTests
{
    [Fact]
    public void ReplayGuardCachesWithinTtlExpiresAfterAndEvictsOldest()
    {
        var now = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        var guard = new RemoteCommandReplayGuard(ttl: TimeSpan.FromSeconds(300), limit: 3, utcNow: () => now);
        int runs = 0;

        var first = guard.ExecuteOnce("req-1", () => { runs++; return RemoteControlResult.AcceptedOk; });
        var dup = guard.ExecuteOnce("req-1", () => { runs++; return new RemoteControlResult(false, "should_not_run"); });
        Assert.True(first.Accepted);
        Assert.Equal(first, dup);
        Assert.Equal(1, runs);

        var errRes = guard.ExecuteOnce("req-2", () => { runs++; return new RemoteControlResult(false, "unsupported_key"); });
        var errDup = guard.ExecuteOnce("req-2", () => { runs++; return RemoteControlResult.AcceptedOk; });
        Assert.Equal(errRes, errDup);
        Assert.Equal(2, runs);

        now = now.AddSeconds(1);
        guard.ExecuteOnce("req-3", () => { runs++; return RemoteControlResult.AcceptedOk; });
        now = now.AddSeconds(1);
        guard.ExecuteOnce("req-4", () => { runs++; return RemoteControlResult.AcceptedOk; });
        Assert.Equal(3, guard.Count);
        guard.ExecuteOnce("req-1", () => { runs++; return RemoteControlResult.AcceptedOk; });
        Assert.Equal(5, runs);

        guard.ExecuteOnce("", () => { runs++; return RemoteControlResult.AcceptedOk; });
        guard.ExecuteOnce("", () => { runs++; return RemoteControlResult.AcceptedOk; });
        Assert.Equal(7, runs);

        now = now.AddSeconds(301);
        guard.ExecuteOnce("req-4", () => { runs++; return RemoteControlResult.AcceptedOk; });
        Assert.Equal(8, runs);

        guard.Clear();
        Assert.Equal(0, guard.Count);
    }

    [Fact]
    public async Task ReplayGuardDeduplicatesConcurrentDeliveryAcrossRoutes()
    {
        var guard = new RemoteCommandReplayGuard();
        int runs = 0;
        var started = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);

        var t1 = Task.Run(() => guard.ExecuteOnce("same-id", () =>
        {
            Interlocked.Increment(ref runs);
            started.Set();
            release.Wait();
            return new RemoteControlResult(true, null);
        }));

        Assert.True(started.Wait(TimeSpan.FromSeconds(2)));
        var t2 = Task.Run(() => guard.ExecuteOnce("same-id", () =>
        {
            Interlocked.Increment(ref runs);
            return new RemoteControlResult(false, "duplicate");
        }));

        await Task.Delay(50);
        release.Set();
        var results = await Task.WhenAll(t1, t2);

        Assert.Equal(1, runs);
        Assert.True(results[0].Accepted);
        Assert.True(results[1].Accepted);
    }

    [Fact]
    public void BleRoutingAllowsLightRemoteAndUcButBlocksMirrorGestures()
    {
        Assert.True(TransportRoutingPolicy.IsAllowedOverBle(new Message.RemoteControl("1", "mac_probe")));
        Assert.True(TransportRoutingPolicy.IsAllowedOverBle(new Message.RemoteControl("", "mac_pointer_move")));
        Assert.True(TransportRoutingPolicy.IsAllowedOverBle(new Message.RemoteControl("2", "uc_enter")));
        Assert.True(TransportRoutingPolicy.IsAllowedOverBle(new Message.RemoteControl("", "uc_move")));
        Assert.True(TransportRoutingPolicy.IsAllowedOverBle(new Message.RemoteControlResult("1", true)));

        Assert.False(TransportRoutingPolicy.IsAllowedOverBle(new Message.RemoteControl("3", "tap")));
        Assert.False(TransportRoutingPolicy.IsAllowedOverBle(new Message.RemoteControl("4", "swipe")));
        Assert.False(TransportRoutingPolicy.IsAllowedOverBle(new Message.RemoteControl("5", "probe")));
        Assert.False(TransportRoutingPolicy.IsAllowedOverBle(new Message.RemoteControl("6", "show_unlock")));
        Assert.False(TransportRoutingPolicy.IsAllowedOverBle(new Message.RemoteControl("7", "secure_text")));
    }

    [Fact]
    public void MonitorGeometryHandlesNegativeCoordsDifferentDpiAndOffsetSeams()
    {
        var leftNeg = new DisplayMonitorRect(-1920, -200, 0, 880, DpiX: 96, DpiY: 96);
        var mainHiDpi = new DisplayMonitorRect(0, 0, 2560, 1440, DpiX: 192, DpiY: 192);
        var monitors = new[] { leftNeg, mainHiDpi };

        Assert.Equal(leftNeg, UniversalControlMonitorGeometry.FindContainingMonitor(monitors, -500, 100));
        Assert.False(UniversalControlMonitorGeometry.IsExternalEdge(monitors, mainHiDpi, 400, UniversalControlPhoneSide.Left));
        Assert.True(UniversalControlMonitorGeometry.IsExternalEdge(monitors, mainHiDpi, 1200, UniversalControlPhoneSide.Left));
        Assert.True(UniversalControlMonitorGeometry.IsExternalEdge(monitors, mainHiDpi, 500, UniversalControlPhoneSide.Right));
        Assert.True(UniversalControlMonitorGeometry.IsExternalEdge(monitors, leftNeg, 500, UniversalControlPhoneSide.Left));

        int ny = UniversalControlMonitorGeometry.NormalizeYToAndroid(mainHiDpi, 720);
        Assert.InRange(ny, 4990, 5010);
        int back = UniversalControlMonitorGeometry.DenormalizeYFromAndroid(mainHiDpi, ny);
        Assert.InRange(back, 718, 722);

        var (rx, _) = UniversalControlMonitorGeometry.ComputeReturnPosition(mainHiDpi, UniversalControlPhoneSide.Right, ny);
        Assert.Equal(2559 - 8, rx);
    }

    [Fact]
    public void EdgeGateEnforcesThresholdGapButtonsAndExternalEdge()
    {
        var mon = new DisplayMonitorRect(0, 0, 1920, 1080, DpiX: 192, DpiY: 192);
        var gate = new UniversalControlEdgeGate(thresholdDip: 24, edgeToleranceDip: 1.5, maxIdleGapMs: 400);

        Assert.False(gate.Observe(1919, 500, 12, mon, true, UniversalControlPhoneSide.Right, false, 100));
        Assert.False(gate.Observe(1919, 500, 12, mon, true, UniversalControlPhoneSide.Right, false, 600));
        Assert.False(gate.Observe(1919, 500, 20, mon, true, UniversalControlPhoneSide.Right, true, 650));
        Assert.False(gate.Observe(1919, 500, 20, mon, false, UniversalControlPhoneSide.Right, false, 700));
        Assert.False(gate.Observe(1919, 500, 14, mon, true, UniversalControlPhoneSide.Right, false, 750));
        Assert.True(gate.Observe(1919, 500, 14, mon, true, UniversalControlPhoneSide.Right, false, 800));
    }

    [Fact]
    public void UniversalControlStateMachineCoversLifecycleErrorsTimeoutsAndRecovery()
    {
        long now = 10_000;
        int seq = 0;
        var sent = new List<Message.RemoteControl>();
        int enters = 0;
        int releases = 0;

        var uc = new UniversalControlSessionCoordinator(
            enabled: true,
            phoneSide: UniversalControlPhoneSide.Right,
            send: sent.Add,
            nowMs: () => now,
            newId: () => $"id-{++seq}",
            onEnterCapture: (_, _) => enters++,
            onReleaseCapture: (_, _, _) => releases++);

        var mon = new DisplayMonitorRect(0, 0, 1920, 1080, 96, 96);
        uc.PeerConnectionChanged(true);

        uc.ObserveEdgeMove(1919, 540, 30, [mon], false);
        Assert.Equal(UniversalControlPhase.Activating, uc.State.Phase);
        Assert.False(uc.IsCapturingInput);
        Assert.Equal("uc_enter", sent[^1].Action);
        string enterId = sent[^1].RequestId;

        Assert.False(uc.ApplyRemoteControlResult("stale-id", true, null));
        Assert.Equal(UniversalControlPhase.Activating, uc.State.Phase);

        Assert.True(uc.ApplyRemoteControlResult(enterId, true, null));
        Assert.Equal(UniversalControlPhase.Active, uc.State.Phase);
        Assert.True(uc.IsCapturingInput);
        Assert.Equal(1, enters);

        uc.OnActivePointerDelta(5, 0, false);
        Assert.Equal("uc_move", sent[^1].Action);
        uc.OnLeftButtonDown();
        now += 100;
        uc.OnLeftButtonUp();
        Assert.Equal("uc_tap", sent[^1].Action);

        uc.OnLeftButtonDown();
        uc.OnActivePointerDelta(10, 5, true);
        now += 200;
        uc.OnLeftButtonUp();
        Assert.Equal("uc_swipe", sent[^1].Action);

        uc.OnWheel(0, 120);
        Assert.Equal("uc_scroll", sent[^1].Action);
        Assert.Equal(1200, sent[^1].EndY);
        uc.OnLeftButtonDown();
        uc.OnLeftButtonUp();
        Assert.Equal("uc_scroll", sent[^1].Action);

        now += 2_000;
        uc.Tick();
        Assert.Equal("uc_heartbeat", sent[^1].Action);
        string hbId = sent[^1].RequestId;
        Assert.True(uc.ApplyRemoteControlResult(hbId, true, null));

        now += 2_000;
        uc.Tick();
        Assert.True(uc.ApplyRemoteControlResult(sent[^1].RequestId, false, "android_locked"));
        Assert.Equal(UniversalControlPhase.Idle, uc.State.Phase);
        Assert.Equal("android_locked", uc.State.LastError);
        Assert.Equal(1, releases);

        uc.ObserveEdgeMove(1919, 540, 30, [mon], false);
        Assert.Equal(UniversalControlPhase.Idle, uc.State.Phase);

        now += 1_500;
        uc.ObserveEdgeMove(1919, 540, 30, [mon], false);
        Assert.Equal(UniversalControlPhase.Activating, uc.State.Phase);
        uc.ApplyRemoteControlResult(sent[^1].RequestId, true, null);
        Assert.Equal(UniversalControlPhase.Active, uc.State.Phase);
        uc.SetMirrorControlActive(true);
        Assert.Equal(UniversalControlPhase.Idle, uc.State.Phase);
        Assert.Equal("uc_exit", sent[^1].Action);
    }

    [Fact]
    public void EmergencyExitAndTimeoutReleaseCaptureWithoutWaitingForPeer()
    {
        long now = 0;
        int seq = 0;
        var sent = new List<Message.RemoteControl>();
        int releases = 0;

        var uc = new UniversalControlSessionCoordinator(
            enabled: true,
            phoneSide: UniversalControlPhoneSide.Left,
            send: sent.Add,
            nowMs: () => now,
            newId: () => $"id-{++seq}",
            onReleaseCapture: (_, _, _) => releases++);

        var mon = new DisplayMonitorRect(0, 0, 1920, 1080, 96, 96);
        uc.PeerConnectionChanged(true);

        uc.ObserveEdgeMove(0, 300, -30, [mon], false);
        Assert.Equal(UniversalControlPhase.Activating, uc.State.Phase);
        now += 3_100;
        uc.Tick();
        Assert.Equal(UniversalControlPhase.Idle, uc.State.Phase);
        Assert.Equal("universal_control_timeout", uc.State.LastError);

        now += 2_000;
        uc.ObserveEdgeMove(0, 300, -30, [mon], false);
        uc.ApplyRemoteControlResult(sent[^1].RequestId, true, null);
        Assert.True(uc.IsCapturingInput);
        uc.EmergencyExit();
        Assert.False(uc.IsCapturingInput);
        Assert.Equal("uc_exit", sent[^1].Action);
        Assert.Equal(2, releases);
    }

    [Fact]
    public void ReEnableResetsHookAvailabilityAndSystemInterruptHandlesIdleAndActivating()
    {
        long now = 1_000;
        int seq = 0;
        var sent = new List<Message.RemoteControl>();
        var uc = new UniversalControlSessionCoordinator(
            enabled: true,
            phoneSide: UniversalControlPhoneSide.Right,
            send: sent.Add,
            nowMs: () => now,
            newId: () => $"id-{++seq}");

        var mon = new DisplayMonitorRect(0, 0, 1920, 1080, 96, 96);
        uc.PeerConnectionChanged(true);

        uc.SetHookAvailable(false, "hook_unavailable");
        Assert.False(uc.State.HookAvailable);
        Assert.Equal("hook_unavailable", uc.State.LastError);
        uc.SetEnabled(false);
        uc.SetEnabled(true);
        Assert.True(uc.State.HookAvailable);
        Assert.Null(uc.State.LastError);

        uc.SystemInterrupt(null);
        Assert.Null(uc.State.LastError);
        uc.ObserveEdgeMove(1919, 540, 30, [mon], false);
        Assert.Equal(UniversalControlPhase.Idle, uc.State.Phase);

        now += 2_000;
        uc.ObserveEdgeMove(1919, 540, 30, [mon], false);
        Assert.Equal(UniversalControlPhase.Activating, uc.State.Phase);
        uc.SystemInterrupt("system_lock");
        Assert.Equal(UniversalControlPhase.Idle, uc.State.Phase);
        Assert.Equal("system_lock", uc.State.LastError);
    }

    [Fact]
    public void ReturnGatePreventsImmediateExitAndRequiresIntentionalPush()
    {
        var gate = new UniversalControlReturnGate(thresholdDip: 90, maxIdleGapMs: 350, awayFromEdgeDistance: 800, entryGraceMs: 800);
        gate.Arm(nowMs: 1_000);

        Assert.False(gate.Observe(0, -120, UniversalControlPhoneSide.Right, false, 1_100));

        Assert.False(gate.Observe(1_200, 10, UniversalControlPhoneSide.Right, false, 1_150));

        Assert.False(gate.Observe(0, -50, UniversalControlPhoneSide.Right, false, 1_200));

        Assert.True(gate.Observe(0, -45, UniversalControlPhoneSide.Right, false, 1_250));
    }

    [Fact]
    public void RemotePointerAccelerationIncreasesStepForLargerDeltas()
    {
        var slow = new UniversalControlRemotePointer(UniversalControlPhoneSide.Right, 5_000);
        slow.Move(1, 0);
        int slowStep = slow.X;

        var fast = new UniversalControlRemotePointer(UniversalControlPhoneSide.Right, 5_000);
        fast.Move(10, 0);
        int fastStep = fast.X;

        Assert.True(slowStep >= 25);
        Assert.True(fastStep > slowStep * 10);
    }

    [Fact]
    public void ExitShortcutRoundTripsValidatesAndMatchesExactFlags()
    {
        var def = UniversalControlExitShortcut.Default;
        Assert.Equal("Ctrl+Alt+Esc", def.DisplayName);
        Assert.True(UniversalControlExitShortcut.TryParse(def.ToStorageString(), out var parsed));
        Assert.Equal(def, parsed);
        Assert.True(def.Matches(0x1B, ctrl: true, alt: true, shift: false, win: false));
        Assert.False(def.Matches(0x1B, ctrl: true, alt: true, shift: true, win: false));

        var custom = new UniversalControlExitShortcut(0x51, Ctrl: true, Alt: false, Shift: true, Win: false);
        Assert.Equal("Ctrl+Shift+Q", custom.DisplayName);
        Assert.True(custom.Validate().IsValid);
        Assert.Equal(custom, UniversalControlExitShortcut.ParseOrDefault(custom.ToStorageString()));

        Assert.Equal("shortcut_needs_modifier", new UniversalControlExitShortcut(0x51, false, false, true, false).Validate().ErrorCode);
        Assert.Equal("shortcut_reserved_system", new UniversalControlExitShortcut(0x2E, true, true, false, false).Validate().ErrorCode);
        Assert.Equal("shortcut_reserved_system", new UniversalControlExitShortcut(0x4C, false, false, false, true).Validate().ErrorCode);
        Assert.Equal("shortcut_conflicts_uc", new UniversalControlExitShortcut(0x43, true, false, false, false).Validate().ErrorCode);
        Assert.Equal("shortcut_conflicts_uc", new UniversalControlExitShortcut(0x20, false, false, false, true).Validate().ErrorCode);
        Assert.Equal("shortcut_unsupported_key", new UniversalControlExitShortcut(0xFF, true, true, false, false).Validate().ErrorCode);
    }

    [Fact]
    public void RecordingShortcutBlocksEdgeActivation()
    {
        var sent = new List<Message.RemoteControl>();
        var uc = new UniversalControlSessionCoordinator(
            enabled: true,
            phoneSide: UniversalControlPhoneSide.Right,
            send: sent.Add);
        uc.PeerConnectionChanged(true);
        uc.SetRecordingShortcut(true);

        var mon = new DisplayMonitorRect(0, 0, 1920, 1080, 96, 96);
        uc.ObserveEdgeMove(1919, 540, 40, [mon], false);
        Assert.Equal(UniversalControlPhase.Idle, uc.State.Phase);
        Assert.Empty(sent);

        uc.SetRecordingShortcut(false);
        uc.ObserveEdgeMove(1919, 540, 40, [mon], false);
        Assert.Equal(UniversalControlPhase.Activating, uc.State.Phase);
    }
}
