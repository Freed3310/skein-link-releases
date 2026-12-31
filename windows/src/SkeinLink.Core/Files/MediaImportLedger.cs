using System.Security.Cryptography;
using System.Text;
using SkeinLink.Core.Protocol;

namespace SkeinLink.Core.Files;

public sealed class MediaImportLedger
{
    private readonly object _lock = new();
    private readonly string _path;
    private readonly HashSet<string> _records = new(StringComparer.Ordinal);

    public MediaImportLedger(string storageDirectory)
    {
        var dir = Path.Combine(storageDirectory, "MediaImport");
        Directory.CreateDirectory(dir);
        _path = Path.Combine(dir, "imported.txt");
        Load();
    }

    public bool HasFailures
    {
        get { lock (_lock) return _records.Any(r => r.StartsWith("failed:", StringComparison.Ordinal)); }
    }

    public bool Contains(StorageEntry entry, string destinationDirectory, string peerId)
    {
        string key = BuildKey(entry, destinationDirectory, peerId);
        lock (_lock) return _records.Contains(key) || _records.Contains("failed:" + key);
    }

    public bool IsFailed(StorageEntry entry, string destinationDirectory, string peerId)
    {
        string key = BuildKey(entry, destinationDirectory, peerId);
        lock (_lock) return _records.Contains("failed:" + key);
    }

    public void Record(StorageEntry entry, string destinationDirectory, string peerId)
    {
        Append(BuildKey(entry, destinationDirectory, peerId));
    }

    public void RecordFailure(StorageEntry entry, string destinationDirectory, string peerId)
    {
        Append("failed:" + BuildKey(entry, destinationDirectory, peerId));
    }

    private void Append(string value)
    {
        lock (_lock)
        {
            if (_records.Contains(value)) return;
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            using var fs = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read);
            var bytes = Encoding.UTF8.GetBytes(value + "\n");
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(flushToDisk: true);
            _records.Add(value);
        }
    }

    private void Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_path)) return;
                foreach (var line in File.ReadAllLines(_path))
                {
                    var trimmed = line.Trim();
                    if (trimmed.Length > 0) _records.Add(trimmed);
                }
            }
            catch { }
        }
    }

    public static string BuildKey(StorageEntry entry, string destinationDirectory, string peerId)
    {
        string normalized = Path.GetFullPath(destinationDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string input = $"{peerId}|{normalized}|{entry.EntryId}|{entry.SizeBytes}|{entry.ModifiedAt}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
