namespace SkeinLink.Core.Control;

public readonly record struct DisplayMonitorRect(
    int Left,
    int Top,
    int Right,
    int Bottom,
    int DpiX = 96,
    int DpiY = 96)
{
    public int Width => Math.Max(0, Right - Left);
    public int Height => Math.Max(0, Bottom - Top);
    public double ScaleX => DpiX > 0 ? DpiX / 96.0 : 1.0;
    public double ScaleY => DpiY > 0 ? DpiY / 96.0 : 1.0;

    public bool Contains(int x, int y, int tolerancePx = 0) =>
        x >= Left - tolerancePx && x < Right + tolerancePx &&
        y >= Top - tolerancePx && y < Bottom + tolerancePx;
}

public static class UniversalControlMonitorGeometry
{
    public const int AndroidCoordinateMax = 10_000;

    public static DisplayMonitorRect? FindContainingMonitor(
        IReadOnlyList<DisplayMonitorRect> monitors,
        int x,
        int y,
        int tolerancePx = 1)
    {
        for (int i = 0; i < monitors.Count; i++)
        {
            if (monitors[i].Contains(x, y, tolerancePx: 0)) return monitors[i];
        }
        for (int i = 0; i < monitors.Count; i++)
        {
            if (monitors[i].Contains(x, y, tolerancePx: tolerancePx)) return monitors[i];
        }
        return null;
    }

    public static bool IsExternalEdge(
        IReadOnlyList<DisplayMonitorRect> monitors,
        DisplayMonitorRect monitor,
        int y,
        UniversalControlPhoneSide side,
        int seamTolerancePx = 2)
    {
        for (int i = 0; i < monitors.Count; i++)
        {
            var other = monitors[i];
            if (other == monitor) continue;
            if (y < other.Top || y >= other.Bottom) continue;

            if (side == UniversalControlPhoneSide.Left)
            {
                if (Math.Abs(other.Right - monitor.Left) <= seamTolerancePx) return false;
            }
            else
            {
                if (Math.Abs(other.Left - monitor.Right) <= seamTolerancePx) return false;
            }
        }
        return true;
    }

    public static int NormalizeYToAndroid(DisplayMonitorRect monitor, int y)
    {
        int height = Math.Max(1, monitor.Height - 1);
        double fraction = Math.Clamp((double)(y - monitor.Top) / height, 0.0, 1.0);
        return Math.Clamp((int)Math.Round(fraction * AndroidCoordinateMax), 0, AndroidCoordinateMax);
    }

    public static int DenormalizeYFromAndroid(DisplayMonitorRect monitor, int androidY)
    {
        int height = Math.Max(1, monitor.Height - 1);
        double fraction = Math.Clamp((double)androidY / AndroidCoordinateMax, 0.0, 1.0);
        return monitor.Top + Math.Clamp((int)Math.Round(fraction * height), 0, height);
    }

    public static (int X, int Y) ComputeReturnPosition(
        DisplayMonitorRect monitor,
        UniversalControlPhoneSide side,
        int androidY,
        double insetDip = 4.0)
    {
        int insetPx = Math.Max(2, (int)Math.Round(insetDip * monitor.ScaleX));
        int maxX = Math.Max(monitor.Left, monitor.Right - 1);
        int x = side == UniversalControlPhoneSide.Left
            ? Math.Min(maxX, monitor.Left + insetPx)
            : Math.Max(monitor.Left, maxX - insetPx);
        int y = DenormalizeYFromAndroid(monitor, androidY);
        return (x, y);
    }
}

public sealed class UniversalControlEdgeGate
{
    public double ThresholdDip { get; }
    public double EdgeToleranceDip { get; }
    public long MaxIdleGapMs { get; }

    private double _outwardDip;
    private long _lastPushMs = long.MinValue;

    public UniversalControlEdgeGate(
        double thresholdDip = 24.0,
        double edgeToleranceDip = 1.5,
        long maxIdleGapMs = 400)
    {
        ThresholdDip = thresholdDip;
        EdgeToleranceDip = edgeToleranceDip;
        MaxIdleGapMs = maxIdleGapMs;
    }

    public double AccumulatedDip => _outwardDip;

    public bool Observe(
        int pointerX,
        int pointerY,
        double logicalDeltaX,
        DisplayMonitorRect monitor,
        bool isExternalEdge,
        UniversalControlPhoneSide side,
        bool anyButtonDown,
        long nowMs)
    {
        if (anyButtonDown || !isExternalEdge)
        {
            Reset();
            return false;
        }

        double edgeTolPx = Math.Max(1.0, EdgeToleranceDip * monitor.ScaleX);
        bool atEdge = side == UniversalControlPhoneSide.Left
            ? pointerX <= monitor.Left + edgeTolPx
            : pointerX >= (monitor.Right - 1) - edgeTolPx;
        bool outward = side == UniversalControlPhoneSide.Left
            ? logicalDeltaX < 0
            : logicalDeltaX > 0;

        if (!atEdge || !outward)
        {
            Reset();
            return false;
        }

        if (_lastPushMs != long.MinValue && nowMs - _lastPushMs > MaxIdleGapMs)
        {
            _outwardDip = 0;
        }
        _lastPushMs = nowMs;
        _outwardDip += Math.Abs(logicalDeltaX);

        if (_outwardDip < ThresholdDip) return false;
        Reset();
        return true;
    }

    public void Reset()
    {
        _outwardDip = 0;
        _lastPushMs = long.MinValue;
    }
}

public sealed class UniversalControlReturnGate
{
    public const int DefaultAwayFromEdgeDistance = 800;
    public const long DefaultEntryGraceMs = 800;

    public double ThresholdDip { get; }
    public long MaxIdleGapMs { get; }
    public int AwayFromEdgeDistance { get; }
    public long EntryGraceMs { get; }

    private double _returnDip;
    private long _lastPushMs = long.MinValue;
    private long _armedAtMs = long.MinValue;
    private bool _movedAwayFromEdge;

    public UniversalControlReturnGate(
        double thresholdDip = 90.0,
        long maxIdleGapMs = 350,
        int awayFromEdgeDistance = DefaultAwayFromEdgeDistance,
        long entryGraceMs = DefaultEntryGraceMs)
    {
        ThresholdDip = thresholdDip;
        MaxIdleGapMs = maxIdleGapMs;
        AwayFromEdgeDistance = awayFromEdgeDistance;
        EntryGraceMs = entryGraceMs;
    }

    public void Arm(long nowMs)
    {
        _returnDip = 0;
        _lastPushMs = long.MinValue;
        _armedAtMs = nowMs;
        _movedAwayFromEdge = false;
    }

    public bool Observe(
        int remotePointerX,
        double logicalDeltaX,
        UniversalControlPhoneSide side,
        bool anyButtonDown,
        long nowMs)
    {
        if (anyButtonDown)
        {
            _returnDip = 0;
            _lastPushMs = long.MinValue;
            return false;
        }

        bool isAway = side == UniversalControlPhoneSide.Right
            ? remotePointerX >= AwayFromEdgeDistance
            : remotePointerX <= UniversalControlMonitorGeometry.AndroidCoordinateMax - AwayFromEdgeDistance;
        if (isAway) _movedAwayFromEdge = true;

        bool graceActive = !_movedAwayFromEdge && _armedAtMs != long.MinValue && (nowMs - _armedAtMs) < EntryGraceMs;
        if (graceActive)
        {
            _returnDip = 0;
            _lastPushMs = long.MinValue;
            return false;
        }

        bool atReturnEdge = side == UniversalControlPhoneSide.Right
            ? remotePointerX <= 0
            : remotePointerX >= UniversalControlMonitorGeometry.AndroidCoordinateMax;
        bool pushingBack = side == UniversalControlPhoneSide.Right
            ? logicalDeltaX < 0
            : logicalDeltaX > 0;

        if (!atReturnEdge || !pushingBack)
        {
            _returnDip = 0;
            _lastPushMs = long.MinValue;
            return false;
        }

        if (_lastPushMs != long.MinValue && nowMs - _lastPushMs > MaxIdleGapMs)
        {
            _returnDip = 0;
        }
        _lastPushMs = nowMs;
        _returnDip += Math.Abs(logicalDeltaX);

        if (_returnDip < ThresholdDip) return false;
        Reset();
        return true;
    }

    public void Reset()
    {
        _returnDip = 0;
        _lastPushMs = long.MinValue;
        _armedAtMs = long.MinValue;
        _movedAwayFromEdge = false;
    }
}

public struct UniversalControlRemotePointer : IEquatable<UniversalControlRemotePointer>
{
    public const double DefaultSensitivity = 26.0;

    public int X { get; private set; }
    public int Y { get; private set; }

    private double _remainderX;
    private double _remainderY;

    public UniversalControlRemotePointer(UniversalControlPhoneSide side, int y)
    {
        X = side == UniversalControlPhoneSide.Right ? 0 : UniversalControlMonitorGeometry.AndroidCoordinateMax;
        Y = Clamp(y);
        _remainderX = 0;
        _remainderY = 0;
    }

    public void Move(double logicalDeltaX, double logicalDeltaY, double sensitivity = DefaultSensitivity)
    {
        double mag = Math.Sqrt((logicalDeltaX * logicalDeltaX) + (logicalDeltaY * logicalDeltaY));
        double gain = 1.0 + (Math.Min(mag, 24.0) * 0.04);
        double totalX = _remainderX + (logicalDeltaX * sensitivity * gain);
        double totalY = _remainderY + (logicalDeltaY * sensitivity * gain);
        int stepX = (int)Math.Round(totalX);
        int stepY = (int)Math.Round(totalY);
        _remainderX = totalX - stepX;
        _remainderY = totalY - stepY;

        int nextX = X + stepX;
        int nextY = Y + stepY;
        X = Clamp(nextX);
        Y = Clamp(nextY);
        if (X != nextX) _remainderX = 0;
        if (Y != nextY) _remainderY = 0;
    }

    public bool Equals(UniversalControlRemotePointer other) => X == other.X && Y == other.Y;
    public override bool Equals(object? obj) => obj is UniversalControlRemotePointer other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(X, Y);
    public static bool operator ==(UniversalControlRemotePointer left, UniversalControlRemotePointer right) => left.Equals(right);
    public static bool operator !=(UniversalControlRemotePointer left, UniversalControlRemotePointer right) => !left.Equals(right);

    private static int Clamp(int value) => Math.Clamp(value, 0, UniversalControlMonitorGeometry.AndroidCoordinateMax);
}
