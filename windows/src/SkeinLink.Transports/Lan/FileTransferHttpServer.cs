using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using SkeinLink.Core.Files;
using SkeinLink.Core.Pairing;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows;
using SkeinLink.Platform.Windows.Security;

namespace SkeinLink.Transports.Lan;

public sealed class FileTransferHttpServer : IDisposable
{
    private const int ChunkSize = 1024 * 1024;
    private const long CheckpointIntervalBytes = 4L * 1024 * 1024;
    private const int MaxHeaderBytes = 64 * 1024;
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(15);
    private static readonly string EmptySha256 = Convert.ToHexString(SHA256.HashData([])).ToLowerInvariant();

    private sealed record PendingDownload(
        string TransferId,
        string Token,
        string FilePath,
        string FileName,
        string MimeType,
        long SizeBytes,
        string Sha256,
        bool IsStaged = false,
        string? RequestId = null,
        DateTimeOffset? ExpiresAt = null,
        FileStream? ExplorerSource = null,
        CancellationToken Lifetime = default,
        bool IsExplorerRetained = false);

    private sealed record ExpectedBrowserUpload(
        string RequestId,
        string TransferId,
        string FileName,
        long SizeBytes,
        bool IsDirectory,
        BrowserUploadPurpose Purpose,
        DateTimeOffset CreatedAt,
        string? PeerId = null,
        string? SourcePath = null,
        long? SourceModifiedAt = null);

    private sealed record PartialUpload(
        string TemporaryPath,
        string DestinationPath,
        string FileName,
        string MimeType,
        long TotalBytes,
        string Sha256,
        bool IsFolderArchive,
        BrowserUploadPurpose Purpose,
        string? BrowserRequestId,
        string OwnerGeneration);

    private sealed record CompletedUpload(
        string FileName,
        long TotalBytes,
        string Sha256,
        DateTimeOffset CompletedAt);

    private sealed class TransferControl
    {
        private volatile bool _paused;
        private volatile bool _cancelled;
        public bool IsPaused => _paused;
        public bool IsCancelled => _cancelled;
        public void Pause() => _paused = true;
        public void Resume() => _paused = false;
        public void Cancel() { _cancelled = true; _paused = false; }
    }

    private sealed class HttpRequest
    {
        public string Method { get; init; } = "";
        public string Path { get; init; } = "";
        public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public byte[] InitialBody { get; init; } = [];
    }

    private readonly WindowsTlsIdentity _tlsIdentity;
    private readonly EnrollmentStore _enrollmentStore;
    private readonly FileTransferStore _store;
    private readonly FileTransferLedger _uploadLedger;
    private readonly OutgoingFileOfferLedger _outgoingLedger;
    private readonly Func<string> _getReceiveDirectory;
    private readonly string _dataDirectory;
    private readonly string _previewCacheDirectory;
    private readonly string _mediaStagingDirectory;
    private readonly Func<string> _getPeerName;
    private readonly string _logPath;

    private readonly object _lock = new();
    private readonly Dictionary<string, PendingDownload> _pendingDownloads = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ExpectedBrowserUpload> _expectedUploads = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TransferControl> _controls = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TcpClient> _activeConnections = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _partialTempPaths = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PartialUpload> _partialUploads = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CompletedUpload> _completedUploads = new(StringComparer.Ordinal);
    private readonly HashSet<string> _cancelledTransferIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Guid> _uploadReservations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _activeUploadActivityUtc = new(StringComparer.Ordinal);
    private readonly object _logLock = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;

    public int ListeningPort { get; private set; }

    public Action<string>? OnError { get; set; }
    public Action<string, string>? OnBrowserPreviewReady { get; set; }
    public Action<string, string>? OnBrowserPreviewFailed { get; set; }
    public Action<string>? OnSyncFolderPackageReady { get; set; }
    internal readonly System.Collections.Concurrent.ConcurrentDictionary<string, Action<long>> ExplorerProgress = new();
    internal readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long RequestOffset, long SentBytes)> ExplorerGetProgress = new(StringComparer.Ordinal);
    public Action<string, string>? OnExplorerReady { get; set; }
    public Action<string, string>? OnMediaImportReady { get; set; }

    public FileTransferHttpServer(
        WindowsTlsIdentity tlsIdentity,
        EnrollmentStore enrollmentStore,
        FileTransferStore store,
        string dataDirectory,
        Func<string> getReceiveDirectory,
        Func<string> getPeerName)
    {
        _tlsIdentity = tlsIdentity;
        _enrollmentStore = enrollmentStore;
        _store = store;
        _dataDirectory = dataDirectory;
        _getReceiveDirectory = getReceiveDirectory;
        _getPeerName = getPeerName;
        _uploadLedger = new FileTransferLedger(dataDirectory);
        _outgoingLedger = new OutgoingFileOfferLedger(dataDirectory);
        _previewCacheDirectory = Path.Combine(dataDirectory, "PreviewCache");
        _mediaStagingDirectory = Path.Combine(dataDirectory, "MediaImport", "Staging");
        _logPath = Path.Combine(dataDirectory, "files.log");
        Directory.CreateDirectory(_previewCacheDirectory);
        Directory.CreateDirectory(_mediaStagingDirectory);
        RestoreUploadLedger();
        RestoreOutgoingLedger();
    }

    public void Start(int port = ProtocolConstants.FileServerPort)
    {
        if (_listener is not null) return;
        _cts = new CancellationTokenSource();
        var listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        _listener = listener;
        ListeningPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        Log($"FileTransferHttpServer listening on 0.0.0.0:{ListeningPort}");
        _ = Task.Run(() => AcceptLoopAsync(listener, _cts.Token));
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _listener?.Stop(); } catch { }
        _listener = null;
        ListeningPort = 0;
        InterruptActiveTransfers();
        _cts?.Dispose();
        _cts = null;
        Log("FileTransferHttpServer stopped");
    }

    public void ReplayPendingSyncPackages()
    {
        var pending = _uploadLedger.AllEntries()
            .Where(e => e.State == FileTransferLedgerState.Publishing && e.Purpose == BrowserUploadPurpose.Sync)
            .ToList();
        if (pending.Count == 0) return;
        _ = Task.Run(() =>
        {
            foreach (var entry in pending) RecoverPublishingUpload(entry);
        });
    }

    public void ExpectBrowserUpload(
        string requestId,
        string transferId,
        string fileName,
        long sizeBytes,
        bool isDirectory,
        BrowserUploadPurpose purpose = BrowserUploadPurpose.Download,
        string? peerId = null,
        string? sourcePath = null,
        long? sourceModifiedAt = null)
    {
        lock (_lock)
        {
            var cutoff = DateTimeOffset.UtcNow.AddMinutes(-10);
            foreach (var key in _expectedUploads.Where(kv => kv.Value.CreatedAt < cutoff).Select(kv => kv.Key).ToList())
                _expectedUploads.Remove(key);

            _expectedUploads[transferId] = new ExpectedBrowserUpload(
                requestId, transferId, FileTransferPathUtils.SanitizeFileName(fileName),
                sizeBytes, isDirectory, purpose, DateTimeOffset.UtcNow, peerId, sourcePath, sourceModifiedAt);
        }
    }

    public void CancelExpectedBrowserUpload(string transferId)
    {
        lock (_lock) _expectedUploads.Remove(transferId);
    }

    public DateTimeOffset? GetBrowserUploadLastActivity(string transferId) =>
        _uploadLedger.Get(transferId)?.UpdatedAtUtc;

    public bool IsUploadActive(string transferId, TimeSpan maxIdle)
    {
        lock (_lock)
        {
            return _activeUploadActivityUtc.TryGetValue(transferId, out var last)
                && (DateTimeOffset.UtcNow - last) <= maxIdle;
        }
    }

    public Message.FileOffer OfferFile(
        string sourcePath,
        string peerName,
        string? peerId = null,
        string? mimeTypeOverride = null,
        bool recordsHistory = true,
        string? overrideTransferId = null)
    {
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("The selected file is not readable.", sourcePath);

        string transferId = overrideTransferId ?? Guid.NewGuid().ToString("D");
        string token = Guid.NewGuid().ToString("D");
        string fileName = FileTransferPathUtils.SanitizeFileName(Path.GetFileName(sourcePath));
        string mimeType = mimeTypeOverride ?? FileTransferPathUtils.GuessMimeType(sourcePath);
        long sizeBytes = new FileInfo(sourcePath).Length;
        var control = new TransferControl();

        lock (_lock) _controls[transferId] = control;
        if (recordsHistory)
        {
            _store.Begin(new FileTransferItem
            {
                Id = transferId,
                FileName = fileName,
                MimeType = mimeType,
                SizeBytes = sizeBytes,
                Direction = FileTransferDirection.Sent,
                PeerName = peerName,
                Progress = 0,
                State = FileTransferState.Preparing,
                Timestamp = DateTimeOffset.UtcNow,
                LocalPath = sourcePath
            });
        }

        OutgoingFileOfferEntry durable;
        try
        {
            durable = _outgoingLedger.Retain(
                sourcePath, transferId, token, fileName, mimeType, peerName, peerId, recordsHistory,
                () => { if (control.IsCancelled) throw new OperationCanceledException(); });
        }
        catch (Exception ex)
        {
            lock (_lock) _controls.Remove(transferId);
            if (recordsHistory) _store.Fail(transferId, ex.Message);
            throw;
        }

        lock (_lock)
        {
            _pendingDownloads[token] = new PendingDownload(
                durable.TransferId, durable.Token, durable.RetainedPath,
                durable.FileName, durable.MimeType, durable.SizeBytes, durable.Sha256);
            _controls[transferId] = control;
        }

        if (recordsHistory)
        {
            _store.Begin(new FileTransferItem
            {
                Id = transferId,
                FileName = fileName,
                MimeType = mimeType,
                SizeBytes = durable.SizeBytes,
                Direction = FileTransferDirection.Sent,
                PeerName = peerName,
                Progress = 0,
                State = FileTransferState.Waiting,
                Timestamp = DateTimeOffset.UtcNow,
                LocalPath = sourcePath,
                RetainedBytes = durable.SizeBytes
            });
        }

        int port = ListeningPort > 0 ? ListeningPort : ProtocolConstants.FileServerPort;
        return new Message.FileOffer(transferId, fileName, mimeType, durable.SizeBytes, token, port);
    }

    public (string Token, string FileName, string MimeType, long SizeBytes, string Sha256) StageDownload(string sourcePath, string? requestId = null)
    {
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("The selected file is not readable.", sourcePath);

        string token = Guid.NewGuid().ToString("D");
        string transferId = $"staged:{token}";
        string fileName = FileTransferPathUtils.SanitizeFileName(Path.GetFileName(sourcePath));
        string mimeType = FileTransferPathUtils.GuessMimeType(sourcePath);
        long sizeBytes = new FileInfo(sourcePath).Length;
        string sha256 = SyncFolderManager.ComputeSha256(sourcePath);

        lock (_lock)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var expired in _pendingDownloads.Values.Where(p => p.ExpiresAt <= now).ToArray())
                _pendingDownloads.Remove(expired.Token);
            _pendingDownloads[token] = new PendingDownload(
                transferId, token, sourcePath, fileName, mimeType, sizeBytes, sha256,
                IsStaged: true, RequestId: requestId, ExpiresAt: now.AddMinutes(15));
        }
        return (token, fileName, mimeType, sizeBytes, sha256);
    }

    internal void ReleaseStagedDownload(string requestId)
    {
        lock (_lock)
        {
            var pending = _pendingDownloads.Values.FirstOrDefault(p => p.IsStaged && p.RequestId == requestId);
            if (pending is not null) _pendingDownloads.Remove(pending.Token);
        }
    }

    internal static string NewExplorerRequestId() => $"explorer-{Guid.NewGuid():N}";

    internal Message.StorageUploadRequest StageExplorer(
        FileStream source, string destination, string id, string hash, CancellationToken ct, string? stagingName = null)
    {
        string name = stagingName ?? Path.GetFileName(source.Name);
        if (FileTransferPathUtils.SanitizeFileName(name) != name) throw new IOException("Unsupported name");
        ct.ThrowIfCancellationRequested();
        string token = Guid.NewGuid().ToString();
        string mime = FileTransferPathUtils.GuessMimeType(name);
        lock (_lock)
            _pendingDownloads[token] = new PendingDownload(id, token, source.Name, name, mime,
                source.Length, hash, IsStaged: true, ExplorerSource: source, Lifetime: ct);
        return new Message.StorageUploadRequest(NewExplorerRequestId(), id, destination,
            name, mime, source.Length, token, ListeningPort);
    }

    internal static async Task<string> ExplorerPrefixAsync(FileStream source, long count, CancellationToken ct)
    {
        if (count == 0) return EmptySha256;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[ChunkSize];
        for (long position = 0; position < count;)
        {
            ct.ThrowIfCancellationRequested();
            int n = await RandomAccess.ReadAsync(source.SafeFileHandle,
                buffer.AsMemory(0, (int)Math.Min(count - position, buffer.Length)), position, ct);
            if (n == 0) throw new EndOfStreamException();
            sha.AppendData(buffer, 0, n);
            position += n;
        }
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    internal Message.StorageUploadRequest StageExplorerRetained(
        string retainedPath, string remoteName, string destination, string id, string expectedSha256, CancellationToken ct)
    {
        if (FileTransferPathUtils.SanitizeFileName(remoteName) != remoteName) throw new IOException("Unsupported name");
        ct.ThrowIfCancellationRequested();
        if (!File.Exists(retainedPath) || ExplorerTempCleanup.IsReparsePoint(retainedPath))
            throw new IOException("source_missing");
        long length = new FileInfo(retainedPath).Length;
        string actualSha = SyncFolderManager.ComputeSha256(retainedPath);
        if (!string.Equals(actualSha, expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new IOException("source_changed");
        ct.ThrowIfCancellationRequested();
        string token = Guid.NewGuid().ToString();
        string mime = FileTransferPathUtils.GuessMimeType(remoteName);
        lock (_lock)
            _pendingDownloads[token] = new PendingDownload(id, token, retainedPath, remoteName, mime,
                length, actualSha, IsStaged: true, Lifetime: ct, IsExplorerRetained: true);
        return new Message.StorageUploadRequest(NewExplorerRequestId(), id, destination,
            remoteName, mime, length, token, ListeningPort);
    }

    internal void InterruptExplorer(string id)
    {
        TcpClient? client;
        lock (_lock)
        {
            _expectedUploads.Remove(id);
            _activeConnections.Remove(id, out client);
        }
        client?.Dispose();
    }

    internal void PauseExplorer(string id)
    {
        TcpClient? client;
        lock (_lock)
        {
            _expectedUploads.Remove(id);
            if (_activeConnections.Remove(id, out client)) { }
        }
        try { client?.Dispose(); } catch { }
    }

    internal FileTransferLedgerEntry? GetUploadLedgerEntry(string transferId) => _uploadLedger.Get(transferId);

    internal bool TryVerifyExplorerPartial(
        string transferId,
        string expectedPeerId,
        out long confirmedOffset,
        out string prefixSha256,
        out string? error)
    {
        confirmedOffset = 0;
        prefixSha256 = EmptySha256;
        error = null;

        var entry = _uploadLedger.Get(transferId);
        if (entry is null) return true;
        if (entry.PeerId is not null && !string.Equals(entry.PeerId, expectedPeerId, StringComparison.Ordinal))
        {
            error = "peer_mismatch";
            return false;
        }
        if (entry.State == FileTransferLedgerState.Failed)
        {
            error = entry.LastError ?? entry.TerminalResult ?? "transfer_failed";
            return false;
        }
        if (entry.State == FileTransferLedgerState.Cancelled)
        {
            error = "cancelled";
            return false;
        }
        if (entry.State == FileTransferLedgerState.Publishing)
        {
            RecoverPublishingExplorerUpload(entry);
            entry = _uploadLedger.Get(transferId);
            if (entry?.State != FileTransferLedgerState.Completed)
            {
                error = "publication_recovery_failed";
                return false;
            }
            confirmedOffset = entry.TotalBytes;
            prefixSha256 = entry.Sha256;
            return true;
        }
        if (entry.State == FileTransferLedgerState.Completed)
        {
            confirmedOffset = entry.TotalBytes;
            prefixSha256 = entry.Sha256;
            return true;
        }

        if (entry.ConfirmedOffset == 0 && !File.Exists(entry.TemporaryPath))
            return true;
        if (!File.Exists(entry.TemporaryPath) || ExplorerTempCleanup.IsReparsePoint(entry.TemporaryPath))
        {
            FailCorruptedPartial(entry, "missing_partial");
            error = "missing_partial";
            return false;
        }
        var info = new FileInfo(entry.TemporaryPath);
        if (info.Length < entry.ConfirmedOffset)
        {
            FailCorruptedPartial(entry, "corrupted_partial");
            error = "corrupted_partial";
            return false;
        }
        if (info.Length > entry.ConfirmedOffset)
        {
            try
            {
                using var fs = new FileStream(entry.TemporaryPath, FileMode.Open, FileAccess.Write, FileShare.None);
                fs.SetLength(entry.ConfirmedOffset);
                fs.Flush(flushToDisk: true);
            }
            catch
            {
                FailCorruptedPartial(entry, "corrupted_partial");
                error = "corrupted_partial";
                return false;
            }
        }
        if (!StringComparer.OrdinalIgnoreCase.Equals(ComputePrefixSha256(entry.TemporaryPath, entry.ConfirmedOffset), entry.PrefixSha256))
        {
            FailCorruptedPartial(entry, "corrupted_partial");
            error = "corrupted_partial";
            return false;
        }
        lock (_lock)
        {
            if (!_partialUploads.ContainsKey(transferId))
            {
                _partialUploads[transferId] = new PartialUpload(
                    entry.TemporaryPath, entry.DestinationPath, entry.FileName, entry.MimeType,
                    entry.TotalBytes, entry.Sha256, entry.IsFolderArchive, entry.Purpose,
                    entry.BrowserRequestId, entry.OwnerGeneration);
            }
        }
        confirmedOffset = entry.ConfirmedOffset;
        prefixSha256 = entry.PrefixSha256;
        return true;
    }

    internal bool TryGetCompletedExplorerStage(
        string transferId,
        string expectedPeerId,
        long expectedSize,
        out string destinationPath,
        out string sha256)
    {
        destinationPath = "";
        sha256 = "";
        var entry = _uploadLedger.Get(transferId);
        if (entry is null || entry.Purpose != BrowserUploadPurpose.Explorer) return false;
        if (entry.PeerId is not null && !string.Equals(entry.PeerId, expectedPeerId, StringComparison.Ordinal)) return false;
        if (entry.State == FileTransferLedgerState.Publishing)
        {
            RecoverPublishingExplorerUpload(entry);
            entry = _uploadLedger.Get(transferId);
        }
        if (entry is not { State: FileTransferLedgerState.Completed } || entry.TotalBytes != expectedSize) return false;
        if (!File.Exists(entry.DestinationPath) || ExplorerTempCleanup.IsReparsePoint(entry.DestinationPath)) return false;
        if (new FileInfo(entry.DestinationPath).Length != expectedSize) return false;
        string actual = SyncFolderManager.ComputeSha256(entry.DestinationPath);
        if (!string.Equals(actual, entry.Sha256, StringComparison.OrdinalIgnoreCase)) return false;
        destinationPath = entry.DestinationPath;
        sha256 = actual;
        return true;
    }

    internal void ConsumeExplorerStage(string transferId, string path)
    {
        int ignored = 0;
        var reasons = new List<string>();
        string fullPreview = Path.GetFullPath(_previewCacheDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string fullPath = Path.GetFullPath(path);
        if (fullPath.StartsWith(fullPreview, StringComparison.OrdinalIgnoreCase))
        {
            ExplorerTempCleanup.TrySafeDeleteRegularFile(fullPath, reasons, ref ignored);
            ExplorerTempCleanup.TryDeleteEmptyDirectory(Path.GetDirectoryName(fullPath));
        }
    }

    internal TempCleanupReport RunTempCleanup(
        ExplorerTransferJournal journal,
        IReadOnlySet<string> externalActiveIds,
        string? activeExplorerFolder,
        Func<string, (bool RemovedRoot, int RetainedCount, string? Reason)>? cleanOldRoot,
        bool isStartup)
    {
        var active = new HashSet<string>(externalActiveIds, StringComparer.Ordinal);
        lock (_lock)
        {
            foreach (var id in _activeConnections.Keys) active.Add(id);
            foreach (var id in _uploadReservations.Keys) active.Add(id);
            foreach (var id in _expectedUploads.Keys) active.Add(id);
        }
        var report = ExplorerTempCleanup.Run(
            _dataDirectory,
            _uploadLedger,
            journal,
            active,
            activeExplorerFolder,
            cleanOldRoot,
            isStartup: isStartup);
        SyncInMemoryCachesWithLedger();
        return report;
    }

    internal void CleanupForUnpairedPeer(string peerId)
    {
        var active = new HashSet<string>(StringComparer.Ordinal);
        lock (_lock)
        {
            foreach (var id in _activeConnections.Keys) active.Add(id);
            foreach (var id in _uploadReservations.Keys) active.Add(id);
        }
        var removed = _uploadLedger.RemoveForPeer(peerId, active);
        int retained = 0;
        var reasons = new List<string>();
        string previewPrefix = Path.GetFullPath(_previewCacheDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var entry in removed)
        {
            if (!string.IsNullOrEmpty(entry.TemporaryPath) &&
                Path.GetFullPath(entry.TemporaryPath).StartsWith(previewPrefix, StringComparison.OrdinalIgnoreCase))
            {
                ExplorerTempCleanup.TrySafeDeleteRegularFile(entry.TemporaryPath, reasons, ref retained);
                ExplorerTempCleanup.TryDeleteEmptyDirectory(Path.GetDirectoryName(entry.TemporaryPath));
            }
            if (!string.IsNullOrEmpty(entry.DestinationPath) &&
                entry.Purpose is BrowserUploadPurpose.Explorer or BrowserUploadPurpose.Preview &&
                Path.GetFullPath(entry.DestinationPath).StartsWith(previewPrefix, StringComparison.OrdinalIgnoreCase))
            {
                ExplorerTempCleanup.TrySafeDeleteRegularFile(entry.DestinationPath, reasons, ref retained);
                ExplorerTempCleanup.TryDeleteEmptyDirectory(Path.GetDirectoryName(entry.DestinationPath));
            }
        }
        SyncInMemoryCachesWithLedger();
    }

    private void FailCorruptedPartial(FileTransferLedgerEntry entry, string reason)
    {
        lock (_lock)
        {
            _partialUploads.Remove(entry.TransferId);
            _partialTempPaths.Remove(entry.TransferId);
        }
        _uploadLedger.Terminate(entry.TransferId, FileTransferLedgerState.Failed, reason);
        int retained = 0;
        var reasons = new List<string>();
        if (!string.IsNullOrEmpty(entry.TemporaryPath))
        {
            ExplorerTempCleanup.TrySafeDeleteRegularFile(entry.TemporaryPath, reasons, ref retained);
            ExplorerTempCleanup.TryDeleteEmptyDirectory(Path.GetDirectoryName(entry.TemporaryPath));
        }
        Log($"Partial integrity failed ({entry.TransferId}): {reason}");
    }

    private void SyncInMemoryCachesWithLedger()
    {
        var current = _uploadLedger.AllEntries().ToDictionary(e => e.TransferId, StringComparer.Ordinal);
        lock (_lock)
        {
            foreach (var id in _partialUploads.Keys.ToList())
            {
                if (!current.TryGetValue(id, out var e) || e.State != FileTransferLedgerState.Partial)
                    _partialUploads.Remove(id);
            }
            foreach (var id in _completedUploads.Keys.ToList())
            {
                if (!current.TryGetValue(id, out var e) || e.State != FileTransferLedgerState.Completed)
                    _completedUploads.Remove(id);
            }
        }
    }

    internal bool TryTakeExplorerGetProgress(string transferId, out long requestOffset, out long sentBytes)
    {
        if (ExplorerGetProgress.TryRemove(transferId, out var info))
        {
            requestOffset = info.RequestOffset;
            sentBytes = info.SentBytes;
            return true;
        }
        requestOffset = 0;
        sentBytes = 0;
        return false;
    }

    internal void ReleaseExplorerOffer(Message.StorageUploadRequest request)
    {
        TcpClient? client;
        lock (_lock)
        {
            _pendingDownloads.Remove(request.DownloadToken);
            _activeConnections.Remove(request.TransferId, out client);
        }
        client?.Dispose();
    }

    public Message.StorageUploadRequest BindStorageUpload(
        string transferId,
        string requestId,
        string destinationDirectoryId)
    {
        var entry = _outgoingLedger.BindStorageUpload(transferId, requestId, destinationDirectoryId);
        return BuildMessage(entry) as Message.StorageUploadRequest
            ?? throw new InvalidOperationException("Failed to build storage_upload_request.");
    }

    public IReadOnlyList<Message> PendingOfferMessages(string? peerId = null)
    {
        int port = ListeningPort > 0 ? ListeningPort : ProtocolConstants.FileServerPort;
        var list = new List<Message>();
        foreach (var entry in _outgoingLedger.AllEntries())
        {
            if (entry.UserPaused) continue;
            if (entry.PeerId is not null && peerId is not null && entry.PeerId != peerId) continue;
            var msg = BuildMessage(entry, port);
            if (msg is not null) list.Add(msg);
        }
        return list;
    }

    public void FailOffer(string transferId) => _store.Waiting(transferId);

    public void ApplyResult(string transferId, bool success, string? error)
    {
        bool cancelled;
        lock (_lock) cancelled = _cancelledTransferIds.Remove(transferId);

        if (cancelled || error == "cancelled")
        {
            _store.Cancel(transferId);
        }
        else if (success)
        {
            _store.Complete(transferId);
        }
        else
        {
            string reason = error ?? "Android could not save the file";
            _store.Fail(transferId, reason);
            if (_outgoingLedger.Get(transferId) is { RecordsHistory: true })
            {
                _outgoingLedger.SetFailure(transferId, reason);
                lock (_lock)
                {
                    if (_controls.TryGetValue(transferId, out var c)) c.Pause();
                }
                return;
            }
        }

        lock (_lock)
        {
            foreach (var token in _pendingDownloads.Where(kv => kv.Value.TransferId == transferId).Select(kv => kv.Key).ToList())
                _pendingDownloads.Remove(token);
            _controls.Remove(transferId);
            _activeConnections.Remove(transferId);
        }
        _outgoingLedger.Remove(transferId);
        _store.ReleaseSource(transferId);
    }

    public void Pause(string transferId)
    {
        lock (_lock)
        {
            if (_controls.TryGetValue(transferId, out var c)) c.Pause();
        }
        _outgoingLedger.SetPaused(transferId, true);
        _store.Pause(transferId);
    }

    public Message? Resume(string transferId)
    {
        lock (_lock)
        {
            if (_controls.TryGetValue(transferId, out var c)) c.Resume();
        }
        _outgoingLedger.ClearFailureAndResume(transferId);
        _store.Resume(transferId);
        var entry = _outgoingLedger.Get(transferId);
        return entry is not null ? BuildMessage(entry, ListeningPort > 0 ? ListeningPort : ProtocolConstants.FileServerPort) : null;
    }

    public void Cancel(string transferId)
    {
        TcpClient? active = null;
        string? tempPath = null;
        lock (_lock)
        {
            _cancelledTransferIds.Add(transferId);
            if (_controls.TryGetValue(transferId, out var c)) c.Cancel();
            foreach (var token in _pendingDownloads.Where(kv => kv.Value.TransferId == transferId).Select(kv => kv.Key).ToList())
                _pendingDownloads.Remove(token);
            if (_activeConnections.Remove(transferId, out var conn)) active = conn;
            if (_partialUploads.Remove(transferId, out var partial)) tempPath = partial.TemporaryPath;
            else if (_partialTempPaths.Remove(transferId, out var p)) tempPath = p;
            _uploadReservations.Remove(transferId);
        }
        tempPath ??= _uploadLedger.Get(transferId)?.TemporaryPath;

        try { active?.Dispose(); } catch { }
        if (!string.IsNullOrEmpty(tempPath))
        {
            try { if (File.Exists(tempPath) && !ExplorerTempCleanup.IsReparsePoint(tempPath)) File.Delete(tempPath); } catch { }
            var dir = Path.GetDirectoryName(tempPath);
            if (!string.IsNullOrEmpty(dir) &&
                (Path.GetFullPath(dir).StartsWith(Path.GetFullPath(_previewCacheDirectory), StringComparison.OrdinalIgnoreCase) ||
                 Path.GetFullPath(dir).StartsWith(Path.GetFullPath(_mediaStagingDirectory), StringComparison.OrdinalIgnoreCase)))
            {
                ExplorerTempCleanup.TryDeleteEmptyDirectory(dir);
            }
        }
        _uploadLedger.Terminate(transferId, FileTransferLedgerState.Cancelled, "cancelled");
        _outgoingLedger.Remove(transferId);
        _store.Cancel(transferId);
        _store.ReleaseSource(transferId);
    }

    public void ClearFinishedHistory()
    {
        var finishedIds = _store.Items
            .Where(i => !i.State.IsUnfinished())
            .Select(i => i.Id)
            .ToHashSet(StringComparer.Ordinal);
        if (finishedIds.Count == 0) return;

        var removed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in finishedIds)
        {
            if (_outgoingLedger.Remove(id)) removed.Add(id);
        }

        lock (_lock)
        {
            foreach (var token in _pendingDownloads.Where(kv => removed.Contains(kv.Value.TransferId)).Select(kv => kv.Key).ToList())
                _pendingDownloads.Remove(token);
            foreach (var id in removed)
            {
                if (_controls.Remove(id, out var c)) c.Cancel();
                if (_activeConnections.Remove(id, out var conn))
                {
                    try { conn.Dispose(); } catch { }
                }
            }
        }
        _store.ClearFinished(finishedIds);
    }

    public void InterruptActiveTransfers()
    {
        List<TcpClient> conns;
        lock (_lock)
        {
            conns = _activeConnections.Values.ToList();
            _activeConnections.Clear();
        }
        foreach (var c in conns) { try { c.Dispose(); } catch { } }
    }

    public void DiscardPendingOutgoing()
    {
        var entries = _outgoingLedger.AllEntries();
        InterruptActiveTransfers();
        lock (_lock)
        {
            foreach (var c in _controls.Values) c.Cancel();
            _pendingDownloads.Clear();
            _controls.Clear();
        }
        foreach (var entry in entries)
        {
            _outgoingLedger.Remove(entry.TransferId);
            _store.Cancel(entry.TransferId);
            _store.ReleaseSource(entry.TransferId);
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }

            client.NoDelay = true;
            _ = Task.Run(() => HandleConnectionAsync(client, ct), ct);
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, CancellationToken ct)
    {
        using var _ = client;
        using var ssl = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);
        try
        {
            var authOptions = new SslServerAuthenticationOptions
            {
                ServerCertificateContext = _tlsIdentity.ServerCertificateContext,
                ClientCertificateRequired = true,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                {
                    if (certificate is null) return false;
                    using var remote = new X509Certificate2(certificate);
                    return _enrollmentStore.Allows(Fingerprint.Sha256(remote.RawData));
                }
            };
            using var hsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hsCts.CancelAfter(HandshakeTimeout);
            await ssl.AuthenticateAsServerAsync(authOptions, hsCts.Token).ConfigureAwait(false);

            var request = await ReadHttpRequestAsync(ssl, ct).ConfigureAwait(false);
            if (request is null) return;

            const string prefix = "/v1/files/";
            if (!request.Path.StartsWith(prefix, StringComparison.Ordinal))
            {
                await RespondAsync(ssl, "404 Not Found").ConfigureAwait(false);
                return;
            }
            string id = request.Path[prefix.Length..];
            if (string.IsNullOrEmpty(id) || id.Contains('/') || id.Contains('?'))
            {
                await RespondAsync(ssl, "400 Bad Request").ConfigureAwait(false);
                return;
            }

            switch (request.Method)
            {
                case "GET":
                    await HandleGetAsync(ssl, client, request, id, ct).ConfigureAwait(false);
                    break;
                case "HEAD":
                    await HandleHeadAsync(ssl, request, id).ConfigureAwait(false);
                    break;
                case "POST":
                    await HandlePostAsync(ssl, client, request, id, ct).ConfigureAwait(false);
                    break;
                default:
                    await RespondAsync(ssl, "405 Method Not Allowed").ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log($"File HTTP connection error: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private async Task<HttpRequest?> ReadHttpRequestAsync(SslStream ssl, CancellationToken ct)
    {
        var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];

        while (true)
        {
            int read = await ssl.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0) return null;
            buffer.Write(chunk, 0, read);

            var parsed = TryParseHttpRequest(buffer);
            if (parsed is not null) return parsed;

            if (buffer.Length > MaxHeaderBytes)
            {
                await RespondAsync(ssl, "431 Request Header Fields Too Large").ConfigureAwait(false);
                return null;
            }
        }
    }

    private static HttpRequest? TryParseHttpRequest(MemoryStream buffer)
    {
        if (!buffer.TryGetBuffer(out var seg)) return null;
        var span = seg.AsSpan(0, (int)buffer.Length);
        ReadOnlySpan<byte> sep = "\r\n\r\n"u8;
        int idx = span.IndexOf(sep);
        if (idx < 0) return null;

        string headerText = Encoding.UTF8.GetString(span[..idx]);
        var lines = headerText.Split("\r\n");
        if (lines.Length == 0) return null;
        var reqParts = lines[0].Split(' ', 3);
        if (reqParts.Length != 3) return null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }

        byte[] initialBody = span[(idx + 4)..].ToArray();
        return new HttpRequest
        {
            Method = reqParts[0],
            Path = reqParts[1],
            Headers = headers,
            InitialBody = initialBody
        };
    }

    private async Task HandleGetAsync(SslStream ssl, TcpClient client, HttpRequest req, string token, CancellationToken ct)
    {
        PendingDownload? pending;
        TransferControl? control;
        lock (_lock)
        {
            _pendingDownloads.TryGetValue(token, out pending);
            if (pending?.ExplorerSource != null || pending?.IsExplorerRetained == true) _pendingDownloads.Remove(token);
            if (pending?.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                _pendingDownloads.Remove(token);
                pending = null;
            }
            control = pending is not null ? _controls.GetValueOrDefault(pending.TransferId) : null;
        }
        if (pending is null)
        {
            await RespondAsync(ssl, "404 Not Found").ConfigureAwait(false);
            return;
        }
        if (!File.Exists(pending.FilePath))
        {
            await RespondAsync(ssl, "410 Gone").ConfigureAwait(false);
            return;
        }

        long offset = ParseRangeStart(req.Headers.GetValueOrDefault("range")) ?? 0;
        if (offset < 0 || offset > pending.SizeBytes)
        {
            await RespondAsync(ssl, "416 Range Not Satisfiable").ConfigureAwait(false);
            return;
        }

        string digest = pending.ExplorerSource != null ? pending.Sha256 : SyncFolderManager.ComputeSha256(pending.FilePath);
        if (digest != pending.Sha256)
        {
            await RespondAsync(ssl, "410 Gone").ConfigureAwait(false);
            return;
        }
        string prefixDigest = pending.ExplorerSource is { } explorer
            ? await ExplorerPrefixAsync(explorer, offset, pending.Lifetime)
            : ComputePrefixSha256(pending.FilePath, offset);

        lock (_lock)
        {
            if (pending.Lifetime.IsCancellationRequested) return;
            _activeConnections[pending.TransferId] = client;
        }
        if (!pending.IsStaged && control?.IsPaused != true) _store.Activate(pending.TransferId);

        string status = offset > 0 ? "206 Partial Content" : "200 OK";
        string contentRange = offset > 0 ? $"Content-Range: bytes {offset}-{pending.SizeBytes - 1}/{pending.SizeBytes}\r\n" : "";
        string header =
            $"HTTP/1.1 {status}\r\n" +
            $"Content-Type: {pending.MimeType}\r\n" +
            $"Content-Length: {pending.SizeBytes - offset}\r\n" +
            $"X-Skein-SHA256: {digest}\r\n" +
            $"X-Skein-Prefix-SHA256: {prefixDigest}\r\n" +
            contentRange +
            "Connection: close\r\n\r\n";
        await ssl.WriteAsync(Encoding.UTF8.GetBytes(header), ct).ConfigureAwait(false);
        await ssl.FlushAsync(ct).ConfigureAwait(false);

        if (pending.ExplorerSource != null || pending.IsExplorerRetained)
            Log($"Explorer GET id={pending.TransferId} offset={offset} total={pending.SizeBytes}");
        long sent = offset;
        var lastProgress = DateTimeOffset.MinValue;
        var buffer = new byte[ChunkSize];
        try
        {
            using var fs = pending.ExplorerSource == null
                ? new FileStream(pending.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
            fs?.Seek(offset, SeekOrigin.Begin);
            while (sent < pending.SizeBytes)
            {
                if (control?.IsCancelled == true || ct.IsCancellationRequested) break;
                if (control?.IsPaused == true)
                {
                    await Task.Delay(100, ct).ConfigureAwait(false);
                    continue;
                }
                int toRead = (int)Math.Min(buffer.Length, pending.SizeBytes - sent);
                pending.Lifetime.ThrowIfCancellationRequested();
                int read = pending.ExplorerSource is { } source
                    ? await RandomAccess.ReadAsync(source.SafeFileHandle, buffer.AsMemory(0, toRead), sent, pending.Lifetime)
                    : await fs!.ReadAsync(buffer.AsMemory(0, toRead), pending.Lifetime).ConfigureAwait(false);
                pending.Lifetime.ThrowIfCancellationRequested();
                if (read == 0) break;
                await ssl.WriteAsync(buffer.AsMemory(0, read), pending.Lifetime).ConfigureAwait(false);
                sent += read;

                var now = DateTimeOffset.UtcNow;
                if (sent == pending.SizeBytes || now - lastProgress >= ProgressInterval)
                {
                    lastProgress = now;
                    if (!pending.IsStaged) _store.Progress(pending.TransferId, (double)sent / Math.Max(1, pending.SizeBytes));
                }
            }
            await ssl.FlushAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            if (!pending.IsStaged) _store.Waiting(pending.TransferId);
        }
        finally
        {
            if (pending.ExplorerSource != null || pending.IsExplorerRetained)
            {
                ExplorerGetProgress[pending.TransferId] = (offset, sent - offset);
                Log($"Explorer GET done id={pending.TransferId} offset={offset} sent={sent} delta={sent - offset} total={pending.SizeBytes}");
            }
            lock (_lock)
            {
                if (_activeConnections.TryGetValue(pending.TransferId, out var c) && ReferenceEquals(c, client))
                    _activeConnections.Remove(pending.TransferId);
            }
        }
    }

    private async Task HandleHeadAsync(SslStream ssl, HttpRequest req, string transferId)
    {
        if (transferId.Length is 0 or > 128 ||
            !req.Headers.TryGetValue("x-skein-filename", out var encName) ||
            DecodeBase64UrlUtf8(encName) is not { } rawName ||
            !req.Headers.TryGetValue("x-skein-total-length", out var totalText) ||
            !long.TryParse(totalText, out long total) || total < 0 ||
            !req.Headers.TryGetValue("x-skein-sha256", out var sha256) || !IsSha256(sha256))
        {
            await RespondAsync(ssl, "400 Bad Request").ConfigureAwait(false);
            return;
        }

        string fileName = FileTransferPathUtils.SanitizeFileName(rawName);
        var entry = _uploadLedger.Get(transferId);
        if (entry is { State: FileTransferLedgerState.Publishing, Purpose: BrowserUploadPurpose.Sync } &&
            entry.FileName == fileName && entry.TotalBytes == total && entry.Sha256 == sha256)
        {
            var owner = TryReserve(transferId);
            if (!owner.HasValue)
            {
                await RespondAsync(ssl, "503 Service Unavailable").ConfigureAwait(false);
                return;
            }
            try { RecoverPublishingUpload(entry); }
            finally { ReleaseReservation(transferId, owner.Value); }
            if (_uploadLedger.Get(transferId)?.State == FileTransferLedgerState.Publishing)
            {
                await RespondAsync(ssl, "503 Service Unavailable").ConfigureAwait(false);
                return;
            }
            entry = _uploadLedger.Get(transferId);
        }

        long offset;
        string prefixDigest;
        bool completed;
        lock (_lock)
        {
            if (_completedUploads.TryGetValue(transferId, out var done))
            {
                if (done.FileName != fileName || done.TotalBytes != total || done.Sha256 != sha256)
                {
                    offset = -1;
                    prefixDigest = "";
                    completed = false;
                }
                else
                {
                    offset = total;
                    prefixDigest = done.Sha256;
                    completed = true;
                }
            }
            else if (_partialUploads.TryGetValue(transferId, out var partial))
            {
                if (partial.FileName == fileName && partial.TotalBytes == total && partial.Sha256 == sha256 &&
                    entry is { State: FileTransferLedgerState.Partial } && entry.ConfirmedOffset >= 0 && entry.ConfirmedOffset <= total)
                {
                    offset = entry.ConfirmedOffset;
                    prefixDigest = entry.PrefixSha256;
                    completed = false;
                }
                else
                {
                    offset = -1;
                    prefixDigest = "";
                    completed = false;
                }
            }
            else if (entry is null)
            {
                offset = 0;
                prefixDigest = EmptySha256;
                completed = false;
            }
            else
            {
                offset = -1;
                prefixDigest = "";
                completed = false;
            }
        }

        if (offset < 0)
        {
            await RespondAsync(ssl, "409 Conflict").ConfigureAwait(false);
            return;
        }

        await RespondAsync(ssl, "200 OK", new Dictionary<string, string>
        {
            ["X-Skein-Offset"] = offset.ToString(),
            ["X-Skein-Prefix-SHA256"] = prefixDigest,
            ["X-Skein-Completed"] = completed ? "true" : "false"
        }).ConfigureAwait(false);
    }

    private async Task HandlePostAsync(SslStream ssl, TcpClient client, HttpRequest req, string transferId, CancellationToken ct)
    {
        if (transferId.Length is 0 or > 128 ||
            !req.Headers.TryGetValue("content-length", out var lenText) || !long.TryParse(lenText, out long contentLength) || contentLength < 0 ||
            !req.Headers.TryGetValue("x-skein-offset", out var offText) || !long.TryParse(offText, out long offset) || offset < 0 ||
            !req.Headers.TryGetValue("x-skein-total-length", out var totalText) || !long.TryParse(totalText, out long totalBytes) || totalBytes < offset ||
            contentLength != totalBytes - offset ||
            !req.Headers.TryGetValue("x-skein-sha256", out var sha256) || !IsSha256(sha256) ||
            !req.Headers.TryGetValue("x-skein-filename", out var encName) || DecodeBase64UrlUtf8(encName) is not { } rawName)
        {
            await RespondAsync(ssl, "400 Bad Request").ConfigureAwait(false);
            return;
        }

        string fileName = FileTransferPathUtils.SanitizeFileName(rawName);
        string mimeType = req.Headers.GetValueOrDefault("content-type") ?? "application/octet-stream";

        string? alreadyDoneStatus = null;
        lock (_lock)
        {
            if (_completedUploads.TryGetValue(transferId, out var done))
            {
                bool matches = done.FileName == fileName && done.TotalBytes == totalBytes && done.Sha256 == sha256;
                alreadyDoneStatus = matches ? "201 Created" : "409 Conflict";
            }
        }
        if (alreadyDoneStatus is not null)
        {
            await RespondAsync(ssl, alreadyDoneStatus).ConfigureAwait(false);
            return;
        }

        var owner = TryReserve(transferId);
        if (!owner.HasValue)
        {
            Log($"POST {transferId} 423 Locked ({fileName})");
            await RespondAsync(ssl, "423 Locked").ConfigureAwait(false);
            return;
        }

        string? browserRequestId = req.Headers.GetValueOrDefault("x-skein-browser-request-id");
        bool isFolderArchive = req.Headers.GetValueOrDefault("x-skein-browser-folder") == "1";

        PartialUpload? existingPartial;
        ExpectedBrowserUpload? expected;
        lock (_lock)
        {
            _partialUploads.TryGetValue(transferId, out existingPartial);
            _expectedUploads.TryGetValue(transferId, out expected);
        }
        var existingLedger = _uploadLedger.Get(transferId);

        if (browserRequestId is not null || expected is not null || isFolderArchive)
        {
            bool valid = browserRequestId is not null &&
                         (existingPartial?.Purpose != BrowserUploadPurpose.Explorer ||
                          expected?.RequestId == browserRequestId) &&
                         (expected?.RequestId == browserRequestId || existingPartial?.BrowserRequestId == browserRequestId) &&
                         (expected?.FileName ?? existingPartial?.FileName) == fileName &&
                         (expected?.IsDirectory ?? existingPartial?.IsFolderArchive) == isFolderArchive &&
                         (expected?.Purpose == BrowserUploadPurpose.Preview ||
                          expected?.IsDirectory == true ||
                          expected?.SizeBytes == totalBytes ||
                          existingPartial?.TotalBytes == totalBytes) &&
                         (!isFolderArchive || mimeType == "application/x-skein-folder+zip");
            if (!valid)
            {
                Log($"POST {transferId} 409 Conflict (browser validation failed: file='{fileName}', expectedNull={expected is null}, expectedFile='{expected?.FileName}', isFolder={isFolderArchive}, totalBytes={totalBytes}, expectedSize={expected?.SizeBytes}, mime='{mimeType}')");
                ReleaseReservation(transferId, owner.Value);
                await RespondAsync(ssl, "409 Conflict").ConfigureAwait(false);
                return;
            }
            lock (_lock) _expectedUploads.Remove(transferId);
        }

        bool looksLikeSync = mimeType == SyncFolderConstants.PackageMime ||
                             fileName.EndsWith(SyncFolderConstants.PackageExtension, StringComparison.OrdinalIgnoreCase);
        if (looksLikeSync && !(mimeType == SyncFolderConstants.PackageMime &&
                               fileName.EndsWith(SyncFolderConstants.PackageExtension, StringComparison.OrdinalIgnoreCase) &&
                               browserRequestId is null && !isFolderArchive))
        {
            ReleaseReservation(transferId, owner.Value);
            await RespondAsync(ssl, "409 Conflict").ConfigureAwait(false);
            return;
        }

        var purpose = existingPartial?.Purpose ?? expected?.Purpose ??
                      (looksLikeSync ? BrowserUploadPurpose.Sync : BrowserUploadPurpose.Download);

        PartialUpload partial;
        try
        {
            if (existingPartial is not null)
            {
                var partInfo = new FileInfo(existingPartial.TemporaryPath);
                if (existingPartial.FileName != fileName ||
                    existingPartial.MimeType != mimeType ||
                    existingPartial.TotalBytes != totalBytes ||
                    existingPartial.Sha256 != sha256 ||
                    existingPartial.IsFolderArchive != isFolderArchive ||
                    (existingLedger?.PeerId is not null && expected?.PeerId is not null && existingLedger.PeerId != expected.PeerId) ||
                    existingLedger?.State != FileTransferLedgerState.Partial ||
                    existingLedger.ConfirmedOffset != offset ||
                    !partInfo.Exists || partInfo.Length != offset)
                {
                    Log($"POST {transferId} 409 Conflict (partial mismatch: file='{fileName}', offset={offset}, confirmed={existingLedger?.ConfirmedOffset}, ledgerState={existingLedger?.State}, partExists={partInfo.Exists})");
                    ReleaseReservation(transferId, owner.Value);
                    await RespondAsync(ssl, "409 Conflict").ConfigureAwait(false);
                    return;
                }
                _uploadLedger.Claim(transferId, owner.Value.ToString("D"));
                partial = existingPartial with { OwnerGeneration = owner.Value.ToString("D") };
            }
            else
            {
                if (offset != 0 || existingLedger is not null)
                {
                    Log($"POST {transferId} 409 Conflict (offset={offset}, ledgerState={existingLedger?.State})");
                    ReleaseReservation(transferId, owner.Value);
                    await RespondAsync(ssl, "409 Conflict").ConfigureAwait(false);
                    return;
                }
                string destination = BuildDestinationPath(fileName, transferId, isFolderArchive, purpose);
                string destDir = Path.GetDirectoryName(destination)!;
                Directory.CreateDirectory(destDir);
                string temporary = Path.Combine(destDir, $".{transferId}.skeinpart");
                if (File.Exists(temporary)) File.Delete(temporary);
                partial = new PartialUpload(
                    temporary, destination, fileName, mimeType, totalBytes, sha256,
                    isFolderArchive, purpose, browserRequestId, owner.Value.ToString("D"));

                var now = DateTimeOffset.UtcNow;
                _uploadLedger.Begin(new FileTransferLedgerEntry
                {
                    TransferId = transferId,
                    FileName = fileName,
                    MimeType = mimeType,
                    TotalBytes = totalBytes,
                    Sha256 = sha256,
                    TemporaryPath = temporary,
                    DestinationPath = destination,
                    IsFolderArchive = isFolderArchive,
                    Purpose = purpose,
                    BrowserRequestId = browserRequestId,
                    PeerId = expected?.PeerId,
                    SourcePath = expected?.SourcePath,
                    SourceModifiedAt = expected?.SourceModifiedAt,
                    OwnerGeneration = owner.Value.ToString("D"),
                    ConfirmedOffset = 0,
                    PrefixSha256 = EmptySha256,
                    State = FileTransferLedgerState.Partial,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });
            }

            var control = new TransferControl();
            lock (_lock)
            {
                _controls[transferId] = control;
                _activeConnections[transferId] = client;
                _partialTempPaths[transferId] = partial.TemporaryPath;
                _partialUploads[transferId] = partial;
                _activeUploadActivityUtc[transferId] = DateTimeOffset.UtcNow;
            }

            if (purpose == BrowserUploadPurpose.Download)
            {
                _store.Begin(new FileTransferItem
                {
                    Id = transferId,
                    FileName = fileName,
                    MimeType = mimeType,
                    SizeBytes = totalBytes,
                    Direction = FileTransferDirection.Received,
                    PeerName = _getPeerName(),
                    Progress = totalBytes > 0 ? (double)offset / totalBytes : 0,
                    State = FileTransferState.InProgress,
                    Timestamp = DateTimeOffset.UtcNow,
                    LocalPath = partial.DestinationPath,
                    PeerId = _enrollmentStore.PinnedFingerprint is { } fp ? HexColon.Encode(fp) : null
                });
            }

            if (purpose == BrowserUploadPurpose.Explorer) Log($"Explorer POST id={transferId} offset={offset} total={totalBytes}");
            long received = offset;
            long lastCheckpoint = offset;
            var lastProgress = DateTimeOffset.MinValue;
            var lastActivityUpdate = DateTimeOffset.UtcNow;
            string finalDigest;
            try
            {
                using (var fs = new FileStream(partial.TemporaryPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    if (offset > 0)
                    {
                        var prefixBuf = new byte[Math.Min(ChunkSize, 256 * 1024)];
                        long hashed = 0;
                        while (hashed < offset)
                        {
                            int n = fs.Read(prefixBuf, 0, (int)Math.Min(prefixBuf.Length, offset - hashed));
                            if (n == 0) break;
                            hasher.AppendData(prefixBuf, 0, n);
                            hashed += n;
                        }
                    }
                    if (offset > 0 && (existingLedger == null ||
                        !StringComparer.OrdinalIgnoreCase.Equals(Convert.ToHexString(hasher.GetCurrentHash()), existingLedger.PrefixSha256)))
                        throw new InvalidDataException("Partial file changed");
                    fs.Seek(offset, SeekOrigin.Begin);

                    async Task WriteChunkAsync(byte[] data, int count)
                    {
                        if (count <= 0) return;
                        fs.Write(data, 0, count);
                        hasher.AppendData(data, 0, count);
                        received += count;

                        var now = DateTimeOffset.UtcNow;
                        if (received == totalBytes || now - lastActivityUpdate >= TimeSpan.FromSeconds(1))
                        {
                            lastActivityUpdate = now;
                            if (purpose == BrowserUploadPurpose.Explorer && ExplorerProgress.TryGetValue(transferId, out var report))
                                report(received);
                            lock (_lock) _activeUploadActivityUtc[transferId] = now;
                        }

                        if (received == totalBytes || received - lastCheckpoint >= CheckpointIntervalBytes)
                        {
                            fs.Flush(flushToDisk: true);
                            string prefixHash = Convert.ToHexString(hasher.GetCurrentHash()).ToLowerInvariant();
                            _uploadLedger.Checkpoint(transferId, received, prefixHash);
                            lastCheckpoint = received;
                        }

                        if (purpose == BrowserUploadPurpose.Download)
                        {
                            if (received == totalBytes || now - lastProgress >= ProgressInterval)
                            {
                                lastProgress = now;
                                _store.Progress(transferId, (double)received / Math.Max(1, totalBytes));
                            }
                        }
                        await Task.CompletedTask;
                    }

                    if (req.InitialBody.Length > 0)
                    {
                        int take = (int)Math.Min(req.InitialBody.Length, totalBytes - received);
                        await WriteChunkAsync(req.InitialBody, take).ConfigureAwait(false);
                    }

                    var netBuf = new byte[ChunkSize];
                    while (received < totalBytes)
                    {
                        if (control.IsCancelled || ct.IsCancellationRequested)
                        {
                            fs.Flush(flushToDisk: true);
                            string cancelPrefix = Convert.ToHexString(hasher.GetCurrentHash()).ToLowerInvariant();
                            _uploadLedger.Checkpoint(transferId, received, cancelPrefix);
                            return;
                        }
                        int want = (int)Math.Min(netBuf.Length, totalBytes - received);
                        int read;
                        try
                        {
                            read = await ssl.ReadAsync(netBuf.AsMemory(0, want), ct).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException)
                        {
                            fs.Flush(flushToDisk: true);
                            string dropPrefix = Convert.ToHexString(hasher.GetCurrentHash()).ToLowerInvariant();
                            _uploadLedger.Checkpoint(transferId, received, dropPrefix);
                            return;
                        }
                        if (read == 0)
                        {
                            fs.Flush(flushToDisk: true);
                            string prefixHash = Convert.ToHexString(hasher.GetCurrentHash()).ToLowerInvariant();
                            _uploadLedger.Checkpoint(transferId, received, prefixHash);
                            return;
                        }
                        await WriteChunkAsync(netBuf, read).ConfigureAwait(false);
                    }

                    fs.Flush(flushToDisk: true);
                    finalDigest = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
                }
            }
            finally
            {
                if (purpose == BrowserUploadPurpose.Explorer)
                    Log($"Explorer POST done id={transferId} offset={offset} received={received} delta={received - offset} total={totalBytes}");
                if (control.IsCancelled)
                {
                    try { if (File.Exists(partial.TemporaryPath) && !ExplorerTempCleanup.IsReparsePoint(partial.TemporaryPath)) File.Delete(partial.TemporaryPath); } catch { }
                    var dir = Path.GetDirectoryName(partial.TemporaryPath);
                    if (!string.IsNullOrEmpty(dir) &&
                        (Path.GetFullPath(dir).StartsWith(Path.GetFullPath(_previewCacheDirectory), StringComparison.OrdinalIgnoreCase) ||
                         Path.GetFullPath(dir).StartsWith(Path.GetFullPath(_mediaStagingDirectory), StringComparison.OrdinalIgnoreCase)))
                    {
                        ExplorerTempCleanup.TryDeleteEmptyDirectory(dir);
                    }
                }
            }

            if (finalDigest != partial.Sha256)
            {
                throw new InvalidDataException("Uploaded file SHA-256 mismatch.");
            }

            _uploadLedger.MarkPublishing(transferId);
            if (partial.IsFolderArchive)
            {
                SafeZipArchive.ExtractValidated(
                    partial.TemporaryPath,
                    partial.DestinationPath,
                    shouldContinue: () => OwnsReservation(transferId, owner.Value));
                try { File.Delete(partial.TemporaryPath); } catch { }
            }
            else
            {
                string destDir = Path.GetDirectoryName(partial.DestinationPath)!;
                Directory.CreateDirectory(destDir);
                File.Move(partial.TemporaryPath, partial.DestinationPath, overwrite: true);
            }

            if (purpose == BrowserUploadPurpose.Sync)
            {
                if (OnSyncFolderPackageReady is null)
                    throw new InvalidOperationException("Sync folder handler is not configured.");
                OnSyncFolderPackageReady(partial.DestinationPath);
            }

            _uploadLedger.Complete(transferId);
            lock (_lock)
            {
                _partialUploads.Remove(transferId);
                _partialTempPaths.Remove(transferId);
                _completedUploads[transferId] = new CompletedUpload(
                    partial.FileName, totalBytes, partial.Sha256, DateTimeOffset.UtcNow);
            }

            Log($"POST {transferId} ({purpose}) 201 OK {partial.FileName} ({totalBytes} B)");
            if (purpose == BrowserUploadPurpose.Explorer)
                OnExplorerReady?.Invoke(transferId, partial.DestinationPath);
            await RespondAsync(ssl, "201 Created").ConfigureAwait(false);

            if (purpose == BrowserUploadPurpose.Preview)
                OnBrowserPreviewReady?.Invoke(transferId, partial.DestinationPath);
            else if (purpose == BrowserUploadPurpose.MediaImport)
                OnMediaImportReady?.Invoke(transferId, partial.DestinationPath);
            else if (purpose == BrowserUploadPurpose.Download)
                _store.Complete(transferId);
        }
        catch (Exception ex)
        {
            Log($"POST upload failed ({transferId}): {ex.Message}");
            try { await RespondAsync(ssl, "500 Internal Server Error").ConfigureAwait(false); } catch { }
            if (purpose == BrowserUploadPurpose.Preview)
                OnBrowserPreviewFailed?.Invoke(transferId, ex.Message);
            else if (purpose == BrowserUploadPurpose.Download)
                _store.Fail(transferId, ex.Message);
            OnError?.Invoke(ex.Message);
        }
        finally
        {
            lock (_lock)
            {
                if (_activeConnections.TryGetValue(transferId, out var c) && ReferenceEquals(c, client))
                    _activeConnections.Remove(transferId);
                _activeUploadActivityUtc.Remove(transferId);
            }
            ReleaseReservation(transferId, owner.Value);
        }
    }

    private void RecoverPublishingUpload(FileTransferLedgerEntry entry)
    {
        try
        {
            if (entry.Purpose == BrowserUploadPurpose.Sync)
            {
                if (OnSyncFolderPackageReady is null) return;
                if (File.Exists(entry.TemporaryPath) && !File.Exists(entry.DestinationPath))
                    File.Move(entry.TemporaryPath, entry.DestinationPath, overwrite: true);
                if (!File.Exists(entry.DestinationPath)) return;
                OnSyncFolderPackageReady(entry.DestinationPath);
            }
            _uploadLedger.Complete(entry.TransferId);
            lock (_lock)
            {
                _completedUploads[entry.TransferId] = new CompletedUpload(
                    entry.FileName, entry.TotalBytes, entry.Sha256, DateTimeOffset.UtcNow);
            }
        }
        catch (Exception ex)
        {
            Log($"RecoverPublishingUpload warning ({entry.TransferId}): {ex.Message}");
        }
    }

    private void RecoverPublishingExplorerUpload(FileTransferLedgerEntry entry)
    {
        try
        {
            if (File.Exists(entry.DestinationPath) &&
                !ExplorerTempCleanup.IsReparsePoint(entry.DestinationPath) &&
                new FileInfo(entry.DestinationPath).Length == entry.TotalBytes &&
                string.Equals(SyncFolderManager.ComputeSha256(entry.DestinationPath), entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                _uploadLedger.Complete(entry.TransferId);
                lock (_lock)
                {
                    _completedUploads[entry.TransferId] = new CompletedUpload(
                        entry.FileName, entry.TotalBytes, entry.Sha256, DateTimeOffset.UtcNow);
                }
                return;
            }
            if (File.Exists(entry.TemporaryPath) &&
                !ExplorerTempCleanup.IsReparsePoint(entry.TemporaryPath) &&
                new FileInfo(entry.TemporaryPath).Length == entry.TotalBytes &&
                string.Equals(SyncFolderManager.ComputeSha256(entry.TemporaryPath), entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                string destDir = Path.GetDirectoryName(entry.DestinationPath)!;
                Directory.CreateDirectory(destDir);
                File.Move(entry.TemporaryPath, entry.DestinationPath, overwrite: true);
                _uploadLedger.Complete(entry.TransferId);
                lock (_lock)
                {
                    _completedUploads[entry.TransferId] = new CompletedUpload(
                        entry.FileName, entry.TotalBytes, entry.Sha256, DateTimeOffset.UtcNow);
                }
                return;
            }
            _uploadLedger.Terminate(entry.TransferId, FileTransferLedgerState.Failed, "publication_recovery_failed");
        }
        catch (Exception ex)
        {
            Log($"RecoverPublishingExplorerUpload warning ({entry.TransferId}): {ex.Message}");
        }
    }

    private void RestoreUploadLedger()
    {
        foreach (var entry in _uploadLedger.AllEntries())
        {
            switch (entry.State)
            {
                case FileTransferLedgerState.Partial:
                    if (!File.Exists(entry.TemporaryPath) || ExplorerTempCleanup.IsReparsePoint(entry.TemporaryPath))
                    {
                        if (entry.Purpose == BrowserUploadPurpose.Explorer && entry.ConfirmedOffset > 0)
                            FailCorruptedPartial(entry, "missing_partial");
                        else
                            _uploadLedger.Remove(entry.TransferId);
                        continue;
                    }
                    var len = new FileInfo(entry.TemporaryPath).Length;
                    if (len < entry.ConfirmedOffset)
                    {
                        if (entry.Purpose == BrowserUploadPurpose.Explorer && entry.ConfirmedOffset > 0)
                            FailCorruptedPartial(entry, "corrupted_partial");
                        else
                            _uploadLedger.Remove(entry.TransferId);
                        continue;
                    }
                    if (len > entry.ConfirmedOffset)
                    {
                        try
                        {
                            using var fs = new FileStream(entry.TemporaryPath, FileMode.Open, FileAccess.Write);
                            fs.SetLength(entry.ConfirmedOffset);
                            fs.Flush(flushToDisk: true);
                        }
                        catch
                        {
                            if (entry.Purpose == BrowserUploadPurpose.Explorer && entry.ConfirmedOffset > 0)
                                FailCorruptedPartial(entry, "corrupted_partial");
                            else
                                _uploadLedger.Remove(entry.TransferId);
                            continue;
                        }
                    }
                    if (ComputePrefixSha256(entry.TemporaryPath, entry.ConfirmedOffset) != entry.PrefixSha256)
                    {
                        if (entry.Purpose == BrowserUploadPurpose.Explorer && entry.ConfirmedOffset > 0)
                            FailCorruptedPartial(entry, "corrupted_partial");
                        else
                            _uploadLedger.Remove(entry.TransferId);
                        continue;
                    }
                    _partialUploads[entry.TransferId] = new PartialUpload(
                        entry.TemporaryPath, entry.DestinationPath, entry.FileName, entry.MimeType,
                        entry.TotalBytes, entry.Sha256, entry.IsFolderArchive, entry.Purpose,
                        entry.BrowserRequestId, entry.OwnerGeneration);
                    break;
                case FileTransferLedgerState.Publishing:
                    if (entry.Purpose == BrowserUploadPurpose.Explorer)
                        RecoverPublishingExplorerUpload(entry);
                    break;
                case FileTransferLedgerState.Completed:
                    _completedUploads[entry.TransferId] = new CompletedUpload(
                        entry.FileName, entry.TotalBytes, entry.Sha256, entry.UpdatedAtUtc);
                    break;
            }
        }
    }

    private void RestoreOutgoingLedger()
    {
        foreach (var entry in _outgoingLedger.AllEntries())
        {
            if (!File.Exists(entry.RetainedPath) || SyncFolderManager.ComputeSha256(entry.RetainedPath) != entry.Sha256)
            {
                _store.Fail(entry.TransferId, "Retained upload source is missing or changed");
                _store.ReleaseSource(entry.TransferId);
                _outgoingLedger.Remove(entry.TransferId);
                continue;
            }
            _pendingDownloads[entry.Token] = new PendingDownload(
                entry.TransferId, entry.Token, entry.RetainedPath,
                entry.FileName, entry.MimeType, entry.SizeBytes, entry.Sha256);
            var control = new TransferControl();
            if (entry.UserPaused) control.Pause();
            _controls[entry.TransferId] = control;
            if (entry.RecordsHistory)
            {
                _store.Begin(new FileTransferItem
                {
                    Id = entry.TransferId,
                    FileName = entry.FileName,
                    MimeType = entry.MimeType,
                    SizeBytes = entry.SizeBytes,
                    Direction = FileTransferDirection.Sent,
                    PeerName = entry.PeerName,
                    Progress = 0,
                    State = entry.Failure is not null
                        ? FileTransferState.Failed
                        : (entry.UserPaused ? FileTransferState.Paused : FileTransferState.Waiting),
                    Timestamp = entry.CreatedAt,
                    Error = entry.Failure,
                    LocalPath = entry.RetainedPath,
                    RetainedBytes = entry.SizeBytes
                });
            }
        }
    }

    private string BuildDestinationPath(string fileName, string transferId, bool isFolderArchive, BrowserUploadPurpose purpose)
    {
        string baseDir = purpose switch
        {
            BrowserUploadPurpose.Explorer or BrowserUploadPurpose.Preview => Path.Combine(_previewCacheDirectory, transferId),
            BrowserUploadPurpose.MediaImport => Path.Combine(_mediaStagingDirectory, transferId),
            BrowserUploadPurpose.Sync => Path.Combine(_mediaStagingDirectory, "..", "SyncIncoming"),
            _ => _getReceiveDirectory()
        };
        baseDir = Path.GetFullPath(baseDir);
        Directory.CreateDirectory(baseDir);

        string candidate = Path.Combine(baseDir, fileName);
        if (purpose != BrowserUploadPurpose.Download && !isFolderArchive) return candidate;
        if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;

        string stem = isFolderArchive ? fileName : Path.GetFileNameWithoutExtension(fileName);
        string ext = isFolderArchive ? "" : Path.GetExtension(fileName);
        for (int i = 2; i < 10_000; i++)
        {
            string next = Path.Combine(baseDir, $"{stem} ({i}){ext}");
            if (!File.Exists(next) && !Directory.Exists(next)) return next;
        }
        return Path.Combine(baseDir, $"{stem} ({Guid.NewGuid():N}){ext}");
    }

    private static Message? BuildMessage(OutgoingFileOfferEntry entry, int port = ProtocolConstants.FileServerPort)
    {
        return entry.Kind switch
        {
            OutgoingOfferKind.FileOffer => new Message.FileOffer(
                entry.TransferId, entry.FileName, entry.MimeType, entry.SizeBytes, entry.Token, port),
            OutgoingOfferKind.StorageUpload when entry.RequestId is not null && entry.DestinationDirectoryId is not null =>
                new Message.StorageUploadRequest(
                    entry.RequestId, entry.TransferId, entry.DestinationDirectoryId,
                    entry.FileName, entry.MimeType, entry.SizeBytes, entry.Token, port),
            _ => null
        };
    }

    private Guid? TryReserve(string transferId)
    {
        lock (_lock)
        {
            if (_uploadReservations.ContainsKey(transferId)) return null;
            var owner = Guid.NewGuid();
            _uploadReservations[transferId] = owner;
            return owner;
        }
    }

    private bool OwnsReservation(string transferId, Guid owner)
    {
        lock (_lock) return _uploadReservations.TryGetValue(transferId, out var current) && current == owner;
    }

    private void ReleaseReservation(string transferId, Guid owner)
    {
        lock (_lock)
        {
            if (_uploadReservations.TryGetValue(transferId, out var current) && current == owner)
                _uploadReservations.Remove(transferId);
        }
    }

    private static async Task RespondAsync(SslStream ssl, string status, Dictionary<string, string>? headers = null)
    {
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(status).Append("\r\n");
        sb.Append("Content-Length: 0\r\n");
        if (headers is not null)
        {
            foreach (var kv in headers)
                sb.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
        }
        sb.Append("Connection: close\r\n\r\n");
        var bytes = Encoding.UTF8.GetBytes(sb.ToString());
        await ssl.WriteAsync(bytes).ConfigureAwait(false);
        await ssl.FlushAsync().ConfigureAwait(false);
    }

    private static long? ParseRangeStart(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return null;
        if (!header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return null;
        string spec = header[6..].Trim();
        int dash = spec.IndexOf('-');
        if (dash <= 0) return null;
        return long.TryParse(spec[..dash].Trim(), out long start) && start >= 0 ? start : null;
    }

    private static string? DecodeBase64UrlUtf8(string input)
    {
        try
        {
            string s = input.Replace('-', '+').Replace('_', '/');
            int pad = s.Length % 4;
            if (pad == 2) s += "==";
            else if (pad == 3) s += "=";
            else if (pad == 1) return null;
            return Encoding.UTF8.GetString(Convert.FromBase64String(s));
        }
        catch { return null; }
    }

    private static bool IsSha256(string s) =>
        s.Length == 64 && s.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static string ComputePrefixSha256(string path, long count)
    {
        if (count <= 0) return EmptySha256;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return ComputePrefixSha256FromStream(fs, count);
    }

    private static string ComputePrefixSha256FromStream(FileStream fs, long count)
    {
        if (count <= 0) return EmptySha256;
        long savedPos = fs.Position;
        try
        {
            fs.Seek(0, SeekOrigin.Begin);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[Math.Min(ChunkSize, 256 * 1024)];
            long rem = count;
            while (rem > 0)
            {
                int n = fs.Read(buf, 0, (int)Math.Min(buf.Length, rem));
                if (n == 0) break;
                sha.AppendData(buf, 0, n);
                rem -= n;
            }
            return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        }
        finally
        {
            fs.Seek(savedPos, SeekOrigin.Begin);
        }
    }

    private void Log(string message)
    {
        lock (_logLock)
        {
            try
            {
                File.AppendAllText(_logPath, $"[{DateTimeOffset.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
            }
            catch { }
        }
    }

    public void Dispose() => Stop();
}
