namespace SkeinLink.Core.Files;

public enum SyncFolderCheckKind
{
    Unchanged,
    AwaitingTransfer,
    Retry,
    Failed
}

public readonly record struct SyncFolderCheckResult(SyncFolderCheckKind Kind, TimeSpan? RetryAfter = null)
{
    public static readonly SyncFolderCheckResult Unchanged = new(SyncFolderCheckKind.Unchanged);
    public static readonly SyncFolderCheckResult AwaitingTransfer = new(SyncFolderCheckKind.AwaitingTransfer);
    public static readonly SyncFolderCheckResult Failed = new(SyncFolderCheckKind.Failed);
    public static SyncFolderCheckResult Retry(TimeSpan after) => new(SyncFolderCheckKind.Retry, after);
}

public interface ISyncFolderWatcher : IDisposable
{
    event Action<bool>? Changed;
}

public sealed class SyncFolderScheduler : IDisposable
{
    public static readonly TimeSpan CoalesceDelay = TimeSpan.FromMilliseconds(400);
    public static readonly TimeSpan SafetyInitial = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan SafetyMaximum = TimeSpan.FromSeconds(300);
    public static readonly TimeSpan RepairInitial = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan RepairMaximum = TimeSpan.FromSeconds(60);

    private readonly object _lock = new();
    private readonly string _directory;
    private readonly Func<string, ISyncFolderWatcher?> _watcherFactory;
    private readonly Func<Task<SyncFolderCheckResult>> _check;

    private ISyncFolderWatcher? _watcher;
    private CancellationTokenSource? _scheduledCts;
    private DateTimeOffset? _scheduledAt;
    private bool _running;
    private bool _dirty;
    private bool _stopped;
    private TimeSpan _idleDelay = SafetyInitial;
    private TimeSpan _repairDelay = RepairInitial;

    public SyncFolderScheduler(
        string directory,
        Func<string, ISyncFolderWatcher?> watcherFactory,
        Func<Task<SyncFolderCheckResult>> check)
    {
        _directory = directory;
        _watcherFactory = watcherFactory;
        _check = check;
    }

    public void Start() => Schedule(TimeSpan.Zero);

    public void RequestCheck()
    {
        bool shouldSchedule;
        lock (_lock)
        {
            if (_stopped) return;
            _dirty = true;
            _idleDelay = SafetyInitial;
            _repairDelay = RepairInitial;
            shouldSchedule = !_running;
        }
        if (shouldSchedule) Schedule(CoalesceDelay);
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        ISyncFolderWatcher? watcher;
        lock (_lock)
        {
            _stopped = true;
            cts = _scheduledCts;
            _scheduledCts = null;
            _scheduledAt = null;
            watcher = _watcher;
            _watcher = null;
        }
        if (cts is not null) { cts.Cancel(); cts.Dispose(); }
        watcher?.Dispose();
    }

    private void EnsureWatcher()
    {
        lock (_lock)
        {
            if (_watcher is not null || _stopped) return;
            var w = _watcherFactory(_directory);
            if (w is not null)
            {
                w.Changed += OnWatcherEvent;
                _watcher = w;
            }
        }
    }

    private void OnWatcherEvent(bool invalidated)
    {
        if (invalidated)
        {
            ISyncFolderWatcher? old;
            lock (_lock) { old = _watcher; _watcher = null; }
            if (old is not null) { old.Changed -= OnWatcherEvent; old.Dispose(); }
        }
        RequestCheck();
    }

    private void Schedule(TimeSpan delay)
    {
        CancellationTokenSource cts;
        lock (_lock)
        {
            if (_stopped) return;
            var deadline = DateTimeOffset.UtcNow + delay;
            if (_scheduledAt.HasValue && _scheduledAt.Value <= deadline) return;
            if (_scheduledCts is not null) { _scheduledCts.Cancel(); _scheduledCts.Dispose(); }
            cts = new CancellationTokenSource();
            _scheduledCts = cts;
            _scheduledAt = deadline;
        }
        _ = RunScheduledAsync(delay, cts);
    }

    private async Task RunScheduledAsync(TimeSpan delay, CancellationTokenSource cts)
    {
        try
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay, cts.Token);
        }
        catch (OperationCanceledException) { return; }

        lock (_lock)
        {
            if (_stopped || _scheduledCts != cts) return;
            _scheduledCts = null;
            _scheduledAt = null;
            if (_running) return;
            _running = true;
            _dirty = false;
        }

        EnsureWatcher();
        SyncFolderCheckResult result;
        try
        {
            result = await _check();
        }
        catch
        {
            result = SyncFolderCheckResult.Failed;
        }

        TimeSpan nextDelay;
        bool stopped;
        bool hasWatcher;
        lock (_lock)
        {
            _running = false;
            stopped = _stopped;
            hasWatcher = _watcher is not null;
            if (_dirty)
            {
                nextDelay = CoalesceDelay;
            }
            else
            {
                nextDelay = result.Kind switch
                {
                    SyncFolderCheckKind.Retry => result.RetryAfter ?? RepairInitial,
                    SyncFolderCheckKind.Failed => NextBackoff(ref _repairDelay, RepairMaximum),
                    _ => hasWatcher
                        ? NextBackoff(ref _idleDelay, SafetyMaximum)
                        : NextBackoff(ref _repairDelay, RepairMaximum)
                };
            }
        }
        if (!stopped) Schedule(nextDelay);
    }

    private static TimeSpan NextBackoff(ref TimeSpan current, TimeSpan max)
    {
        var result = current;
        var doubled = TimeSpan.FromTicks(current.Ticks * 2);
        current = doubled > max ? max : doubled;
        return result;
    }

    public void Dispose() => Stop();
}
