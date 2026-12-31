namespace SkeinLink.Core.Control;

public sealed class RemoteCommandReplayGuard
{
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromSeconds(300);
    public const int DefaultLimit = 256;

    private sealed class Entry
    {
        public required DateTimeOffset ReceivedAtUtc { get; init; }
        public required ManualResetEventSlim Done { get; init; }
        public bool Completed;
        public RemoteControlResult Result;
    }

    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly TimeSpan _ttl;
    private readonly int _limit;
    private readonly Func<DateTimeOffset> _utcNow;

    public RemoteCommandReplayGuard(
        TimeSpan? ttl = null,
        int limit = DefaultLimit,
        Func<DateTimeOffset>? utcNow = null)
    {
        if (limit <= 0) throw new ArgumentOutOfRangeException(nameof(limit));
        _ttl = ttl ?? DefaultTtl;
        _limit = limit;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public int Count
    {
        get
        {
            lock (_lock)
            {
                RemoveExpired(_utcNow());
                return _entries.Count;
            }
        }
    }

    public RemoteControlResult ExecuteOnce(string requestId, Func<RemoteControlResult> execute)
    {
        ArgumentNullException.ThrowIfNull(execute);
        if (string.IsNullOrEmpty(requestId))
        {
            return execute();
        }

        Entry entry;
        bool isOwner = false;
        lock (_lock)
        {
            var now = _utcNow();
            RemoveExpired(now);

            if (_entries.TryGetValue(requestId, out var existing))
            {
                if (existing.Completed) return existing.Result;
                entry = existing;
            }
            else
            {
                EvictOldestIfFull();
                entry = new Entry
                {
                    ReceivedAtUtc = now,
                    Done = new ManualResetEventSlim(false)
                };
                _entries[requestId] = entry;
                isOwner = true;
            }
        }

        if (!isOwner)
        {
            entry.Done.Wait();
            return entry.Result;
        }

        RemoteControlResult result = RemoteControlResult.SystemEventFailed;
        try
        {
            result = execute();
        }
        finally
        {
            lock (_lock)
            {
                entry.Result = result;
                entry.Completed = true;
                entry.Done.Set();
            }
        }
        return result;
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
        }
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        if (_entries.Count == 0) return;
        List<string>? expired = null;
        foreach (var (key, value) in _entries)
        {
            if (value.Completed && now - value.ReceivedAtUtc > _ttl)
            {
                expired ??= [];
                expired.Add(key);
            }
        }
        if (expired is null) return;
        foreach (var key in expired)
        {
            _entries.Remove(key);
        }
    }

    private void EvictOldestIfFull()
    {
        while (_entries.Count >= _limit)
        {
            string? oldestKey = null;
            DateTimeOffset oldestTime = DateTimeOffset.MaxValue;
            foreach (var (key, value) in _entries)
            {
                if (value.Completed && value.ReceivedAtUtc < oldestTime)
                {
                    oldestTime = value.ReceivedAtUtc;
                    oldestKey = key;
                }
            }
            if (oldestKey is null) break;
            _entries.Remove(oldestKey);
        }
    }
}
