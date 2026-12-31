using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkeinLink.Core.Files;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BrowserUploadPurpose
{
    Download,
    Preview,
    Sync,
    MediaImport,
    Explorer
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FileTransferLedgerState
{
    Partial,
    Publishing,
    Completed,
    Failed,
    Cancelled
}

public sealed record FileTransferLedgerEntry
{
    public string TransferId { get; init; } = "";
    public string FileName { get; init; } = "";
    public string MimeType { get; init; } = "application/octet-stream";
    public long TotalBytes { get; init; }
    public string Sha256 { get; init; } = "";
    public string TemporaryPath { get; init; } = "";
    public string DestinationPath { get; init; } = "";
    public bool IsFolderArchive { get; init; }
    public BrowserUploadPurpose Purpose { get; init; } = BrowserUploadPurpose.Download;
    public string? BrowserRequestId { get; init; }
    public string? PeerId { get; init; }
    public string? SourcePath { get; init; }
    public long? SourceModifiedAt { get; init; }
    public string OwnerGeneration { get; init; } = "";
    public long ConfirmedOffset { get; init; }
    public string PrefixSha256 { get; init; } = "";
    public FileTransferLedgerState State { get; init; } = FileTransferLedgerState.Partial;
    public string? TerminalResult { get; init; }
    public int Attempts { get; init; }
    public string? LastError { get; init; }
    public DateTimeOffset? NextRetryAtUtc { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}

public sealed class FileTransferLedger
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _lock = new();
    private readonly string _path;
    private readonly TimeProvider _time;
    private Dictionary<string, FileTransferLedgerEntry> _entries = new(StringComparer.Ordinal);

    public FileTransferLedger(string storageDirectory, TimeProvider? timeProvider = null)
    {
        Directory.CreateDirectory(storageDirectory);
        _path = Path.Combine(storageDirectory, "file-upload-ledger.json");
        _time = timeProvider ?? TimeProvider.System;
        Load();
    }

    public IReadOnlyList<FileTransferLedgerEntry> AllEntries()
    {
        lock (_lock) return _entries.Values.ToList();
    }

    public FileTransferLedgerEntry? Get(string transferId)
    {
        lock (_lock) return _entries.GetValueOrDefault(transferId);
    }

    public void Begin(FileTransferLedgerEntry entry)
    {
        lock (_lock)
        {
            _entries[entry.TransferId] = entry;
            PersistLocked();
        }
    }

    public void Claim(string transferId, string ownerGeneration)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(transferId, out var existing)) return;
            _entries[transferId] = existing with
            {
                OwnerGeneration = ownerGeneration,
                UpdatedAtUtc = _time.GetUtcNow()
            };
            PersistLocked();
        }
    }

    public void UpdateMetadata(string transferId, Func<FileTransferLedgerEntry, FileTransferLedgerEntry> mutate)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(transferId, out var existing)) return;
            _entries[transferId] = mutate(existing) with { UpdatedAtUtc = _time.GetUtcNow() };
            PersistLocked();
        }
    }

    public void Checkpoint(string transferId, long offset, string prefixSha256)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(transferId, out var existing)) return;
            _entries[transferId] = existing with
            {
                ConfirmedOffset = offset,
                PrefixSha256 = prefixSha256,
                UpdatedAtUtc = _time.GetUtcNow()
            };
            PersistLocked();
        }
    }

    public void MarkPublishing(string transferId)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(transferId, out var existing)) return;
            _entries[transferId] = existing with
            {
                State = FileTransferLedgerState.Publishing,
                UpdatedAtUtc = _time.GetUtcNow()
            };
            PersistLocked();
        }
    }

    public void Complete(string transferId)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(transferId, out var existing)) return;
            _entries[transferId] = existing with
            {
                State = FileTransferLedgerState.Completed,
                ConfirmedOffset = existing.TotalBytes,
                PrefixSha256 = existing.Sha256,
                TerminalResult = "completed",
                LastError = null,
                UpdatedAtUtc = _time.GetUtcNow()
            };
            PersistLocked();
        }
    }

    public void Terminate(string transferId, FileTransferLedgerState state, string result)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(transferId, out var existing)) return;
            if (existing.State == FileTransferLedgerState.Completed) return;
            _entries[transferId] = existing with
            {
                State = state,
                TerminalResult = result,
                LastError = result,
                UpdatedAtUtc = _time.GetUtcNow()
            };
            PersistLocked();
        }
    }

    public void Remove(string transferId)
    {
        lock (_lock)
        {
            if (_entries.Remove(transferId)) PersistLocked();
        }
    }

    public IReadOnlyList<FileTransferLedgerEntry> PruneExpired(
        IReadOnlySet<string> activeTransferIds,
        TimeSpan explorerRetention,
        TimeSpan defaultRetention,
        int maxEntries = 512)
    {
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            var removed = new List<FileTransferLedgerEntry>();
            foreach (var entry in _entries.Values.ToList())
            {
                if (activeTransferIds.Contains(entry.TransferId) ||
                    entry.State == FileTransferLedgerState.Publishing)
                    continue;
                var ttl = entry.Purpose is BrowserUploadPurpose.Explorer or BrowserUploadPurpose.Preview
                    ? explorerRetention
                    : defaultRetention;
                if (now - entry.UpdatedAtUtc > ttl)
                {
                    _entries.Remove(entry.TransferId);
                    removed.Add(entry);
                }
            }
            if (_entries.Count > maxEntries)
            {
                var overflow = _entries.Values
                    .Where(e => !activeTransferIds.Contains(e.TransferId) &&
                                e.State is FileTransferLedgerState.Completed or FileTransferLedgerState.Failed or FileTransferLedgerState.Cancelled)
                    .OrderBy(e => e.UpdatedAtUtc)
                    .Take(_entries.Count - maxEntries)
                    .ToList();
                foreach (var entry in overflow)
                {
                    _entries.Remove(entry.TransferId);
                    removed.Add(entry);
                }
            }
            if (removed.Count > 0) PersistLocked();
            return removed;
        }
    }

    public IReadOnlyList<FileTransferLedgerEntry> RemoveForPeer(string peerId, IReadOnlySet<string> activeTransferIds)
    {
        lock (_lock)
        {
            var removed = _entries.Values
                .Where(e => !activeTransferIds.Contains(e.TransferId) &&
                            e.State != FileTransferLedgerState.Publishing &&
                            string.Equals(e.PeerId, peerId, StringComparison.Ordinal))
                .ToList();
            if (removed.Count == 0) return removed;
            foreach (var entry in removed) _entries.Remove(entry.TransferId);
            PersistLocked();
            return removed;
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
                var list = JsonSerializer.Deserialize<List<FileTransferLedgerEntry>>(json, JsonOptions);
                if (list is null) return;
                _entries = list
                    .Where(e => !string.IsNullOrEmpty(e.TransferId))
                    .GroupBy(e => e.TransferId, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
            }
            catch
            {
                _entries = new(StringComparer.Ordinal);
            }
        }
    }

    private void PersistLocked()
    {
        var tmp = _path + ".tmp";
        var bytes = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(_entries.Values.ToList(), JsonOptions));
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, _path, overwrite: true);
    }
}
