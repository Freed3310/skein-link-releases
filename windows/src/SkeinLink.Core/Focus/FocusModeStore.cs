using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkeinLink.Core.Focus;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FocusDuration
{
    FifteenMinutes,
    ThirtyMinutes,
    OneHour,
    TwoHours,
    UntilTurnedOff
}

public static class FocusDurationExtensions
{
    public static int? GetMinutes(this FocusDuration duration) => duration switch
    {
        FocusDuration.FifteenMinutes => 15,
        FocusDuration.ThirtyMinutes => 30,
        FocusDuration.OneHour => 60,
        FocusDuration.TwoHours => 120,
        _ => null
    };
}

public sealed class FocusModeStore : IDisposable
{
    private sealed class SavedState
    {
        public bool Active { get; set; }
        public DateTimeOffset? ExpiresAtUtc { get; set; }
        public FocusDuration SelectedDuration { get; set; } = FocusDuration.ThirtyMinutes;
        public long? LastEndedAtMs { get; set; }
        public bool RequiresFreshClipboard { get; set; }
    }

    private readonly string _path;
    private readonly Func<DateTimeOffset> _clock;
    private readonly bool _enableTimer;
    private readonly object _lock = new();
    private Timer? _timer;
    private bool _isActive;
    private DateTimeOffset? _expiresAtUtc;
    private FocusDuration _selectedDuration = FocusDuration.ThirtyMinutes;
    private long? _lastEndedAtMs;
    private bool _requiresFreshClipboard;
    private ulong _generation;
    private bool _disposed;

    public event Action? StateChanged;

    public bool IsActive { get { lock (_lock) return _isActive; } }
    public DateTimeOffset? ExpiresAtUtc { get { lock (_lock) return _expiresAtUtc; } }
    public FocusDuration SelectedDuration { get { lock (_lock) return _selectedDuration; } }
    public long? LastEndedAtMs { get { lock (_lock) return _lastEndedAtMs; } }
    public ulong Generation { get { lock (_lock) return _generation; } }

    public bool AllowsClipboardSnapshot
    {
        get
        {
            lock (_lock) return !_isActive && !_requiresFreshClipboard;
        }
    }

    public string RemainingText
    {
        get
        {
            lock (_lock)
            {
                if (!_expiresAtUtc.HasValue) return string.Empty;
                var remaining = _expiresAtUtc.Value - _clock();
                int totalSeconds = Math.Max(0, (int)Math.Ceiling(remaining.TotalSeconds));
                return $"{totalSeconds / 60:00}:{totalSeconds % 60:00}";
            }
        }
    }

    public FocusModeStore(string dataDirectory, Func<DateTimeOffset>? clock = null, bool enableTimer = true)
    {
        Directory.CreateDirectory(dataDirectory);
        _path = Path.Combine(dataDirectory, "focus-state.json");
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _enableTimer = enableTimer;
        Load();
        Refresh();
        UpdateTimer();
    }

    public void Start(FocusDuration? duration = null)
    {
        lock (_lock)
        {
            var chosen = duration ?? _selectedDuration;
            var now = _clock();
            _selectedDuration = chosen;
            _expiresAtUtc = chosen.GetMinutes() is int minutes ? now.AddMinutes(minutes) : null;
            _isActive = true;
            _requiresFreshClipboard = true;
            _generation++;
            SaveLocked();
        }
        UpdateTimer();
        StateChanged?.Invoke();
    }

    public void Stop()
    {
        bool stopped = false;
        lock (_lock)
        {
            if (!_isActive) return;
            FinishLocked(_clock());
            stopped = true;
        }
        if (stopped)
        {
            UpdateTimer();
            StateChanged?.Invoke();
        }
    }

    public void Refresh()
    {
        bool expired = false;
        bool tick = false;
        lock (_lock)
        {
            if (_isActive && _expiresAtUtc.HasValue && _expiresAtUtc.Value <= _clock())
            {
                FinishLocked(_expiresAtUtc.Value);
                expired = true;
            }
            else if (_isActive && _expiresAtUtc.HasValue)
            {
                tick = true;
            }
        }
        if (expired) UpdateTimer();
        if (expired || tick) StateChanged?.Invoke();
    }

    public bool AcceptsRemoteEvent(long timestampMs)
    {
        Refresh();
        lock (_lock)
        {
            return !_isActive && (timestampMs <= 0 || !_lastEndedAtMs.HasValue || timestampMs > _lastEndedAtMs.Value);
        }
    }

    public bool AcceptsLocalChange(ulong token)
    {
        Refresh();
        lock (_lock)
        {
            if (_isActive || token != _generation) return false;
            if (_requiresFreshClipboard)
            {
                _requiresFreshClipboard = false;
                SaveLocked();
            }
            return true;
        }
    }

    private void FinishLocked(DateTimeOffset at)
    {
        long atMs = at.ToUnixTimeMilliseconds();
        _lastEndedAtMs = Math.Max(_lastEndedAtMs ?? 0, atMs);
        _expiresAtUtc = null;
        _isActive = false;
        _generation++;
        SaveLocked();
    }

    private void UpdateTimer()
    {
        if (!_enableTimer || _disposed) return;
        bool needsTimer;
        lock (_lock) needsTimer = _isActive && _expiresAtUtc.HasValue;

        if (needsTimer)
        {
            _timer ??= new Timer(_ => Refresh(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }
        else
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var saved = JsonSerializer.Deserialize<SavedState>(File.ReadAllText(_path));
            if (saved is null) return;
            _isActive = saved.Active;
            _expiresAtUtc = saved.ExpiresAtUtc;
            _selectedDuration = saved.SelectedDuration;
            _lastEndedAtMs = saved.LastEndedAtMs;
            _requiresFreshClipboard = saved.RequiresFreshClipboard;
        }
        catch
        {
        }
    }

    private void SaveLocked()
    {
        try
        {
            var state = new SavedState
            {
                Active = _isActive,
                ExpiresAtUtc = _expiresAtUtc,
                SelectedDuration = _selectedDuration,
                LastEndedAtMs = _lastEndedAtMs,
                RequiresFreshClipboard = _requiresFreshClipboard
            };
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(state));
            File.Move(tmp, _path, overwrite: true);
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer?.Dispose();
        _timer = null;
    }
}
