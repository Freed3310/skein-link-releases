using SkeinLink.Transports.Ble;
using Xunit;

namespace SkeinLink.Integration.Tests;

public sealed class BleProximityTests
{
    [Fact]
    public void PeerSwitchCancelsCountdownOnlyForDepartingSession()
    {
        var t = DateTimeOffset.UtcNow;
        var options = new ProximityOptions(0, 0, 15, true, -63, true);
        int locks = 0;
        bool Lock() { locks++; return true; }
        var gate = new BleProximityGate(true, t);
        gate.OnSignalLost(t, options);
        gate.OnPeerSwitch();
        gate.Observe(t.AddSeconds(1), -50, options, Lock);
        gate.Observe(t.AddSeconds(2), -50, options, Lock);
        Assert.False(gate.Read(t.AddSeconds(2)).UnlockZone);
        gate.OnSignalLost(t.AddSeconds(3), options);
        gate.Tick(t.AddMinutes(1), options, Lock, false);
        Assert.Equal(0, locks);
        Assert.Equal(ProximityPhase.Waiting, gate.Read(t.AddMinutes(1)).Phase);

        var next = new BleProximityGate(true, t);
        next.OnSignalLost(t, options);
        next.Tick(t.AddSeconds(15), options, Lock, false);
        Assert.Equal(1, locks);
    }

    [Theory]
    [InlineData(15)]
    [InlineData(30)]
    [InlineData(60)]
    public void AutomaticLockAfterRadioLossRequiresTwoNewNearSamples(int delay)
    {
        var t = DateTimeOffset.UtcNow;
        var options = new ProximityOptions(0, 0, delay, true, -63, true);
        var gate = new BleProximityGate(true, t);
        int locks = 0;
        bool Lock() { locks++; return true; }
        gate.OnSignalLost(t, options);
        t = t.AddSeconds(delay);
        gate.Tick(t, options, Lock, false);
        Assert.Equal(1, locks);
        Assert.False(gate.MeasuredDeparture(t));
        gate.RequireFreshReturn(t);
        gate.Observe(t.AddMilliseconds(-1), -60, options, Lock);
        gate.Observe(t.AddSeconds(1), -60, options, Lock);
        Assert.False(gate.Read(t.AddSeconds(1)).UnlockZone);
        gate.Observe(t.AddSeconds(2), -60, options, Lock);
        Assert.True(gate.Read(t.AddSeconds(2)).UnlockZone);
        gate.RequireFreshReturn(t.AddSeconds(3));
        Assert.False(gate.Read(t.AddSeconds(3)).UnlockZone);
    }

    [Fact]
    public void UnlockOnlyUsesCalibrationAndDoesNotLockOrCountRadioLoss()
    {
        var t = DateTimeOffset.UtcNow;
        var options = new ProximityOptions(1, 0, 15, false, -63, true);
        Assert.True(options.Watching);
        Assert.False(new ProximityOptions().Watching);
        Assert.Equal(-79, options.Far);
        Assert.Equal(-66, options.Near);
        var gate = new BleProximityGate(true, t);
        bool Lock() => throw new InvalidOperationException();
        gate.OnSignalLost(t, options);
        gate.Tick(t.AddSeconds(20), options, Lock, true);
        Assert.False(gate.MeasuredDeparture(t));
        for (int i = 21; i <= 24; i++) gate.Observe(t.AddSeconds(i), -80, options, Lock);
        gate.Observe(t.AddSeconds(34), -80, options, Lock);
        Assert.False(gate.MeasuredDeparture(t));
        for (int i = 35; i <= 38; i++) gate.Observe(t.AddSeconds(i), -80, options, Lock);
        Assert.True(gate.MeasuredDeparture(t));
        Assert.False(gate.MeasuredDeparture(t.AddSeconds(39)));
        gate.Observe(t.AddSeconds(39), -70, options, Lock);
        gate.Observe(t.AddSeconds(40), -65, options, Lock);
        Assert.False(gate.Read(t.AddSeconds(40)).UnlockZone);
        gate.Observe(t.AddSeconds(41), -65, options, Lock);
        Assert.True(gate.Read(t.AddSeconds(41)).UnlockZone);
    }

    [Fact]
    public void SessionTagMatchesAndroidAndChangesOnReconnect()
    {
        var hash = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        var first = new BleProximitySignal(hash);
        Assert.Equal(Guid.Parse("f15e44b9-5c06-6786-f22d-658513e97eea"), first.Tag);
        hash[0]++;
        var next = new BleProximitySignal(hash);
        Assert.NotEqual(first.Tag, next.Tag);
        Assert.Null(next.Read(DateTimeOffset.UtcNow));
    }

    [Fact]
    public void FreshPacketsOnlyAndDuplicatesCannotExtendLife()
    {
        var signal = new BleProximitySignal(new byte[32]);
        var now = DateTimeOffset.UtcNow;
        Assert.False(signal.Observe(now, 127, now));
        Assert.False(signal.Observe(now.AddSeconds(-6), -44, now));
        Assert.False(signal.Observe(now.AddSeconds(1), -44, now));
        Assert.True(signal.Observe(now, -40, now));
        Assert.False(signal.Observe(now.AddSeconds(-1), -70, now));
        Assert.False(signal.Observe(now, -70, now.AddSeconds(2)));
        Assert.Equal(-40, signal.Read(now.AddSeconds(4)));
        Assert.Null(signal.Read(now.AddSeconds(6)));
        Assert.True(signal.Observe(now.AddSeconds(7), -80, now.AddSeconds(7)));
        Assert.Equal(-80, signal.Read(now.AddSeconds(7)));
        signal.Clear();
        Assert.Null(signal.Read(now.AddSeconds(7)));
    }
}

public sealed class ProximityGateTests
{
    private readonly BleProximityGate _gate = new();
    private DateTimeOffset _time = DateTimeOffset.UnixEpoch;
    private int _calls;
    private void Feed(int dbm, int count, bool enabled = true, bool success = true)
    {
        for (int i = 0; i < count; i++)
            _gate.Observe(_time = _time.AddSeconds(1), dbm, new(1, 1, 15, enabled), () => { _calls++; return success; });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyOneRequestAfterConfirmedDeparture(bool enabled)
    {
        Feed(-80, 30, enabled);
        Assert.Equal(0, _calls);
        Feed(-60, 2, enabled);
        Feed(-65, 5, enabled);
        Assert.Equal(new ProximityStatus(ProximityPhase.Countdown, 15), _gate.Read(_time));
        Feed(-70, 14, enabled);
        Assert.Equal(0, _calls);
        Feed(-70, 10, enabled);
        Assert.Equal(enabled ? 1 : 0, _calls);
        Assert.Equal(ProximityPhase.Away, _gate.Read(_time).Phase);
        Feed(-55, 2, enabled);
        Assert.Equal(ProximityPhase.Nearby, _gate.Read(_time).Phase);
    }

    [Fact]
    public void GapsReplaysAndSpikesCannotLock()
    {
        Feed(-50, 2);
        Feed(-80, 4);
        for (int i = 0; i < 10; i++) _gate.Observe(_time, -80, new(1,1,15,true), () => throw new Exception());
        Assert.Equal(ProximityPhase.Checking, _gate.Read(_time).Phase);
        Feed(-62, 1);
        Feed(-80, 4);
        Assert.Equal(ProximityPhase.Checking, _gate.Read(_time).Phase);
        Feed(-54, 2);
        Assert.Equal(ProximityPhase.Nearby, _gate.Read(_time).Phase);
        Assert.Equal(0, _calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SparseFarReportsCompleteViaWallClockTick(bool enabled)
    {
        Feed(-51, 2, enabled);
        var start = _time;
        var opt = new ProximityOptions(1, 1, 15, enabled);
        foreach (var seconds in new[] { 5, 6, 18, 26, 29, 36, 38 })
            _gate.Observe(start.AddSeconds(seconds), -74, opt, () => throw new Exception());
        Assert.Equal(ProximityPhase.Countdown, _gate.Read(start.AddSeconds(38)).Phase);
        Assert.Equal(ProximityPhase.Countdown, _gate.Read(start.AddSeconds(43)).Phase);
        _gate.Tick(start.AddSeconds(45), opt, () => { _calls++; return true; }, watching: true);
        Assert.Equal(enabled ? 1 : 0, _calls);
        Assert.Equal(ProximityPhase.Away, _gate.Read(start.AddSeconds(45)).Phase);
    }

    [Fact]
    public void ActivePhaseDoesNotFlashWaitingDuringShortGap()
    {
        Feed(-51, 2);
        Assert.Equal(ProximityPhase.Nearby, _gate.Read(_time.AddSeconds(4)).Phase);
        Assert.Equal(ProximityPhase.Nearby, _gate.Read(_time.AddSeconds(8)).Phase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SignalLossInAnotherRoomStartsAndCompletesCountdown(bool enabled)
    {
        var gate = new BleProximityGate(armed: true, armedAt: _time);
        var opt = new ProximityOptions(1, 1, 15, enabled);
        gate.Tick(_time.AddSeconds(9), opt, () => { _calls++; return true; }, watching: true);
        Assert.Equal(ProximityPhase.Nearby, gate.Read(_time.AddSeconds(9)).Phase);

        gate.Tick(_time.AddSeconds(10), opt, () => { _calls++; return true; }, watching: true);
        Assert.Equal(new ProximityStatus(ProximityPhase.Countdown, 15), gate.Read(_time.AddSeconds(10)));
        Assert.Equal(0, _calls);

        gate.Tick(_time.AddSeconds(24), opt, () => { _calls++; return true; }, watching: true);
        Assert.Equal(0, _calls);

        gate.Tick(_time.AddSeconds(25), opt, () => { _calls++; return true; }, watching: true);
        Assert.Equal(enabled ? 1 : 0, _calls);
        Assert.Equal(ProximityPhase.Away, gate.Read(_time.AddSeconds(25)).Phase);
    }

    [Fact]
    public void ReturningDuringSignalLossCountdownCancelsLock()
    {
        var gate = new BleProximityGate(armed: true, armedAt: _time);
        var opt = new ProximityOptions(1, 1, 15, true);
        gate.Tick(_time.AddSeconds(10), opt, () => { _calls++; return true; }, watching: true);
        Assert.Equal(ProximityPhase.Countdown, gate.Read(_time.AddSeconds(10)).Phase);

        gate.Observe(_time.AddSeconds(14), -58, opt, () => { _calls++; return true; });
        Assert.Equal(ProximityPhase.Nearby, gate.Read(_time.AddSeconds(14)).Phase);
        gate.Tick(_time.AddSeconds(20), opt, () => { _calls++; return true; }, watching: true);
        Assert.Equal(0, _calls);
    }

    [Fact]
    public void UnexpectedBleDisconnectStartsAndCompletesCountdown()
    {
        var gate = new BleProximityGate(armed: true, armedAt: _time);
        var opt = new ProximityOptions(1, 1, 15, true);
        gate.OnSignalLost(_time.AddSeconds(2), opt);
        Assert.Equal(new ProximityStatus(ProximityPhase.Countdown, 15), gate.Read(_time.AddSeconds(2)));
        gate.Tick(_time.AddSeconds(17), opt, () => { _calls++; return true; }, watching: false);
        Assert.Equal(1, _calls);
        Assert.Equal(ProximityPhase.Away, gate.Read(_time.AddSeconds(17)).Phase);
    }

    [Fact]
    public void UnarmedGateNeverLocksOnSilence()
    {
        var gate = new BleProximityGate(armed: false);
        var opt = new ProximityOptions(1, 1, 15, true);
        for (int s = 1; s <= 60; s++)
            gate.Tick(_time.AddSeconds(s), opt, () => { _calls++; return true; }, watching: true);
        Assert.Equal(0, _calls);
        Assert.Equal(ProximityPhase.Waiting, gate.Read(_time.AddSeconds(60)).Phase);
    }

    [Fact]
    public void FailedLockDoesNotLoop()
    {
        Feed(-50, 2);
        Feed(-90, 50, success: false);
        Assert.Equal(1, _calls);
        Assert.Equal(ProximityPhase.LockFailed, _gate.Read(_time).Phase);
    }

    [Fact]
    public void DefaultsAndDistanceLimits()
    {
        Assert.False(new SkeinLink.Core.Settings.AppSettings().BleAutoLock);
        Assert.Null(new SkeinLink.Core.Settings.AppSettings().BleNearBaselineDbm);
        Assert.Equal(-60, new ProximityOptions(1,3,30,false).Near);
        Assert.Equal(-85, new ProximityOptions(3,0,15,false).Far);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ArmedGateLocksWithoutWaitingForNearPackets(bool enabled)
    {
        var gate = new BleProximityGate(armed: true);
        var t = DateTimeOffset.UnixEpoch;
        int calls = 0;
        var opt = new ProximityOptions(1, 1, 15, enabled);
        for (int i = 0; i < 5; i++)
            gate.Observe(t = t.AddSeconds(1), -70, opt, () => { calls++; return true; });
        Assert.Equal(ProximityPhase.Countdown, gate.Read(t).Phase);
        for (int i = 0; i < 16; i++)
            gate.Observe(t = t.AddSeconds(1), -70, opt, () => { calls++; return true; });
        Assert.Equal(enabled ? 1 : 0, calls);
        Assert.Equal(ProximityPhase.Away, gate.Read(t).Phase);
    }

    [Fact]
    public void StricterUnlockSliderDoesNotTrapPhoneInAway()
    {
        var opt = new ProximityOptions(1, 0, 15, true); // Far=-65, LockNear=-60, Near=-50
        Assert.Equal(-65, opt.Far);
        Assert.Equal(-60, opt.LockNear);
        Assert.Equal(-50, opt.Near);
        var gate = new BleProximityGate(armed: true);
        var t = DateTimeOffset.UnixEpoch;
        int calls = 0;
        for (int i = 0; i < 25; i++)
            gate.Observe(t = t.AddSeconds(1), -70, opt, () => { calls++; return true; });
        Assert.Equal(ProximityPhase.Away, gate.Read(t).Phase);
        Assert.Equal(1, calls);

        gate.Observe(t = t.AddSeconds(1), -54, opt, () => true);
        Assert.Equal(ProximityPhase.Away, gate.Read(t).Phase);
        gate.Observe(t = t.AddSeconds(1), -54, opt, () => true);
        Assert.Equal(ProximityPhase.Nearby, gate.Read(t).Phase);
        Assert.False(gate.Read(t).UnlockZone);

        gate.Observe(t = t.AddSeconds(1), -49, opt, () => true);
        gate.Observe(t = t.AddSeconds(1), -49, opt, () => true);
        Assert.Equal(ProximityPhase.Nearby, gate.Read(t).Phase);
        Assert.True(gate.Read(t).UnlockZone);
    }

    [Fact]
    public void CalibratedBaselineCalculatesAllFourLevelsAndClamps()
    {
        int[] expectedFar = [-62, -70, -78, -86];
        int[] expectedNear = [-57, -65, -73, -81];
        for (int step = 0; step < 4; step++)
        {
            var opt = new ProximityOptions(step, step, 30, false, -54);
            Assert.Equal(expectedFar[step], opt.Far);
            Assert.Equal(expectedNear[step], opt.LockNear);
            Assert.Equal(expectedNear[step], opt.Near);
        }
        foreach (int? baseline in new int?[] { null, -100, -75, -25, 0 })
        {
            for (int leave = 0; leave < 4; leave++)
            for (int ret = 0; ret <= leave; ret++)
            {
                var opt = new ProximityOptions(leave, ret, 30, false, baseline);
                Assert.True(opt.Far < opt.LockNear);
                Assert.True(opt.LockNear <= opt.Near);
            }
        }
    }

    [Fact]
    public void CalibratorComputesMedianDeduplicatesCancelsAndTimesOut()
    {
        var cal = new BleProximityCalibrator();
        var t = DateTimeOffset.UnixEpoch;
        Assert.Equal(CalibrationPhase.Idle, cal.Read(t).Phase);
        Assert.False(cal.IsSampling);

        cal.Start(t);
        Assert.True(cal.IsSampling);
        cal.Observe(t = t.AddSeconds(1), -50);
        cal.Observe(t, -99);
        cal.Observe(t = t.AddSeconds(1), -54);
        cal.Observe(t = t.AddSeconds(1), -80);
        cal.Observe(t = t.AddSeconds(1), -53);
        cal.Observe(t = t.AddSeconds(1), -55);
        var done = cal.Read(t);
        Assert.Equal(CalibrationPhase.Completed, done.Phase);
        Assert.False(cal.IsSampling);
        Assert.Equal(5, done.Collected);
        Assert.Equal(-54, done.ResultDbm);

        cal.Reset();
        Assert.Equal(CalibrationPhase.Idle, cal.Read(t).Phase);
        Assert.False(cal.IsSampling);

        cal.Start(t);
        Assert.Equal(CalibrationPhase.Sampling, cal.Read(t.AddSeconds(19)).Phase);
        Assert.Equal(CalibrationPhase.TimedOut, cal.Read(t.AddSeconds(21)).Phase);
    }
}
