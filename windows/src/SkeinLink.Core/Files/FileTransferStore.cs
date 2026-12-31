using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkeinLink.Core.Files;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FileTransferDirection
{
    Sent,
    Received
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FileTransferState
{
    Preparing,
    Waiting,
    Queued,
    InProgress,
    Paused,
    Completed,
    Failed,
    Cancelled
}

public static class FileTransferStateExtensions
{
    public static bool IsUnfinished(this FileTransferState state) =>
        state is not (FileTransferState.Completed or FileTransferState.Failed or FileTransferState.Cancelled);
}

public sealed record FileTransferItem
{
    public string Id { get; init; } = "";
    public string FileName { get; init; } = "";
    public string MimeType { get; init; } = "application/octet-stream";
    public long SizeBytes { get; init; }
    public FileTransferDirection Direction { get; init; }
    public string PeerName { get; init; } = "Android";
    public double Progress { get; init; }
    public FileTransferState State { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
    public string? Error { get; init; }
    public string? LocalPath { get; init; }
    public long? RetainedBytes { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PeerId { get; init; }
}

public sealed class FileTransferStore
{
    private const int MaxFinishedItems = 20;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _lock = new();
    private readonly string _path;
    private List<FileTransferItem> _items = [];

    public event Action? Changed;

    public FileTransferStore(string storageDirectory)
    {
        Directory.CreateDirectory(storageDirectory);
        _path = Path.Combine(storageDirectory, "file-transfers.json");
        Load();
    }

    public IReadOnlyList<FileTransferItem> Items
    {
        get { lock (_lock) return _items.ToList(); }
    }

    public long QueuedBytes
    {
        get { lock (_lock) return _items.Sum(i => i.RetainedBytes ?? 0); }
    }

    public void Begin(FileTransferItem item) => Upsert(item);

    public void Activate(string id) => UpdateState(id, FileTransferState.InProgress);

    public void Pause(string id) => UpdateState(id, FileTransferState.Paused);

    public void Resume(string id)
    {
        lock (_lock)
        {
            RetryIfFailedRetainedLocked(id);
            UpdateStateLocked(id, FileTransferState.InProgress);
        }
        RaiseChanged();
    }

    public void Cancel(string id)
    {
        lock (_lock)
        {
            RetryIfFailedRetainedLocked(id);
            UpdateStateLocked(id, FileTransferState.Cancelled);
        }
        RaiseChanged();
    }

    public void Waiting(string id)
    {
        lock (_lock)
        {
            var idx = _items.FindIndex(i => i.Id == id);
            if (idx < 0 || _items[idx].State == FileTransferState.Paused) return;
            UpdateStateLocked(id, FileTransferState.Waiting);
        }
        RaiseChanged();
    }

    public void ReleaseSource(string id)
    {
        bool changed = false;
        lock (_lock)
        {
            var idx = _items.FindIndex(i => i.Id == id);
            if (idx < 0) return;
            if (_items[idx].RetainedBytes is not null)
            {
                _items[idx] = _items[idx] with { RetainedBytes = null };
                PersistLocked();
                changed = true;
            }
        }
        if (changed) RaiseChanged();
    }

    public void MarkOutgoingWaiting()
    {
        bool changed = false;
        lock (_lock)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                var item = _items[i];
                if (item.Direction == FileTransferDirection.Sent &&
                    item.State is FileTransferState.InProgress or FileTransferState.Queued)
                {
                    _items[i] = item with { State = FileTransferState.Waiting };
                    changed = true;
                }
            }
            if (changed) PersistLocked();
        }
        if (changed) RaiseChanged();
    }

    public void Progress(string id, double value)
    {
        bool changed = false;
        lock (_lock)
        {
            var idx = _items.FindIndex(i => i.Id == id);
            if (idx < 0 || !_items[idx].State.IsUnfinished()) return;
            var current = _items[idx];
            double clamped = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
            var nextState = current.State == FileTransferState.Paused ? current.State : FileTransferState.InProgress;
            _items[idx] = current with { Progress = clamped, State = nextState };
            changed = true;
        }
        if (changed) RaiseChanged();
    }

    public void Complete(string id)
    {
        bool changed = false;
        lock (_lock)
        {
            var idx = _items.FindIndex(i => i.Id == id);
            if (idx < 0 || _items[idx].State == FileTransferState.Cancelled) return;
            var updated = _items[idx] with { Progress = 1, State = FileTransferState.Completed, Error = null };
            UpsertLocked(updated);
            changed = true;
        }
        if (changed) RaiseChanged();
    }

    public void Fail(string id, string error)
    {
        bool changed = false;
        lock (_lock)
        {
            var idx = _items.FindIndex(i => i.Id == id);
            if (idx < 0 || _items[idx].State is FileTransferState.Cancelled or FileTransferState.Completed) return;
            var trimmed = string.IsNullOrWhiteSpace(error) ? "Transfer failed" : error.Trim();
            if (trimmed.Length > 160) trimmed = trimmed[..160];
            var updated = _items[idx] with { State = FileTransferState.Failed, Error = trimmed };
            UpsertLocked(updated);
            changed = true;
        }
        if (changed) RaiseChanged();
    }

    public IReadOnlyList<string> ClearFinished(ISet<string>? ids = null)
    {
        List<string> removed = [];
        lock (_lock)
        {
            removed = _items
                .Where(i => !i.State.IsUnfinished() && (ids is null || ids.Contains(i.Id)))
                .Select(i => i.Id)
                .ToList();
            if (removed.Count == 0) return removed;
            var set = removed.ToHashSet(StringComparer.Ordinal);
            _items.RemoveAll(i => set.Contains(i.Id));
            PersistLocked();
        }
        RaiseChanged();
        return removed;
    }

    private void Upsert(FileTransferItem item)
    {
        lock (_lock) UpsertLocked(item);
        RaiseChanged();
    }

    private void UpsertLocked(FileTransferItem item)
    {
        var next = new List<FileTransferItem>(_items.Count + 1) { item };
        next.AddRange(_items.Where(i => i.Id != item.Id));

        int finishedCount = 0;
        var pruned = new List<FileTransferItem>(next.Count);
        foreach (var entry in next)
        {
            if (entry.State.IsUnfinished() || entry.RetainedBytes is not null)
            {
                pruned.Add(entry);
            }
            else
            {
                finishedCount++;
                if (finishedCount <= MaxFinishedItems) pruned.Add(entry);
            }
        }
        _items = pruned;
        PersistLocked();
    }

    private void UpdateState(string id, FileTransferState state)
    {
        bool changed;
        lock (_lock) changed = UpdateStateLocked(id, state);
        if (changed) RaiseChanged();
    }

    private bool UpdateStateLocked(string id, FileTransferState state)
    {
        var idx = _items.FindIndex(i => i.Id == id);
        if (idx < 0) return false;
        var current = _items[idx];
        if (!current.State.IsUnfinished()) return false;
        _items[idx] = current with
        {
            State = state,
            Error = state == FileTransferState.Cancelled ? "Transfer cancelled" : current.Error
        };
        PersistLocked();
        return true;
    }

    private void RetryIfFailedRetainedLocked(string id)
    {
        var idx = _items.FindIndex(i => i.Id == id);
        if (idx < 0) return;
        var current = _items[idx];
        if (current.State == FileTransferState.Failed && current.RetainedBytes is not null)
        {
            _items[idx] = current with { State = FileTransferState.Waiting, Error = null };
        }
    }

    private void Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_path)) return;
                var json = File.ReadAllText(_path);
                var decoded = JsonSerializer.Deserialize<List<FileTransferItem>>(json, JsonOptions);
                if (decoded is null) return;
                _items = decoded.Select(item =>
                {
                    if (!item.State.IsUnfinished() || item.State == FileTransferState.Paused) return item;
                    return item with
                    {
                        State = item.State == FileTransferState.Preparing
                            ? FileTransferState.Failed
                            : (item.Direction == FileTransferDirection.Sent ? FileTransferState.Waiting : FileTransferState.Paused),
                        Error = null
                    };
                }).ToList();
                PersistLocked();
            }
            catch
            {
                _items = [];
            }
        }
    }

    private void PersistLocked()
    {
        var tmp = _path + ".tmp";
        var json = JsonSerializer.Serialize(_items, JsonOptions);
        File.WriteAllText(tmp, json);
        File.Move(tmp, _path, overwrite: true);
    }

    private void RaiseChanged() => Changed?.Invoke();
}
