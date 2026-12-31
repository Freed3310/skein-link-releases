using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkeinLink.Core.Files;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ExplorerTransferDirection
{
    AndroidToWindows,
    WindowsToAndroid
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ExplorerTransferState
{
    Active,
    WaitingForDevice,
    Publishing,
    Completed,
    Cancelled,
    Failed
}

public sealed record ExplorerTransferRecord
{
    public string TransferId { get; init; } = "";
    public string? BatchId { get; init; }
    public string PeerId { get; init; } = "";
    public ExplorerTransferDirection Direction { get; init; }

    public string VolumeId { get; init; } = "";
    public string RelativePath { get; init; } = "";
    public string ParentRelativePath { get; init; } = "";
    public string FileName { get; init; } = "";
    public long SizeBytes { get; init; }
    public long SourceModifiedAtMs { get; init; }
    public string? Sha256 { get; init; }

    public string? LocalOriginalPath { get; init; }
    public string? RetainedSourcePath { get; init; }
    public string? StagingPath { get; init; }

    public bool IsReplace { get; init; }
    public long? ExpectedTargetSize { get; init; }
    public long? ExpectedTargetModifiedAtMs { get; init; }
    public string? StagingRemoteName { get; init; }
    public bool ReplaceMutationSent { get; init; }

    public long ConfirmedOffset { get; init; }
    public string PrefixSha256 { get; init; } = ExplorerTransferJournal.EmptySha256;

    public ExplorerTransferState State { get; init; } = ExplorerTransferState.WaitingForDevice;
    public bool PublicationConfirmed { get; init; }
    public bool DeliveredToExplorer { get; init; }
    public int Attempts { get; init; }
    public int ConsecutiveNoProgress { get; init; }
    public DateTimeOffset? NextRetryAtUtc { get; init; }
    public string? LastError { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; init; }

    public bool IsResumable =>
        State is ExplorerTransferState.Active or ExplorerTransferState.WaitingForDevice or ExplorerTransferState.Publishing;

    public bool IsTerminal =>
        State is ExplorerTransferState.Completed or ExplorerTransferState.Cancelled or ExplorerTransferState.Failed;
}

public sealed record ExplorerFolderBatch
{
    public string BatchId { get; init; } = "";
    public string PeerId { get; init; } = "";
    public ExplorerTransferDirection Direction { get; init; } = ExplorerTransferDirection.WindowsToAndroid;
    public string VolumeId { get; init; } = "";
    public string RootRelativePath { get; init; } = "";
    public List<string> Directories { get; init; } = [];
    public HashSet<string> CreatedDirectories { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> FileTransferIds { get; init; } = [];
    public ExplorerTransferState State { get; init; } = ExplorerTransferState.WaitingForDevice;
    public string? LastError { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; init; }
}

internal sealed class ExplorerTransferJournalSnapshot
{
    public int SchemaVersion { get; set; } = 1;
    public List<ExplorerTransferRecord> Transfers { get; set; } = [];
    public List<ExplorerFolderBatch> Batches { get; set; } = [];
}

public sealed class ExplorerTransferJournal
{
    public const int MaxTotalAttempts = 8;
    public const int MaxNoProgressAttempts = 3;
    public static readonly TimeSpan DefaultRetention = TimeSpan.FromDays(7);
    public static readonly string EmptySha256 = Convert.ToHexString(SHA256.HashData([])).ToLowerInvariant();
    private static readonly TimeSpan[] BackoffSchedule =
    [
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(30),
        TimeSpan.FromSeconds(60),
        TimeSpan.FromSeconds(120)
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _lock = new();
    private readonly string _path;
    private readonly string _stagingDirectory;
    private readonly TimeProvider _time;
    private Dictionary<string, ExplorerTransferRecord> _transfers = new(StringComparer.Ordinal);
    private Dictionary<string, ExplorerFolderBatch> _batches = new(StringComparer.Ordinal);

    public string StagingDirectory => _stagingDirectory;

    public ExplorerTransferJournal(string storageDirectory, TimeProvider? timeProvider = null)
    {
        Directory.CreateDirectory(storageDirectory);
        _path = Path.Combine(storageDirectory, "explorer-transfers.json");
        _stagingDirectory = Path.Combine(storageDirectory, "ExplorerStaging");
        Directory.CreateDirectory(_stagingDirectory);
        _time = timeProvider ?? TimeProvider.System;
        LoadAndRecoverAfterRestart();
    }

    public IReadOnlyList<ExplorerTransferRecord> AllTransfers()
    {
        lock (_lock) return _transfers.Values.ToList();
    }

    public IReadOnlyList<ExplorerFolderBatch> AllBatches()
    {
        lock (_lock) return _batches.Values.ToList();
    }

    public ExplorerTransferRecord? GetTransfer(string transferId)
    {
        lock (_lock) return _transfers.GetValueOrDefault(transferId);
    }

    public ExplorerFolderBatch? GetBatch(string batchId)
    {
        lock (_lock) return _batches.GetValueOrDefault(batchId);
    }

    public void UpsertTransfer(ExplorerTransferRecord record)
    {
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            var created = record.CreatedAtUtc == default ? now : record.CreatedAtUtc;
            _transfers[record.TransferId] = record with { CreatedAtUtc = created, UpdatedAtUtc = now };
            PersistLocked();
        }
    }

    public void UpsertBatch(ExplorerFolderBatch batch)
    {
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            var created = batch.CreatedAtUtc == default ? now : batch.CreatedAtUtc;
            _batches[batch.BatchId] = batch with { CreatedAtUtc = created, UpdatedAtUtc = now };
            PersistLocked();
        }
    }

    public void MarkBatchDirectoryCreated(string batchId, string relativeDirectory)
    {
        lock (_lock)
        {
            if (!_batches.TryGetValue(batchId, out var batch)) return;
            var created = new HashSet<string>(batch.CreatedDirectories, StringComparer.OrdinalIgnoreCase)
            {
                NormalizeRelativePath(relativeDirectory)
            };
            _batches[batchId] = batch with { CreatedDirectories = created, UpdatedAtUtc = _time.GetUtcNow() };
            PersistLocked();
        }
    }

    public void AddFileToBatch(string batchId, string transferId)
    {
        lock (_lock)
        {
            if (!_batches.TryGetValue(batchId, out var batch)) return;
            if (batch.FileTransferIds.Contains(transferId, StringComparer.Ordinal)) return;
            var files = new List<string>(batch.FileTransferIds) { transferId };
            _batches[batchId] = batch with { FileTransferIds = files, UpdatedAtUtc = _time.GetUtcNow() };
            PersistLocked();
        }
    }

    public void RefreshBatchState(string batchId)
    {
        lock (_lock)
        {
            if (!_batches.TryGetValue(batchId, out var batch)) return;
            var items = batch.FileTransferIds
                .Select(id => _transfers.GetValueOrDefault(id))
                .Where(t => t is not null)
                .ToList();
            bool allDirsCreated = batch.Directories.All(d =>
                batch.CreatedDirectories.Contains(NormalizeRelativePath(d)));
            bool anyResumable = items.Any(t => t!.IsResumable) || !allDirsCreated;
            bool anyFailed = items.Any(t => t!.State == ExplorerTransferState.Failed);
            bool anyCancelled = items.Any(t => t!.State == ExplorerTransferState.Cancelled);

            ExplorerTransferState next;
            string? error = batch.LastError;
            if (anyResumable)
            {
                next = items.Any(t => t!.State == ExplorerTransferState.Active)
                    ? ExplorerTransferState.Active
                    : ExplorerTransferState.WaitingForDevice;
            }
            else if (anyFailed)
            {
                next = ExplorerTransferState.Failed;
                error = items.First(t => t!.State == ExplorerTransferState.Failed)!.LastError;
            }
            else if (anyCancelled && items.All(t => t!.State == ExplorerTransferState.Cancelled))
            {
                next = ExplorerTransferState.Cancelled;
            }
            else
            {
                next = ExplorerTransferState.Completed;
                error = null;
            }
            _batches[batchId] = batch with { State = next, LastError = error, UpdatedAtUtc = _time.GetUtcNow() };
            PersistLocked();
        }
    }

    public ExplorerFolderBatch? FindActiveBatchForDirectory(string peerId, string volumeId, string relativePath)
    {
        string norm = NormalizeRelativePath(relativePath);
        lock (_lock)
        {
            return _batches.Values
                .Where(b => b.PeerId == peerId &&
                            b.VolumeId == volumeId &&
                            b.State is ExplorerTransferState.Active or ExplorerTransferState.WaitingForDevice &&
                            (string.Equals(NormalizeRelativePath(b.RootRelativePath), norm, StringComparison.OrdinalIgnoreCase) ||
                             b.Directories.Any(d => string.Equals(NormalizeRelativePath(d), norm, StringComparison.OrdinalIgnoreCase))))
                .OrderByDescending(b => b.UpdatedAtUtc)
                .FirstOrDefault();
        }
    }

    public ExplorerTransferRecord? FindDownloadForRemotePath(string peerId, string volumeId, string relativePath)
    {
        string norm = NormalizeRelativePath(relativePath);
        lock (_lock)
        {
            return _transfers.Values
                .Where(t => t.Direction == ExplorerTransferDirection.AndroidToWindows &&
                            t.PeerId == peerId &&
                            t.VolumeId == volumeId &&
                            string.Equals(NormalizeRelativePath(t.RelativePath), norm, StringComparison.OrdinalIgnoreCase) &&
                            (t.IsResumable || (t.State == ExplorerTransferState.Completed && !t.DeliveredToExplorer)))
                .OrderByDescending(t => t.UpdatedAtUtc)
                .FirstOrDefault();
        }
    }

    public ExplorerTransferRecord? FindUploadForTarget(string peerId, string volumeId, string parentRelativePath, string fileName)
    {
        string normParent = NormalizeRelativePath(parentRelativePath);
        lock (_lock)
        {
            return _transfers.Values
                .Where(t => t.Direction == ExplorerTransferDirection.WindowsToAndroid &&
                            t.PeerId == peerId &&
                            t.VolumeId == volumeId &&
                            string.Equals(NormalizeRelativePath(t.ParentRelativePath), normParent, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(t.FileName, fileName, StringComparison.OrdinalIgnoreCase) &&
                            t.IsResumable)
                .OrderByDescending(t => t.UpdatedAtUtc)
                .FirstOrDefault();
        }
    }

    public IReadOnlyList<ExplorerTransferRecord> PendingResumableUploads(string peerId)
    {
        lock (_lock)
        {
            return _transfers.Values
                .Where(t => t.Direction == ExplorerTransferDirection.WindowsToAndroid &&
                            t.PeerId == peerId &&
                            t.State is ExplorerTransferState.WaitingForDevice or ExplorerTransferState.Publishing)
                .OrderBy(t => t.CreatedAtUtc)
                .ToList();
        }
    }

    public IReadOnlyList<ExplorerFolderBatch> PendingResumableBatches(string peerId)
    {
        lock (_lock)
        {
            return _batches.Values
                .Where(b => b.Direction == ExplorerTransferDirection.WindowsToAndroid &&
                            b.PeerId == peerId &&
                            b.State is ExplorerTransferState.WaitingForDevice or ExplorerTransferState.Active)
                .OrderBy(b => b.CreatedAtUtc)
                .ToList();
        }
    }

    public bool CanAttemptNow(ExplorerTransferRecord record, out TimeSpan delayRemaining, out string? stopReason)
    {
        delayRemaining = TimeSpan.Zero;
        stopReason = null;
        if (record.State is ExplorerTransferState.Completed or ExplorerTransferState.Cancelled or ExplorerTransferState.Failed)
        {
            stopReason = record.LastError ?? record.State.ToString();
            return false;
        }
        if (record.Attempts >= MaxTotalAttempts)
        {
            stopReason = "retry_limit_reached";
            return false;
        }
        if (record.ConsecutiveNoProgress >= MaxNoProgressAttempts)
        {
            stopReason = "no_progress_retry_limit";
            return false;
        }
        if (record.NextRetryAtUtc is { } next)
        {
            var now = _time.GetUtcNow();
            if (now < next)
            {
                delayRemaining = next - now;
                return false;
            }
        }
        return true;
    }

    public ExplorerTransferRecord? RecordAttemptStarted(string transferId)
    {
        lock (_lock)
        {
            if (!_transfers.TryGetValue(transferId, out var current)) return null;
            var updated = current with
            {
                State = ExplorerTransferState.Active,
                Attempts = current.Attempts + 1,
                NextRetryAtUtc = null,
                UpdatedAtUtc = _time.GetUtcNow()
            };
            _transfers[transferId] = updated;
            PersistLocked();
            return updated;
        }
    }

    public void RecordCheckpoint(string transferId, long confirmedOffset, string prefixSha256, string? sha256 = null, string? stagingPath = null)
    {
        lock (_lock)
        {
            if (!_transfers.TryGetValue(transferId, out var current)) return;
            bool progressed = confirmedOffset > current.ConfirmedOffset;
            _transfers[transferId] = current with
            {
                ConfirmedOffset = Math.Max(current.ConfirmedOffset, confirmedOffset),
                PrefixSha256 = string.IsNullOrEmpty(prefixSha256) ? current.PrefixSha256 : prefixSha256,
                Sha256 = sha256 ?? current.Sha256,
                StagingPath = stagingPath ?? current.StagingPath,
                ConsecutiveNoProgress = progressed ? 0 : current.ConsecutiveNoProgress,
                UpdatedAtUtc = _time.GetUtcNow()
            };
            PersistLocked();
        }
    }

    public ExplorerTransferRecord? RecordTransientInterruption(
        string transferId,
        string reason,
        long? observedOffset = null,
        string? observedPrefixSha256 = null,
        string? stagingPath = null)
    {
        lock (_lock)
        {
            if (!_transfers.TryGetValue(transferId, out var current)) return null;
            if (current.IsTerminal) return current;
            long nextOffset = observedOffset.HasValue ? Math.Max(current.ConfirmedOffset, observedOffset.Value) : current.ConfirmedOffset;
            bool progressed = nextOffset > current.ConfirmedOffset;
            int noProgress = progressed ? 0 : current.ConsecutiveNoProgress + 1;
            bool exhausted = current.Attempts >= MaxTotalAttempts || noProgress >= MaxNoProgressAttempts;
            var now = _time.GetUtcNow();
            var backoff = BackoffSchedule[Math.Clamp(noProgress - 1, 0, BackoffSchedule.Length - 1)];
            var updated = current with
            {
                ConfirmedOffset = nextOffset,
                PrefixSha256 = string.IsNullOrEmpty(observedPrefixSha256) ? current.PrefixSha256 : observedPrefixSha256,
                StagingPath = stagingPath ?? current.StagingPath,
                ConsecutiveNoProgress = noProgress,
                State = exhausted ? ExplorerTransferState.Failed : ExplorerTransferState.WaitingForDevice,
                NextRetryAtUtc = exhausted ? null : now + backoff,
                LastError = exhausted ? (current.Attempts >= MaxTotalAttempts ? "retry_limit_reached" : "no_progress_retry_limit") : reason,
                UpdatedAtUtc = now
            };
            _transfers[transferId] = updated;
            PersistLocked();
            if (updated.BatchId is not null) RefreshBatchState(updated.BatchId);
            return updated;
        }
    }

    public void MarkPublishing(string transferId, bool replaceMutationSent = false)
    {
        lock (_lock)
        {
            if (!_transfers.TryGetValue(transferId, out var current)) return;
            _transfers[transferId] = current with
            {
                State = ExplorerTransferState.Publishing,
                ReplaceMutationSent = current.ReplaceMutationSent || replaceMutationSent,
                UpdatedAtUtc = _time.GetUtcNow()
            };
            PersistLocked();
        }
    }

    public void MarkCompleted(string transferId, bool publicationConfirmed, bool deliveredToExplorer, string? stagingPath = null, string? sha256 = null)
    {
        lock (_lock)
        {
            if (!_transfers.TryGetValue(transferId, out var current)) return;
            _transfers[transferId] = current with
            {
                State = ExplorerTransferState.Completed,
                ConfirmedOffset = current.SizeBytes,
                Sha256 = sha256 ?? current.Sha256,
                PrefixSha256 = sha256 ?? current.Sha256 ?? current.PrefixSha256,
                StagingPath = stagingPath ?? current.StagingPath,
                PublicationConfirmed = publicationConfirmed,
                DeliveredToExplorer = deliveredToExplorer,
                NextRetryAtUtc = null,
                LastError = null,
                UpdatedAtUtc = _time.GetUtcNow()
            };
            PersistLocked();
            if (current.BatchId is not null) RefreshBatchState(current.BatchId);
        }
    }

    public void MarkDelivered(string transferId)
    {
        lock (_lock)
        {
            if (!_transfers.TryGetValue(transferId, out var current)) return;
            _transfers[transferId] = current with
            {
                DeliveredToExplorer = true,
                StagingPath = null,
                UpdatedAtUtc = _time.GetUtcNow()
            };
            PersistLocked();
            if (current.BatchId is not null) RefreshBatchState(current.BatchId);
        }
    }

    public void MarkFailed(string transferId, string reason)
    {
        lock (_lock)
        {
            if (!_transfers.TryGetValue(transferId, out var current)) return;
            if (current.State == ExplorerTransferState.Completed) return;
            _transfers[transferId] = current with
            {
                State = ExplorerTransferState.Failed,
                NextRetryAtUtc = null,
                LastError = reason,
                UpdatedAtUtc = _time.GetUtcNow()
            };
            PersistLocked();
            if (current.BatchId is not null) RefreshBatchState(current.BatchId);
        }
    }

    public void MarkCancelled(string transferId, string reason = "cancelled")
    {
        lock (_lock)
        {
            if (!_transfers.TryGetValue(transferId, out var current)) return;
            if (current.State == ExplorerTransferState.Completed) return;
            _transfers[transferId] = current with
            {
                State = ExplorerTransferState.Cancelled,
                NextRetryAtUtc = null,
                LastError = reason,
                UpdatedAtUtc = _time.GetUtcNow()
            };
            PersistLocked();
            if (current.BatchId is not null) RefreshBatchState(current.BatchId);
        }
    }

    public void PauseActiveTransfersForSuspendOrShutdown(string reason)
    {
        lock (_lock)
        {
            bool changed = false;
            var now = _time.GetUtcNow();
            foreach (var key in _transfers.Keys.ToList())
            {
                var t = _transfers[key];
                if (t.State == ExplorerTransferState.Active)
                {
                    _transfers[key] = t with
                    {
                        State = ExplorerTransferState.WaitingForDevice,
                        NextRetryAtUtc = null,
                        LastError = reason,
                        UpdatedAtUtc = now
                    };
                    changed = true;
                }
            }
            foreach (var key in _batches.Keys.ToList())
            {
                var b = _batches[key];
                if (b.State == ExplorerTransferState.Active)
                {
                    _batches[key] = b with { State = ExplorerTransferState.WaitingForDevice, UpdatedAtUtc = now };
                    changed = true;
                }
            }
            if (changed) PersistLocked();
        }
    }

    public IReadOnlyList<ExplorerTransferRecord> PruneExpired(IReadOnlySet<string> activeTransferIds, TimeSpan? retention = null)
    {
        var ttl = retention ?? DefaultRetention;
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            var removed = new List<ExplorerTransferRecord>();
            foreach (var record in _transfers.Values.ToList())
            {
                if (activeTransferIds.Contains(record.TransferId) ||
                    record.State == ExplorerTransferState.Publishing)
                    continue;
                if (now - record.UpdatedAtUtc > ttl)
                {
                    _transfers.Remove(record.TransferId);
                    removed.Add(record);
                }
            }
            var activeBatchIds = _transfers.Values
                .Where(t => t.BatchId is not null)
                .Select(t => t.BatchId!)
                .ToHashSet(StringComparer.Ordinal);
            bool batchChanged = false;
            foreach (var batch in _batches.Values.ToList())
            {
                if (!activeBatchIds.Contains(batch.BatchId) && now - batch.UpdatedAtUtc > ttl)
                {
                    _batches.Remove(batch.BatchId);
                    batchChanged = true;
                }
            }
            if (removed.Count > 0 || batchChanged) PersistLocked();
            return removed;
        }
    }

    public IReadOnlyList<ExplorerTransferRecord> RemoveForPeer(string peerId, IReadOnlySet<string> activeTransferIds)
    {
        lock (_lock)
        {
            var removed = _transfers.Values
                .Where(t => t.PeerId == peerId &&
                            !activeTransferIds.Contains(t.TransferId) &&
                            t.State != ExplorerTransferState.Publishing)
                .ToList();
            foreach (var r in removed) _transfers.Remove(r.TransferId);
            bool batchRemoved = false;
            foreach (var b in _batches.Values.Where(b => b.PeerId == peerId).ToList())
            {
                _batches.Remove(b.BatchId);
                batchRemoved = true;
            }
            if (removed.Count > 0 || batchRemoved) PersistLocked();
            return removed;
        }
    }

    public async Task<(string RetainedPath, long SizeBytes, string Sha256)> RetainSourceAsync(
        FileStream source,
        string transferId,
        CancellationToken ct)
    {
        long length = source.Length;
        EnsureFreeSpace(_stagingDirectory, length + 16L * 1024 * 1024);
        string finalPath = Path.Combine(_stagingDirectory, $"{transferId}.src");
        string tmpPath = finalPath + ".tmp";
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var dst = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, false))
            {
                var buffer = new byte[1024 * 1024];
                long position = 0;
                while (position < length)
                {
                    ct.ThrowIfCancellationRequested();
                    int read = await RandomAccess.ReadAsync(source.SafeFileHandle,
                        buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - position)), position, ct).ConfigureAwait(false);
                    if (read == 0) throw new EndOfStreamException("Source file shrank while staging");
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    sha.AppendData(buffer, 0, read);
                    position += read;
                }
                dst.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(tmpPath, finalPath, overwrite: true);
            string digest = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            return (finalPath, length, digest);
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }
    }

    public static void EnsureFreeSpace(string directory, long requiredBytes)
    {
        if (requiredBytes <= 0) return;
        var root = Path.GetPathRoot(Path.GetFullPath(directory));
        if (string.IsNullOrEmpty(root)) return;
        var free = new DriveInfo(root).AvailableFreeSpace;
        if (free < requiredBytes)
            throw new IOException("Insufficient disk space");
    }

    public static string NormalizeRelativePath(string path) =>
        path.Replace('\\', '/').Trim('/');

    private void LoadAndRecoverAfterRestart()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_path)) return;
                var json = File.ReadAllText(_path);
                var snapshot = JsonSerializer.Deserialize<ExplorerTransferJournalSnapshot>(json, JsonOptions);
                if (snapshot is null) return;
                bool recovered = false;
                var now = _time.GetUtcNow();
                _transfers = new Dictionary<string, ExplorerTransferRecord>(StringComparer.Ordinal);
                foreach (var raw in snapshot.Transfers.Where(t => !string.IsNullOrEmpty(t.TransferId)))
                {
                    var item = raw;
                    if (item.State == ExplorerTransferState.Active)
                    {
                        item = item with
                        {
                            State = ExplorerTransferState.WaitingForDevice,
                            NextRetryAtUtc = null,
                            LastError = "process_restarted",
                            UpdatedAtUtc = now
                        };
                        recovered = true;
                    }
                    _transfers[item.TransferId] = item;
                }
                _batches = new Dictionary<string, ExplorerFolderBatch>(StringComparer.Ordinal);
                foreach (var raw in snapshot.Batches.Where(b => !string.IsNullOrEmpty(b.BatchId)))
                {
                    var item = raw;
                    if (item.State == ExplorerTransferState.Active)
                    {
                        item = item with { State = ExplorerTransferState.WaitingForDevice, UpdatedAtUtc = now };
                        recovered = true;
                    }
                    _batches[item.BatchId] = item;
                }
                if (recovered) PersistLocked();
            }
            catch
            {
                _transfers = new(StringComparer.Ordinal);
                _batches = new(StringComparer.Ordinal);
            }
        }
    }

    private void PersistLocked()
    {
        var tmp = _path + ".tmp";
        var snapshot = new ExplorerTransferJournalSnapshot
        {
            SchemaVersion = 1,
            Transfers = _transfers.Values.ToList(),
            Batches = _batches.Values.ToList()
        };
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(snapshot, JsonOptions));
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, _path, overwrite: true);
    }
}
