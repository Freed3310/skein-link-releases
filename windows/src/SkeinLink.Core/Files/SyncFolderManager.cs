using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using SkeinLink.Core.Protocol;

namespace SkeinLink.Core.Files;

public static class SyncFolderConstants
{
    public const string PackageMime = "application/x-skein-folder-sync";
    public const string PackageExtension = ".skeinsync";
    public const string TrashFolderName = ".Skein Link Trash";
    public const string ManifestEntryName = "manifest.cbor";
    public const int MaxEntriesPerBatch = 100;
    public const int MaxFiles = 10_000;
    public const int MaxDepth = 32;
    public const int MaxPathLength = 1_024;
    public const int MaxManifestBytes = 2 * 1024 * 1024;
    public const long MaxPackageBytes = 2L * 1024 * 1024 * 1024;
}

public sealed record PreparedSyncFolderPackage(string PackagePath, Message.SyncFolderBatch Manifest);

public sealed class SyncFolderManager
{
    private sealed record PendingDocument(string TransferId, List<SyncFolderEntry> Entries);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _lock = new();
    private readonly string _root;
    private readonly string _baselinePath;
    private readonly string _pendingPath;
    private readonly string _appliedPath;
    private readonly string _outgoingDir;
    private readonly Func<DateTimeOffset> _utcNow;

    private Dictionary<string, SyncFolderEntry>? _cachedBaseline;
    private PendingDocument? _cachedPending;
    private bool _pendingLoaded;
    private long _generation;

    public bool IsSyncing { get; private set; }
    public int PendingChanges { get; private set; }
    public DateTimeOffset? LastSyncedAt { get; private set; }
    public string? LastError { get; private set; }
    public long CurrentGeneration { get { lock (_lock) return _generation; } }
    public bool HasPendingOutgoing { get { lock (_lock) return LoadPendingLocked() is not null; } }
    public string? PendingTransferId { get { lock (_lock) return LoadPendingLocked()?.TransferId; } }

    public event Action? StateChanged;

    public SyncFolderManager(string storageDirectory, Func<DateTimeOffset>? utcNow = null)
    {
        _root = Path.Combine(storageDirectory, "SyncFolder");
        _baselinePath = Path.Combine(_root, "baseline.json");
        _pendingPath = Path.Combine(_root, "pending.json");
        _appliedPath = Path.Combine(_root, "applied.json");
        _outgoingDir = Path.Combine(_root, "outgoing");
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        Directory.CreateDirectory(_outgoingDir);
        PendingChanges = LoadPendingLocked()?.Entries.Count ?? 0;
    }

    public long InvalidateFolder()
    {
        lock (_lock) return ++_generation;
    }

    public string? ResetForFolderChange()
    {
        string? pendingId;
        lock (_lock)
        {
            _generation++;
            pendingId = LoadPendingLocked()?.TransferId;
            _cachedBaseline = null;
            _cachedPending = null;
            _pendingLoaded = false;
            TryDelete(_baselinePath);
            TryDelete(_pendingPath);
            TryDelete(_appliedPath);
            if (Directory.Exists(_outgoingDir))
            {
                try { Directory.Delete(_outgoingDir, recursive: true); } catch { }
            }
            Directory.CreateDirectory(_outgoingDir);
            IsSyncing = false;
            PendingChanges = 0;
            LastError = null;
        }
        RaiseStateChanged();
        return pendingId;
    }

    public void DiscardPreparedPackage(string path) => TryDelete(path);

    public PreparedSyncFolderPackage? PreparePackage(string directoryPath, string originDeviceId)
    {
        lock (_lock)
        {
            if (LoadPendingLocked() is not null) return null;
            if (!Directory.Exists(directoryPath))
                throw new DirectoryNotFoundException("Synchronized folder is unavailable.");

            IsSyncing = true;
            LastError = null;
            RaiseStateChanged();

            try
            {
                var baseline = LoadBaselineLocked();
                var current = ScanDirectory(directoryPath, baseline);
                bool metadataChanged = false;
                var changes = new List<(SyncFolderEntry Entry, string? SourcePath)>();

                foreach (var relPath in current.Keys.OrderBy(k => k, StringComparer.Ordinal))
                {
                    var item = current[relPath];
                    if (baseline.TryGetValue(relPath, out var prev) && prev.Sha256 == item.Sha256)
                    {
                        if (prev.SizeBytes != item.SizeBytes || prev.ModifiedAt != item.ModifiedAt)
                        {
                            baseline[relPath] = prev with { SizeBytes = item.SizeBytes, ModifiedAt = item.ModifiedAt };
                            metadataChanged = true;
                        }
                        continue;
                    }
                    changes.Add((
                        new SyncFolderEntry(
                            relPath,
                            item.SizeBytes,
                            item.ModifiedAt,
                            item.Sha256,
                            baseline.GetValueOrDefault(relPath)?.Sha256,
                            Guid.NewGuid().ToString("D"),
                            Deleted: false),
                        Path.Combine(directoryPath, relPath.Replace('/', Path.DirectorySeparatorChar))));
                }

                long nowMs = _utcNow().ToUnixTimeMilliseconds();
                foreach (var relPath in baseline.Keys.OrderBy(k => k, StringComparer.Ordinal))
                {
                    if (current.ContainsKey(relPath)) continue;
                    var old = baseline[relPath];
                    if (old.Deleted) continue;
                    changes.Add((
                        new SyncFolderEntry(
                            relPath, 0, nowMs, null, old.Sha256, Guid.NewGuid().ToString("D"), Deleted: true),
                        null));
                }

                if (metadataChanged) PersistBaselineLocked(baseline);
                if (changes.Count == 0)
                {
                    IsSyncing = false;
                    PendingChanges = 0;
                    RaiseStateChanged();
                    return null;
                }

                var selected = changes.Take(SyncFolderConstants.MaxEntriesPerBatch).ToList();
                string batchId = Guid.NewGuid().ToString("D");
                var manifest = new Message.SyncFolderBatch(
                    batchId, originDeviceId, nowMs, selected.Select(s => s.Entry).ToList());
                string packagePath = Path.Combine(_outgoingDir, $"{batchId}{SyncFolderConstants.PackageExtension}");
                CreatePackage(manifest, selected.Select(s => s.SourcePath).ToList(), packagePath);

                IsSyncing = false;
                PendingChanges = selected.Count;
                RaiseStateChanged();
                return new PreparedSyncFolderPackage(packagePath, manifest);
            }
            catch (Exception ex)
            {
                IsSyncing = false;
                LastError = ex.Message;
                RaiseStateChanged();
                throw;
            }
        }
    }

    public void RecordOutgoing(string transferId, Message.SyncFolderBatch manifest)
    {
        lock (_lock)
        {
            var pending = new PendingDocument(transferId, manifest.Entries.ToList());
            PersistJson(_pendingPath, pending);
            _cachedPending = pending;
            _pendingLoaded = true;
            PendingChanges = pending.Entries.Count;
            IsSyncing = false;
            LastError = null;
        }
        RaiseStateChanged();
    }

    public void ApplyResult(string transferId, bool success, string? error)
    {
        bool changed = false;
        lock (_lock)
        {
            var pending = LoadPendingLocked();
            if (pending is null || pending.TransferId != transferId) return;
            if (success)
            {
                var baseline = LoadBaselineLocked();
                ApplyEntriesToBaseline(pending.Entries, baseline);
                PersistBaselineLocked(baseline);
                IsSyncing = false;
                PendingChanges = 0;
                LastSyncedAt = _utcNow();
                LastError = null;
            }
            else
            {
                IsSyncing = false;
                PendingChanges = 0;
                LastError = error ?? "sync_failed";
            }
            TryDelete(_pendingPath);
            _cachedPending = null;
            _pendingLoaded = true;
            changed = true;
        }
        if (changed) RaiseStateChanged();
    }

    public void ApplyPackage(string packagePath, string directoryPath, string peerName)
    {
        lock (_lock)
        {
            if (!Directory.Exists(directoryPath))
                throw new DirectoryNotFoundException("Synchronized folder is unavailable.");

            IsSyncing = true;
            LastError = null;
            RaiseStateChanged();

            string extractDir = Path.Combine(_root, $".{Guid.NewGuid():N}.extracted");
            try
            {
                SafeZipArchive.ExtractValidated(packagePath, extractDir, new ZipArchiveLimits(
                    MaximumEntries: SyncFolderConstants.MaxEntriesPerBatch + 1,
                    MaximumDepth: 2,
                    MaximumExpandedBytes: (ulong)SyncFolderConstants.MaxPackageBytes + (ulong)SyncFolderConstants.MaxManifestBytes,
                    MaximumEntryBytes: (ulong)SyncFolderConstants.MaxPackageBytes,
                    MaximumCompressionRatio: 1_000));

                string manifestPath = Path.Combine(extractDir, SyncFolderConstants.ManifestEntryName);
                var manifestInfo = new FileInfo(manifestPath);
                if (!manifestInfo.Exists || manifestInfo.Length == 0 || manifestInfo.Length > SyncFolderConstants.MaxManifestBytes)
                    throw new InvalidDataException("Invalid sync package manifest.");

                var decoded = MessageCodec.Decode(File.ReadAllBytes(manifestPath)) as Message.SyncFolderBatch
                    ?? throw new InvalidDataException("Sync package manifest is not sync_folder_batch.");

                ValidateManifest(decoded);

                var applied = LoadAppliedLocked();
                if (applied.Contains(decoded.BatchId, StringComparer.Ordinal))
                {
                    IsSyncing = false;
                    RaiseStateChanged();
                    return;
                }

                var expectedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { SyncFolderConstants.ManifestEntryName };
                int payloadIdx = 0;
                foreach (var entry in decoded.Entries)
                {
                    if (!entry.Deleted)
                    {
                        expectedFiles.Add($"payload/{payloadIdx}");
                        payloadIdx++;
                    }
                }
                var actualFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in Directory.EnumerateFiles(extractDir, "*", SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(extractDir, file).Replace('\\', '/');
                    actualFiles.Add(rel);
                }
                if (!actualFiles.SetEquals(expectedFiles))
                    throw new InvalidDataException("Sync package contains unexpected or missing payload entries.");

                var baseline = LoadBaselineLocked();
                payloadIdx = 0;
                foreach (var entry in decoded.Entries)
                {
                    string? payloadPath = null;
                    if (!entry.Deleted)
                    {
                        payloadPath = Path.Combine(extractDir, "payload", payloadIdx.ToString());
                        payloadIdx++;
                        var pInfo = new FileInfo(payloadPath);
                        if (!pInfo.Exists || pInfo.Length != entry.SizeBytes || ComputeSha256(payloadPath) != entry.Sha256)
                            throw new InvalidDataException($"Sync payload verification failed for '{entry.RelativePath}'.");
                    }

                    if (ApplyEntry(entry, payloadPath, directoryPath, peerName))
                    {
                        ApplyEntriesToBaseline([entry], baseline);
                    }
                }

                PersistBaselineLocked(baseline);
                applied.RemoveAll(id => id == decoded.BatchId);
                applied.Add(decoded.BatchId);
                if (applied.Count > 256) applied = applied.Skip(applied.Count - 256).ToList();
                PersistJson(_appliedPath, applied);

                IsSyncing = false;
                LastSyncedAt = _utcNow();
                LastError = null;
            }
            catch (Exception ex)
            {
                IsSyncing = false;
                LastError = ex.Message;
                throw;
            }
            finally
            {
                try { if (Directory.Exists(extractDir)) Directory.Delete(extractDir, recursive: true); } catch { }
                RaiseStateChanged();
            }
        }
    }

    public void ReportError(string error)
    {
        lock (_lock)
        {
            IsSyncing = false;
            LastError = error;
        }
        RaiseStateChanged();
    }

    private bool ApplyEntry(SyncFolderEntry entry, string? payloadPath, string rootDir, string peerName)
    {
        ValidateRelativePath(entry.RelativePath);
        string targetPath = Path.GetFullPath(Path.Combine(rootDir, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
        string rootPrefix = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!targetPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Sync path escapes synchronized folder.");

        string? parent = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

        bool exists = File.Exists(targetPath);
        if (Directory.Exists(targetPath))
            throw new InvalidDataException($"Path '{entry.RelativePath}' collides with an existing directory.");

        string? currentHash = exists ? ComputeSha256(targetPath) : null;
        if (entry.Deleted)
        {
            if (!exists) return true;
            if (currentHash != entry.BaseSha256) return false;
            MoveToTrash(targetPath, entry.RelativePath, rootDir);
            return true;
        }

        if (payloadPath is null || entry.Sha256 is null)
            throw new InvalidDataException("Missing payload for non-deleted sync entry.");

        if (currentHash == entry.Sha256) return true;

        if (exists && currentHash != entry.BaseSha256 && currentHash is not null)
        {
            bool incomingWins = string.CompareOrdinal(entry.Sha256, currentHash) > 0;
            string losingHash = incomingWins ? currentHash : entry.Sha256;
            string conflictPath = BuildConflictPath(targetPath, losingHash, peerName, entry.VersionId);
            if (!incomingWins)
            {
                AtomicCopy(payloadPath, conflictPath, entry.ModifiedAt, overwrite: false);
                return false;
            }
            AtomicCopy(targetPath, conflictPath, modifiedAtMs: null, overwrite: false);
        }

        AtomicCopy(payloadPath, targetPath, entry.ModifiedAt, overwrite: exists);
        return true;
    }

    private void MoveToTrash(string filePath, string relativePath, string rootDir)
    {
        string trashRoot = Path.Combine(rootDir, SyncFolderConstants.TrashFolderName);
        string stamp = _utcNow().ToString("yyyyMMdd-HHmmss");
        string dest = Path.Combine(trashRoot, stamp, relativePath.Replace('/', Path.DirectorySeparatorChar));
        string? parent = Path.GetDirectoryName(dest);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        if (File.Exists(dest))
        {
            string stem = Path.GetFileNameWithoutExtension(dest);
            string ext = Path.GetExtension(dest);
            dest = Path.Combine(parent ?? trashRoot, $"{stem}-{Guid.NewGuid():N}{ext}");
        }
        File.Move(filePath, dest);
    }

    private static string BuildConflictPath(string targetPath, string hash, string peerName, string versionId)
    {
        string dir = Path.GetDirectoryName(targetPath) ?? ".";
        string stem = Path.GetFileNameWithoutExtension(targetPath);
        string ext = Path.GetExtension(targetPath);
        string safePeer = FileTransferPathUtils.SanitizeFileName(string.IsNullOrWhiteSpace(peerName) ? "Android" : peerName);
        if (safePeer.Length > 24) safePeer = safePeer[..24];
        string shortVer = versionId.Length > 8 ? versionId[..8] : versionId;
        string shortHash = hash.Length > 6 ? hash[..6] : hash;
        return Path.Combine(dir, $"{stem} (conflict {safePeer} {shortVer}-{shortHash}){ext}");
    }

    private static void AtomicCopy(string sourcePath, string destinationPath, long? modifiedAtMs, bool overwrite)
    {
        string tmp = destinationPath + $".{Guid.NewGuid():N}.skeintmp";
        try
        {
            File.Copy(sourcePath, tmp, overwrite: true);
            File.Move(tmp, destinationPath, overwrite);
            if (modifiedAtMs.HasValue && modifiedAtMs.Value > 0)
            {
                try { File.SetLastWriteTimeUtc(destinationPath, DateTimeOffset.FromUnixTimeMilliseconds(modifiedAtMs.Value).UtcDateTime); }
                catch { }
            }
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    private void CreatePackage(Message.SyncFolderBatch manifest, IReadOnlyList<string?> sources, string targetPath)
    {
        string tmp = targetPath + ".tmp";
        TryDelete(tmp);
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
            {
                var manifestBytes = MessageCodec.Encode(manifest);
                var mEntry = zip.CreateEntry(SyncFolderConstants.ManifestEntryName, CompressionLevel.Optimal);
                using (var ms = mEntry.Open()) ms.Write(manifestBytes, 0, manifestBytes.Length);

                int payloadIdx = 0;
                foreach (var src in sources)
                {
                    if (src is null) continue;
                    var pEntry = zip.CreateEntry($"payload/{payloadIdx}", CompressionLevel.Optimal);
                    using (var dst = pEntry.Open())
                    using (var inStream = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        inStream.CopyTo(dst);
                    }
                    payloadIdx++;
                }
            }
            var info = new FileInfo(tmp);
            if (info.Length == 0 || info.Length > SyncFolderConstants.MaxPackageBytes)
                throw new InvalidDataException("Sync package exceeds size limits.");
            SafeZipArchive.Validate(tmp);
            File.Move(tmp, targetPath, overwrite: true);
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    private static Dictionary<string, SyncFolderEntry> ScanDirectory(string rootDir, Dictionary<string, SyncFolderEntry> baseline)
    {
        var result = new Dictionary<string, SyncFolderEntry>(StringComparer.Ordinal);
        void Walk(string dir, string prefix, int depth)
        {
            if (depth > SyncFolderConstants.MaxDepth)
                throw new InvalidDataException("Synchronized folder exceeds maximum depth.");

            foreach (var entryPath in Directory.EnumerateFileSystemEntries(dir))
            {
                string name = Path.GetFileName(entryPath);
                if (string.IsNullOrEmpty(prefix) && string.Equals(name, SyncFolderConstants.TrashFolderName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (name.EndsWith(".skeintmp", StringComparison.OrdinalIgnoreCase))
                    continue;

                var attrs = File.GetAttributes(entryPath);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                    continue; // Ignore symlinks/junctions.

                string rel = string.IsNullOrEmpty(prefix) ? name : $"{prefix}/{name}";
                ValidateRelativePath(rel);

                if ((attrs & FileAttributes.Directory) != 0)
                {
                    Walk(entryPath, rel, depth + 1);
                }
                else
                {
                    if (result.Count >= SyncFolderConstants.MaxFiles)
                        throw new InvalidDataException("Synchronized folder contains too many files.");
                    var info = new FileInfo(entryPath);
                    long modMs = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds();
                    string hash;
                    if (baseline.TryGetValue(rel, out var prev) &&
                        !prev.Deleted &&
                        prev.SizeBytes == info.Length &&
                        prev.ModifiedAt == modMs &&
                        prev.Sha256 is not null)
                    {
                        hash = prev.Sha256;
                    }
                    else
                    {
                        hash = ComputeSha256(entryPath);
                    }
                    result[rel] = new SyncFolderEntry(rel, info.Length, modMs, hash, null, "snapshot", Deleted: false);
                }
            }
        }
        Walk(rootDir, "", 0);
        return result;
    }

    private static void ValidateManifest(Message.SyncFolderBatch manifest)
    {
        if (!IsToken(manifest.BatchId) ||
            string.IsNullOrEmpty(manifest.OriginDeviceId) || manifest.OriginDeviceId.Length > 256 ||
            manifest.Entries.Count == 0 || manifest.Entries.Count > SyncFolderConstants.MaxEntriesPerBatch)
        {
            throw new InvalidDataException("Malformed sync batch manifest.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalPayload = 0;
        foreach (var entry in manifest.Entries)
        {
            ValidateRelativePath(entry.RelativePath);
            if (!seen.Add(entry.RelativePath) ||
                !IsToken(entry.VersionId) ||
                entry.SizeBytes < 0 || entry.ModifiedAt < 0 ||
                entry.Deleted != (entry.Sha256 is null) ||
                (entry.Deleted && entry.SizeBytes != 0) ||
                (entry.Sha256 is not null && !IsSha256(entry.Sha256)) ||
                (entry.BaseSha256 is not null && !IsSha256(entry.BaseSha256)))
            {
                throw new InvalidDataException($"Invalid sync entry '{entry.RelativePath}'.");
            }
            if (!entry.Deleted)
            {
                if (totalPayload > SyncFolderConstants.MaxPackageBytes - entry.SizeBytes)
                    throw new InvalidDataException("Sync batch exceeds maximum size.");
                totalPayload += entry.SizeBytes;
            }
        }
    }

    public static void ValidateRelativePath(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > SyncFolderConstants.MaxPathLength ||
            path.StartsWith('/') || path.Contains('\\') || path.Contains('\0') || path.Contains(':'))
        {
            throw new InvalidDataException($"Invalid sync relative path: '{path}'.");
        }
        var parts = path.Split('/');
        if (parts.Length > SyncFolderConstants.MaxDepth ||
            parts.Any(p => p.Length == 0 || p is "." or ".."))
        {
            throw new InvalidDataException($"Invalid sync relative path: '{path}'.");
        }
    }

    private static void ApplyEntriesToBaseline(IReadOnlyList<SyncFolderEntry> entries, Dictionary<string, SyncFolderEntry> baseline)
    {
        foreach (var entry in entries)
        {
            if (entry.Deleted) baseline.Remove(entry.RelativePath);
            else baseline[entry.RelativePath] = entry;
        }
    }

    private Dictionary<string, SyncFolderEntry> LoadBaselineLocked()
    {
        if (_cachedBaseline is not null) return new(_cachedBaseline, StringComparer.Ordinal);
        var loaded = ReadJson<List<SyncFolderEntry>>(_baselinePath) ?? [];
        _cachedBaseline = loaded.ToDictionary(e => e.RelativePath, e => e, StringComparer.Ordinal);
        return new(_cachedBaseline, StringComparer.Ordinal);
    }

    private void PersistBaselineLocked(Dictionary<string, SyncFolderEntry> baseline)
    {
        PersistJson(_baselinePath, baseline.Values.ToList());
        _cachedBaseline = new(baseline, StringComparer.Ordinal);
    }

    private PendingDocument? LoadPendingLocked()
    {
        if (_pendingLoaded) return _cachedPending;
        _cachedPending = ReadJson<PendingDocument>(_pendingPath);
        _pendingLoaded = true;
        return _cachedPending;
    }

    private List<string> LoadAppliedLocked() => ReadJson<List<string>>(_appliedPath) ?? [];

    private static T? ReadJson<T>(string path)
    {
        try
        {
            if (!File.Exists(path)) return default;
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions);
        }
        catch { return default; }
    }

    private static void PersistJson<T>(string path, T value)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, JsonOptions));
        File.Move(tmp, path, overwrite: true);
    }

    public static string ComputeSha256(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    private static bool IsToken(string s) => !string.IsNullOrEmpty(s) && s.Length <= 128 && !s.Any(char.IsControl);

    private static bool IsSha256(string s) =>
        s.Length == 64 && s.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private void RaiseStateChanged() => StateChanged?.Invoke();
}
