using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkeinLink.Core.Clipboard;

public sealed record ClipboardHistoryEntry
{
    public required string EventId { get; init; }
    public string Text { get; init; } = string.Empty;
    public long Timestamp { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ClipboardHistorySource Source { get; set; }
    public bool IsOneTimeCode { get; init; }
    public string? ImageFileName { get; init; }
    public string? ImageMimeType { get; init; }
    public string? ImageDigest { get; init; }
    public long? PinnedAt { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PeerId { get; set; }

    [JsonIgnore]
    public bool IsImage => ImageFileName is not null;

    [JsonIgnore]
    public bool IsPinned => PinnedAt.HasValue;

    [JsonIgnore]
    public ClipboardContentKind ContentKind =>
        ClipboardContentClassifier.Classify(Text, IsImage, IsOneTimeCode);

    public string DisplayText(bool revealed) =>
        IsOneTimeCode && !revealed ? new string('•', Text.Length) : Text;
}

public sealed class ClipboardHistoryStore
{
    private readonly string _metadataPath;
    private readonly string _imageDirectory;
    private readonly object _lock = new();
    private readonly List<ClipboardHistoryEntry> _entries = [];
    private readonly Dictionary<string, ulong> _orders = new(StringComparer.Ordinal);
    private ulong _nextOrder;
    private int _limit = ClipboardLimits.DefaultHistoryLimit;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private sealed class PersistedState
    {
        public int Limit { get; set; } = ClipboardLimits.DefaultHistoryLimit;
        public List<ClipboardHistoryEntry> Entries { get; set; } = [];
    }

    public event Action? Changed;

    public int Limit
    {
        get { lock (_lock) return _limit; }
    }

    public IReadOnlyList<ClipboardHistoryEntry> Entries
    {
        get
        {
            lock (_lock)
            {
                return _entries.Select(e => e with { }).ToList();
            }
        }
    }

    public bool CanClear
    {
        get
        {
            lock (_lock) return _entries.Any(e => !e.IsPinned);
        }
    }

    public ClipboardHistoryStore(string dataDirectory, int? initialLimit = null)
    {
        Directory.CreateDirectory(dataDirectory);
        _metadataPath = Path.Combine(dataDirectory, "clipboard-history.json");
        _imageDirectory = Path.Combine(dataDirectory, "clipboard-images");

        lock (_lock)
        {
            LoadLocked();
            if (initialLimit.HasValue && ClipboardLimits.AllowedHistoryLimits.Contains(initialLimit.Value))
            {
                _limit = initialLimit.Value;
            }
            CleanupOrphanImagesLocked();
            SortPinsFirstLocked();
            TrimLocked();
            PersistLocked();
        }
    }

    public void SetLimit(int limit)
    {
        if (!ClipboardLimits.AllowedHistoryLimits.Contains(limit)) return;
        bool changed = false;
        lock (_lock)
        {
            if (_limit == limit) return;
            _limit = limit;
            TrimLocked();
            PersistLocked();
            CleanupOrphanImagesLocked();
            changed = true;
        }
        if (changed) Changed?.Invoke();
    }

    public void RecordText(
        string text,
        string eventId,
        long timestamp,
        ClipboardHistorySource source,
        bool isOneTimeCode = false,
        string? peerId = null)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(eventId)) return;

        bool changed = false;
        lock (_lock)
        {
            if (_entries.Any(e => e.EventId == eventId)) return;
            ulong order = ++_nextOrder;

            var existingIndex = _entries.FindIndex(e => !e.IsImage && e.Text == text);
            long? pinnedAt = existingIndex >= 0 ? _entries[existingIndex].PinnedAt : null;

            if (isOneTimeCode && existingIndex >= 0)
            {
                _orders.Remove(_entries[existingIndex].EventId);
                _entries.RemoveAt(existingIndex);
            }
            else if (existingIndex >= 0)
            {
                RefreshCopyLocked(existingIndex, timestamp, source, order, peerId);
                changed = true;
                goto done;
            }

            var entry = new ClipboardHistoryEntry
            {
                EventId = eventId,
                Text = text,
                Timestamp = timestamp,
                Source = source,
                IsOneTimeCode = isOneTimeCode,
                PinnedAt = pinnedAt,
                PeerId = source == ClipboardHistorySource.Remote ? peerId : null
            };
            _orders[entry.EventId] = order;
            _entries.Insert(0, entry);
            SortPinsFirstLocked();
            TrimLocked();
            PersistLocked();
            CleanupOrphanImagesLocked();
            changed = true;
        }
    done:
        if (changed) Changed?.Invoke();
    }

    public void RecordImage(
        byte[] imageData,
        string mimeType,
        string eventId,
        long timestamp,
        ClipboardHistorySource source,
        string? peerId = null)
    {
        if (imageData.Length == 0 ||
            imageData.Length > ClipboardLimits.MaximumClipboardImageBytes ||
            string.IsNullOrEmpty(eventId))
        {
            return;
        }

        string digest = Convert.ToHexString(SHA256.HashData(imageData)).ToLowerInvariant();
        string fileName = $"{digest}.bin";

        bool changed = false;
        lock (_lock)
        {
            if (_entries.Any(e => e.EventId == eventId)) return;
            ulong order = ++_nextOrder;

            var existingIndex = _entries.FindIndex(e => e.IsImage && e.ImageDigest == digest);
            if (existingIndex >= 0)
            {
                RefreshCopyLocked(existingIndex, timestamp, source, order, peerId);
                changed = true;
                goto done;
            }

            Directory.CreateDirectory(_imageDirectory);
            string destination = Path.Combine(_imageDirectory, fileName);
            if (!File.Exists(destination))
            {
                string tmp = destination + ".tmp";
                File.WriteAllBytes(tmp, imageData);
                File.Move(tmp, destination, overwrite: true);
            }

            var entry = new ClipboardHistoryEntry
            {
                EventId = eventId,
                Text = string.Empty,
                Timestamp = timestamp,
                Source = source,
                PeerId = source == ClipboardHistorySource.Remote ? peerId : null,
                ImageFileName = fileName,
                ImageMimeType = string.IsNullOrWhiteSpace(mimeType) ? "image/png" : mimeType,
                ImageDigest = digest
            };
            _orders[entry.EventId] = order;
            _entries.Add(entry);
            SortPinsFirstLocked();
            TrimLocked();
            PersistLocked();
            CleanupOrphanImagesLocked();
            changed = true;
        }
    done:
        if (changed) Changed?.Invoke();
    }

    public void Promote(string eventId)
    {
        bool changed = false;
        lock (_lock)
        {
            int index = _entries.FindIndex(e => e.EventId == eventId);
            if (index <= 0 || _entries[index].IsPinned) return;
            _orders[eventId] = ++_nextOrder;
            SortPinsFirstLocked();
            PersistLocked();
            changed = true;
        }
        if (changed) Changed?.Invoke();
    }

    public void TogglePin(string eventId)
    {
        bool changed = false;
        lock (_lock)
        {
            int index = _entries.FindIndex(e => e.EventId == eventId);
            if (index < 0) return;
            var entry = _entries[index];
            entry.PinnedAt = entry.IsPinned ? null : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            SortPinsFirstLocked();
            TrimLocked();
            PersistLocked();
            CleanupOrphanImagesLocked();
            changed = true;
        }
        if (changed) Changed?.Invoke();
    }

    public bool Clear()
    {
        bool keptPins;
        bool changed;
        lock (_lock)
        {
            int before = _entries.Count;
            _entries.RemoveAll(e => !e.IsPinned);
            foreach (var key in _orders.Keys.Where(k => _entries.All(e => e.EventId != k)).ToList())
            {
                _orders.Remove(key);
            }
            keptPins = _entries.Any(e => e.IsPinned);
            changed = _entries.Count != before;
            if (changed)
            {
                PersistLocked();
                CleanupOrphanImagesLocked();
            }
        }
        if (changed) Changed?.Invoke();
        return keptPins;
    }

    public byte[]? LoadImageBytes(ClipboardHistoryEntry entry)
    {
        if (string.IsNullOrEmpty(entry.ImageFileName)) return null;
        var path = Path.Combine(_imageDirectory, Path.GetFileName(entry.ImageFileName));
        try
        {
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch
        {
            return null;
        }
    }

    private void RefreshCopyLocked(int index, long timestamp, ClipboardHistorySource source, ulong order, string? peerId = null)
    {
        var entry = _entries[index];
        entry.Timestamp = timestamp;
        entry.Source = source;
        entry.PeerId = source == ClipboardHistorySource.Remote ? peerId : null;
        _orders[entry.EventId] = order;
        SortPinsFirstLocked();
        TrimLocked();
        PersistLocked();
    }

    private void SortPinsFirstLocked()
    {
        _entries.Sort((a, b) =>
        {
            if (a.IsPinned != b.IsPinned) return a.IsPinned ? -1 : 1;
            if (a.IsPinned && b.IsPinned)
            {
                int pinCmp = b.PinnedAt!.Value.CompareTo(a.PinnedAt!.Value);
                if (pinCmp != 0) return pinCmp;
            }
            ulong oa = _orders.GetValueOrDefault(a.EventId, 0UL);
            ulong ob = _orders.GetValueOrDefault(b.EventId, 0UL);
            return ob.CompareTo(oa);
        });
    }

    private void TrimLocked()
    {
        int pinnedCount = _entries.Count(e => e.IsPinned);
        int maxUnpinned = Math.Max(0, _limit - pinnedCount);
        int seenUnpinned = 0;
        for (int i = 0; i < _entries.Count;)
        {
            if (_entries[i].IsPinned)
            {
                i++;
                continue;
            }
            seenUnpinned++;
            if (seenUnpinned > maxUnpinned)
            {
                _orders.Remove(_entries[i].EventId);
                _entries.RemoveAt(i);
                continue;
            }
            i++;
        }
    }

    private void CleanupOrphanImagesLocked()
    {
        try
        {
            if (!Directory.Exists(_imageDirectory)) return;
            var retained = _entries
                .Where(e => !string.IsNullOrEmpty(e.ImageFileName))
                .Select(e => e.ImageFileName!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var file in Directory.GetFiles(_imageDirectory))
            {
                if (!retained.Contains(Path.GetFileName(file)))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
        catch
        {
        }
    }

    private void LoadLocked()
    {
        try
        {
            if (!File.Exists(_metadataPath)) return;
            var json = File.ReadAllText(_metadataPath);
            var state = JsonSerializer.Deserialize<PersistedState>(json, JsonOptions);
            if (state is null) return;
            if (ClipboardLimits.AllowedHistoryLimits.Contains(state.Limit))
            {
                _limit = state.Limit;
            }
            _entries.Clear();
            _orders.Clear();
            foreach (var entry in state.Entries)
            {
                if (string.IsNullOrEmpty(entry.EventId)) continue;
                if (entry.IsImage && !File.Exists(Path.Combine(_imageDirectory, Path.GetFileName(entry.ImageFileName!))))
                {
                    continue;
                }
                _entries.Add(entry);
            }
            _nextOrder = (ulong)_entries.Count;
            for (int i = 0; i < _entries.Count; i++)
            {
                _orders[_entries[i].EventId] = _nextOrder - (ulong)i;
            }
        }
        catch
        {
            _entries.Clear();
            _orders.Clear();
        }
    }

    private void PersistLocked()
    {
        try
        {
            var state = new PersistedState
            {
                Limit = _limit,
                Entries = _entries
            };
            var tmp = _metadataPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(state, JsonOptions));
            File.Move(tmp, _metadataPath, overwrite: true);
        }
        catch
        {
        }
    }
}
