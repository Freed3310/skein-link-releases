using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkeinLink.Core.Files;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum OutgoingOfferKind
{
    FileOffer,
    StorageUpload
}

public sealed record OutgoingFileOfferEntry
{
    public string TransferId { get; init; } = "";
    public string Token { get; init; } = "";
    public string FileName { get; init; } = "";
    public string MimeType { get; init; } = "application/octet-stream";
    public long SizeBytes { get; init; }
    public string Sha256 { get; init; } = "";
    public string RetainedPath { get; init; } = "";
    public string PeerName { get; init; } = "Android";
    public string? PeerId { get; init; }
    public OutgoingOfferKind Kind { get; init; } = OutgoingOfferKind.FileOffer;
    public string? RequestId { get; init; }
    public string? DestinationDirectoryId { get; init; }
    public bool UserPaused { get; init; }
    public bool RecordsHistory { get; init; } = true;
    public string? Failure { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public sealed class OutgoingFileOfferLedger
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _lock = new();
    private readonly string _indexPath;
    private readonly string _retainedDirectory;
    private Dictionary<string, OutgoingFileOfferEntry> _entries = new(StringComparer.Ordinal);

    public OutgoingFileOfferLedger(string storageDirectory)
    {
        Directory.CreateDirectory(storageDirectory);
        _indexPath = Path.Combine(storageDirectory, "outgoing-offers.json");
        _retainedDirectory = Path.Combine(storageDirectory, "outgoing-offers");
        Directory.CreateDirectory(_retainedDirectory);
        Load();
    }

    public IReadOnlyList<OutgoingFileOfferEntry> AllEntries()
    {
        lock (_lock) return _entries.Values.ToList();
    }

    public OutgoingFileOfferEntry? Get(string transferId)
    {
        lock (_lock) return _entries.GetValueOrDefault(transferId);
    }

    public OutgoingFileOfferEntry Retain(
        string sourcePath,
        string transferId,
        string token,
        string fileName,
        string mimeType,
        string peerName,
        string? peerId = null,
        bool recordsHistory = true,
        Action? checkCancelled = null)
    {
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("Selected file does not exist.", sourcePath);

        string retainedPath = Path.Combine(_retainedDirectory, $"{transferId}.bin");
        string tmpPath = retainedPath + ".tmp";
        long sizeBytes = 0;
        string sha256;

        try
        {
            using (var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var dst = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var buffer = new byte[1024 * 1024];
                int read;
                while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                {
                    checkCancelled?.Invoke();
                    dst.Write(buffer, 0, read);
                    sha.AppendData(buffer, 0, read);
                    sizeBytes += read;
                }
                dst.Flush(flushToDisk: true);
                sha256 = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            }
            checkCancelled?.Invoke();
            File.Move(tmpPath, retainedPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }

        var entry = new OutgoingFileOfferEntry
        {
            TransferId = transferId,
            Token = token,
            FileName = fileName,
            MimeType = mimeType,
            SizeBytes = sizeBytes,
            Sha256 = sha256,
            RetainedPath = retainedPath,
            PeerName = peerName,
            PeerId = peerId,
            Kind = OutgoingOfferKind.FileOffer,
            RecordsHistory = recordsHistory,
            CreatedAt = DateTimeOffset.UtcNow
        };

        lock (_lock)
        {
            _entries[transferId] = entry;
            PersistLocked();
        }
        return entry;
    }

    public OutgoingFileOfferEntry BindStorageUpload(
        string transferId,
        string requestId,
        string destinationDirectoryId)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(transferId, out var existing))
                throw new InvalidOperationException($"Outgoing offer '{transferId}' not found.");
            var updated = existing with
            {
                Kind = OutgoingOfferKind.StorageUpload,
                RequestId = requestId,
                DestinationDirectoryId = destinationDirectoryId
            };
            _entries[transferId] = updated;
            PersistLocked();
            return updated;
        }
    }

    public void SetPaused(string transferId, bool paused)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(transferId, out var existing)) return;
            _entries[transferId] = existing with { UserPaused = paused };
            PersistLocked();
        }
    }

    public void SetFailure(string transferId, string? error)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(transferId, out var existing)) return;
            _entries[transferId] = existing with
            {
                Failure = error,
                UserPaused = error is not null || existing.UserPaused
            };
            PersistLocked();
        }
    }

    public void ClearFailureAndResume(string transferId)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(transferId, out var existing)) return;
            _entries[transferId] = existing with { Failure = null, UserPaused = false };
            PersistLocked();
        }
    }

    public bool Remove(string transferId)
    {
        string? retainedPath = null;
        bool removed;
        lock (_lock)
        {
            if (_entries.TryGetValue(transferId, out var existing))
                retainedPath = existing.RetainedPath;
            removed = _entries.Remove(transferId);
            if (removed) PersistLocked();
        }
        if (!string.IsNullOrEmpty(retainedPath))
        {
            try { if (File.Exists(retainedPath)) File.Delete(retainedPath); } catch { }
        }
        return removed;
    }

    private void Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_indexPath)) return;
                var json = File.ReadAllText(_indexPath);
                var list = JsonSerializer.Deserialize<List<OutgoingFileOfferEntry>>(json, JsonOptions);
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
        var tmp = _indexPath + ".tmp";
        var json = JsonSerializer.Serialize(_entries.Values.ToList(), JsonOptions);
        File.WriteAllText(tmp, json);
        File.Move(tmp, _indexPath, overwrite: true);
    }
}
