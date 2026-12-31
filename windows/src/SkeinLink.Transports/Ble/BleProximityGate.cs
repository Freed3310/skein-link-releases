namespace SkeinLink.Transports.Ble;

public readonly record struct ProximityOptions(
    int Leave, int Return, int Delay, bool Enabled, int? NearBaselineDbm = null, bool UnlockEnabled = false)
{
    private int LevelFar(int step)
    {
        step = Math.Clamp(step, 0, 3);
        if (NearBaselineDbm is not { } baseline)
            return -55 - 10 * step;
        int b = Math.Clamp(baseline, -75, -25);
        return Math.Max(-92, b - 8 - 8 * step);
    }

    public bool Watching => Enabled || UnlockEnabled;
    public int Far => LevelFar(Leave);
    public int LockNear => Far + 5;
    public int Near => LevelFar(Math.Clamp(Return, 0, Math.Clamp(Leave, 0, 3))) + 5;
    public int Seconds => Delay is 15 or 60 ? Delay : 30;
}

public enum ProximityPhase { Waiting, Nearby, Checking, Countdown, Away, LockFailed }
public readonly record struct ProximityStatus(ProximityPhase Phase, int Seconds = 0, bool UnlockZone = false);

public sealed class BleProximityGate
{
    private static readonly TimeSpan NearWindow = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SignalLostTimeout = TimeSpan.FromSeconds(10);

    private DateTimeOffset? _lastPacket, _lastActivity, _deadline;
    private int _near, _far, _measuredFar, _unlockNear;
    private bool _unlockZone;
    private DateTimeOffset? _measuredDeparture;
    private DateTimeOffset _minimumSample;

    public void RequireFreshReturn(DateTimeOffset now)
    {
        _minimumSample = now;
        _unlockNear = 0;
        _unlockZone = false;
    }

    public bool MeasuredDeparture(DateTimeOffset since) =>
        _measuredDeparture is { } time && time >= since;
    private ProximityPhase _phase;

    public BleProximityGate(bool armed = false, DateTimeOffset? armedAt = null)
    {
        _phase = armed ? ProximityPhase.Nearby : ProximityPhase.Waiting;
        _lastActivity = armed ? (armedAt ?? DateTimeOffset.UtcNow) : null;
    }

    public ProximityStatus Read(DateTimeOffset now)
    {
        if (_phase == ProximityPhase.Waiting) return default;
        var phase = _phase == ProximityPhase.Nearby && _far > 0 ? ProximityPhase.Checking : _phase;
        int seconds = _deadline is { } end ? Math.Max(0, (int)Math.Ceiling((end - now).TotalSeconds)) : 0;
        bool unlock = phase == ProximityPhase.Nearby && _unlockZone &&
            _lastPacket is { } lp && now >= lp && now - lp <= NearWindow;
        return new(phase, seconds, unlock);
    }

    public void Observe(DateTimeOffset time, int dbm, ProximityOptions options, Func<bool> requestLock)
    {
        if (_switchedPeer || time < _minimumSample || time <= _lastPacket) return;
        if (_lastPacket is { } prev && time - prev > NearWindow)
        {
            _measuredFar = 0;
            _near = 0;
            _unlockNear = 0;
            _unlockZone = false;
        }
        _lastPacket = time;
        _lastActivity = time;
        _near = dbm >= options.LockNear ? Math.Min(2, _near + 1) : 0;
        _unlockNear = dbm >= options.Near ? Math.Min(2, _unlockNear + 1) : 0;
        _far = dbm <= options.Far ? Math.Min(5, _far + 1) : 0;
        _measuredFar = dbm <= options.Far ? Math.Min(5, _measuredFar + 1) : 0;
        if (_measuredFar == 5) _measuredDeparture = time;
        if (_near == 2) _phase = ProximityPhase.Nearby;
        if (_far == 0)
        {
            if (_phase == ProximityPhase.Countdown || _near == 2) _measuredDeparture = null;
            if (_phase == ProximityPhase.Countdown) _phase = ProximityPhase.Nearby;
            _deadline = null;
        }
        if (_phase == ProximityPhase.Nearby && _far == 5)
        {
            _deadline = time.AddSeconds(options.Seconds);
            _phase = ProximityPhase.Countdown;
        }
        if (_phase == ProximityPhase.Countdown && _deadline is { } d && time >= d)
        {
            CompleteCountdown(options, requestLock);
        }
        _unlockZone = _phase == ProximityPhase.Nearby && _unlockNear == 2;
    }

    private bool _switchedPeer;

    public void OnPeerSwitch()
    {
        _switchedPeer = true;
        _phase = ProximityPhase.Waiting;
        _deadline = _measuredDeparture = null;
        _unlockZone = false;
    }

    public void OnSignalLost(DateTimeOffset now, ProximityOptions options)
    {
        if (_phase != ProximityPhase.Nearby) return;
        _deadline = now.AddSeconds(options.Seconds);
        _phase = ProximityPhase.Countdown;
        _unlockZone = false;
        _near = _unlockNear = 0;
    }

    public void Tick(DateTimeOffset now, ProximityOptions options, Func<bool> requestLock, bool watching)
    {
        if (watching && _phase == ProximityPhase.Nearby &&
            _lastActivity is { } act && now >= act && now - act >= SignalLostTimeout)
        {
            _deadline = now.AddSeconds(options.Seconds);
            _phase = ProximityPhase.Countdown;
            _unlockZone = false;
            _near = _unlockNear = 0;
        }
        if (_phase == ProximityPhase.Countdown && _deadline is { } deadline && now >= deadline)
        {
            CompleteCountdown(options, requestLock);
        }
    }

    private void CompleteCountdown(ProximityOptions options, Func<bool> requestLock)
    {
        _deadline = null;
        _phase = ProximityPhase.Away;
        _unlockZone = false;
        if (options.Enabled && !requestLock()) _phase = ProximityPhase.LockFailed;
    }
}

public enum CalibrationPhase { Idle, Sampling, Completed, TimedOut }
public readonly record struct CalibrationStatus(
    CalibrationPhase Phase, int Collected = 0, int Required = 5, int? LastDbm = null, int? ResultDbm = null);

public sealed class BleProximityCalibrator
{
    public const int RequiredSamples = 5;
    public bool IsSampling => _phase == CalibrationPhase.Sampling;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private readonly List<int> _samples = new(RequiredSamples);
    private DateTimeOffset? _started, _last;
    private int? _lastDbm, _resultDbm;
    private CalibrationPhase _phase;

    public void Start(DateTimeOffset now)
    {
        _samples.Clear();
        _started = now;
        _last = null;
        _lastDbm = null;
        _resultDbm = null;
        _phase = CalibrationPhase.Sampling;
    }

    public void Reset()
    {
        _samples.Clear();
        _started = _last = null;
        _lastDbm = _resultDbm = null;
        _phase = CalibrationPhase.Idle;
    }

    public void Observe(DateTimeOffset time, int dbm)
    {
        if (_phase != CalibrationPhase.Sampling || time <= _last) return;
        _last = time;
        _lastDbm = dbm;
        _samples.Add(dbm);
        if (_samples.Count >= RequiredSamples)
        {
            var sorted = _samples.OrderBy(x => x).ToArray();
            _resultDbm = Math.Clamp(sorted[sorted.Length / 2], -75, -25);
            _phase = CalibrationPhase.Completed;
        }
    }

    public CalibrationStatus Read(DateTimeOffset now)
    {
        if (_phase == CalibrationPhase.Sampling && _started is { } s && now - s > Timeout)
            _phase = CalibrationPhase.TimedOut;
        return new(_phase, _samples.Count, RequiredSamples, _lastDbm, _resultDbm);
    }
}
