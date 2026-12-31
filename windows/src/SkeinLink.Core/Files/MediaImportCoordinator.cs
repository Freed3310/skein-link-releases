using SkeinLink.Core.Protocol;

namespace SkeinLink.Core.Files;

public interface IMediaImportTransport
{
    bool IsConnected { get; }
    string? CurrentPeerId { get; }
    string CurrentLinkToken { get; }
    Task SendAsync(Message message, CancellationToken ct = default);
    void ExpectBrowserUpload(string requestId, string transferId, string fileName, long sizeBytes, bool isDirectory, BrowserUploadPurpose purpose);
    void CancelExpectedBrowserUpload(string transferId);
    void CancelTransfer(string transferId);
    DateTimeOffset? GetBrowserUploadLastActivity(string transferId);
}

public sealed class MediaImportOptions
{
    public bool Enabled { get; set; }
    public string Mode { get; set; } = "new"; // "new" | "all"
    public long SinceMillis { get; set; }
    public string DestinationDirectory { get; set; } = "";
}

public sealed class MediaImportCoordinator : IDisposable
{
    public const int MaxTransientRetries = 3;
    public const int PageSize = 100;
    public static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(40);
    public static readonly TimeSpan DownloadInactivityTimeout = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(30);

    private sealed record PendingList(string RequestId, int Offset, string PeerId, DateTimeOffset SentAt);
    private sealed record PendingDownload(
        string RequestId,
        string TransferId,
        string PeerId,
        StorageEntry Entry,
        DateTimeOffset SentAt,
        int RetryCount);

    private readonly object _lock = new();
    private readonly MediaImportLedger _ledger;
    private readonly IMediaImportTransport _transport;
    private readonly Func<MediaImportOptions> _getOptions;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    private CancellationTokenSource? _loopCts;
    private string? _lastLinkToken;
    private string? _scanPeerId;
    private PendingList? _pendingList;
    private PendingDownload? _pendingDownload;
    private readonly HashSet<string> _importingTransferIds = new(StringComparer.Ordinal);
    private readonly List<StorageEntry> _queue = [];
    private int _nextOffset;
    private bool _hasMore;
    private int _consecutiveListRetries;
    private bool _haltedUntilReconnect;

    public bool IsImporting { get; private set; }
    public int ImportedCount { get; private set; }
    public string? LastError { get; private set; }

    public event Action? StateChanged;

    public MediaImportCoordinator(
        MediaImportLedger ledger,
        IMediaImportTransport transport,
        Func<MediaImportOptions> getOptions,
        Func<DateTimeOffset>? utcNow = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _ledger = ledger;
        _transport = transport;
        _getOptions = getOptions;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _delay = delay ?? Task.Delay;
    }

    public void Refresh()
    {
        var opts = _getOptions();
        if (!opts.Enabled || !_transport.IsConnected)
        {
            StopLoop();
            IsImporting = false;
            if (!opts.Enabled) ResetWork();
            RaiseStateChanged();
            return;
        }

        string linkToken = _transport.CurrentLinkToken;
        string? peerId = _transport.CurrentPeerId;
        bool linkChanged = _lastLinkToken != linkToken;
        if (linkChanged)
        {
            _lastLinkToken = linkToken;
            _haltedUntilReconnect = false;
            _consecutiveListRetries = 0;

            PendingDownload? resumeDownload = null;
            bool shouldRelist = false;
            int relistOffset = 0;

            lock (_lock)
            {
                if (_scanPeerId is not null && _scanPeerId != peerId)
                {
                    ResetWorkLocked();
                }
                else if (_pendingDownload is not null && _pendingDownload.PeerId != peerId)
                {
                    ResetWorkLocked();
                }
                else if (_pendingList is not null && _pendingList.PeerId != peerId)
                {
                    ResetWorkLocked();
                }
                else if (_pendingDownload is not null)
                {
                    _pendingDownload = _pendingDownload with { SentAt = _utcNow(), RetryCount = 0 };
                    resumeDownload = _pendingDownload;
                }
                else if (_pendingList is not null)
                {
                    relistOffset = _pendingList.Offset;
                    _pendingList = null;
                    shouldRelist = true;
                }
            }

            if (resumeDownload is not null)
            {
                _ = SendDownloadRequestAsync(resumeDownload);
            }
            else if (shouldRelist)
            {
                _ = RequestPageAsync(relistOffset);
            }
        }

        StartLoopIfNeeded();
    }

    public void Stop()
    {
        StopLoop();
        _lastLinkToken = null;
        ResetWork();
        RaiseStateChanged();
    }

    public void ResetWork()
    {
        string? cancelTransferId;
        lock (_lock) cancelTransferId = ResetWorkLocked();
        if (cancelTransferId is not null)
        {
            _transport.CancelExpectedBrowserUpload(cancelTransferId);
            _transport.CancelTransfer(cancelTransferId);
        }
        IsImporting = false;
        LastError = null;
        RaiseStateChanged();
    }

    public bool HandleMessage(Message message)
    {
        switch (message)
        {
            case Message.StorageListResponse listResp:
            {
                bool matches;
                lock (_lock) matches = _pendingList?.RequestId == listResp.RequestId;
                if (!matches) return false;
                HandleListResponse(listResp);
                return true;
            }
            case Message.StorageDownloadResult dlRes when !dlRes.Success:
            {
                PendingDownload? pending;
                lock (_lock)
                {
                    if (_pendingDownload?.TransferId != dlRes.TransferId) return false;
                    pending = _pendingDownload;
                }
                if (dlRes.Error == "invalid_media_type" && pending is not null)
                {
                    SkipEntry(pending, _getOptions().DestinationDirectory, "invalid_media_type");
                    return true;
                }
                bool transient = dlRes.Error == "lan_required" ||
                                 (dlRes.Error?.StartsWith("UNREACHABLE:", StringComparison.Ordinal) ?? false) ||
                                 (dlRes.Error?.StartsWith("INTERRUPTED:", StringComparison.Ordinal) ?? false);
                if (transient)
                {
                    LastError = "photo_transfer_interrupted";
                    lock (_lock)
                    {
                        if (_pendingDownload is not null && _pendingDownload.TransferId == dlRes.TransferId)
                        {
                            if (_pendingDownload.RetryCount >= MaxTransientRetries)
                            {
                                _haltedUntilReconnect = true;
                            }
                        }
                    }
                    RaiseStateChanged();
                }
                else
                {
                    if (pending is not null)
                    {
                        SkipEntry(pending, _getOptions().DestinationDirectory, dlRes.Error ?? "download_failed");
                    }
                    else
                    {
                        FailAndHalt(dlRes.Error ?? "download_failed");
                    }
                }
                return true;
            }
            default:
                return false;
        }
    }

    public async Task TickAsync()
    {
        var opts = _getOptions();
        if (!opts.Enabled || !_transport.IsConnected) return;

        bool halted;
        PendingDownload? pendingDl;
        PendingList? pendingList;
        bool hasQueue;
        lock (_lock)
        {
            halted = _haltedUntilReconnect;
            pendingDl = _pendingDownload;
            pendingList = _pendingList;
            hasQueue = _queue.Count > 0;
        }
        if (halted) return;

        var now = _utcNow();
        if (pendingDl is not null)
        {
            bool importing;
            lock (_lock) importing = _importingTransferIds.Contains(pendingDl.TransferId);
            if (importing) return;

            var lastActivity = _transport.GetBrowserUploadLastActivity(pendingDl.TransferId) ?? pendingDl.SentAt;
            if (lastActivity < pendingDl.SentAt) lastActivity = pendingDl.SentAt;
            if (now - lastActivity <= DownloadInactivityTimeout) return;

            if (pendingDl.RetryCount >= MaxTransientRetries)
            {
                FailAndHalt("retry_budget_exhausted");
                return;
            }

            PendingDownload retry;
            lock (_lock)
            {
                retry = pendingDl with { SentAt = now, RetryCount = pendingDl.RetryCount + 1 };
                _pendingDownload = retry;
            }
            await SendDownloadRequestAsync(retry);
            return;
        }

        if (pendingList is not null)
        {
            if (now - pendingList.SentAt <= ListTimeout) return;
            int retries;
            lock (_lock)
            {
                _pendingList = null;
                _consecutiveListRetries++;
                retries = _consecutiveListRetries;
            }
            if (retries > MaxTransientRetries)
            {
                FailAndHalt("list_retry_budget_exhausted");
                return;
            }
            await RequestPageAsync(pendingList.Offset);
            return;
        }

        if (hasQueue)
        {
            await AdvanceAsync();
            return;
        }

        lock (_lock)
        {
            _nextOffset = 0;
            _hasMore = false;
        }
        await RequestPageAsync(0);
    }

    public void FinishMediaImport(string transferId, string stagedFilePath)
    {
        PendingDownload? pending;
        lock (_lock)
        {
            if (_pendingDownload?.TransferId != transferId) return;
            if (!_importingTransferIds.Add(transferId)) return;
            pending = _pendingDownload;
        }

        var destDir = _getOptions().DestinationDirectory;
        try
        {
            MediaFileValidator.ValidateMediaFile(stagedFilePath, pending.Entry.MimeType);

            Directory.CreateDirectory(destDir);
            string targetPath = GetUniqueDestinationPath(destDir, FileTransferPathUtils.SanitizeFileName(pending.Entry.Name));
            string tmpTarget = targetPath + ".skeinimporting";
            File.Move(stagedFilePath, tmpTarget, overwrite: true);
            File.Move(tmpTarget, targetPath, overwrite: false);

            _ledger.Record(pending.Entry, destDir, pending.PeerId);

            bool shouldAdvance;
            lock (_lock)
            {
                _importingTransferIds.Remove(transferId);
                shouldAdvance = _pendingDownload?.TransferId == transferId;
                if (shouldAdvance) _pendingDownload = null;
            }
            ImportedCount++;
            RaiseStateChanged();
            if (shouldAdvance) _ = AdvanceAsync();
        }
        catch (Exception ex)
        {
            try { if (File.Exists(stagedFilePath)) File.Delete(stagedFilePath); } catch { }
            lock (_lock) _importingTransferIds.Remove(transferId);
            SkipEntry(pending, destDir, ex.Message);
        }
    }

    private async Task RequestPageAsync(int offset)
    {
        var opts = _getOptions();
        var peerId = _transport.CurrentPeerId;
        if (!opts.Enabled || !_transport.IsConnected || string.IsNullOrEmpty(peerId)) return;

        if (string.IsNullOrWhiteSpace(opts.DestinationDirectory))
        {
            FailAndHalt("destination_unavailable");
            return;
        }
        try
        {
            Directory.CreateDirectory(opts.DestinationDirectory);
        }
        catch (Exception ex)
        {
            FailAndHalt(ex.Message);
            return;
        }

        string requestId = Guid.NewGuid().ToString("D");
        lock (_lock)
        {
            _scanPeerId = peerId;
            _pendingList = new PendingList(requestId, offset, peerId, _utcNow());
        }
        IsImporting = true;
        RaiseStateChanged();

        long since = string.Equals(opts.Mode, "all", StringComparison.OrdinalIgnoreCase) ? 0 : opts.SinceMillis;
        var msg = new Message.StorageListRequest(requestId, FileBrowserStore.MediaAllDirectoryId, offset, PageSize, since);
        try
        {
            await _transport.SendAsync(msg);
        }
        catch (Exception ex)
        {
            bool stillMine;
            lock (_lock) stillMine = _pendingList?.RequestId == requestId;
            if (stillMine) FailAndHalt(ex.Message);
        }
    }

    private void HandleListResponse(Message.StorageListResponse resp)
    {
        var opts = _getOptions();
        var peerId = _transport.CurrentPeerId;
        PendingList? pending;
        lock (_lock)
        {
            pending = _pendingList;
            if (pending is null || pending.Offset != resp.Offset) return;
            _pendingList = null;
            _consecutiveListRetries = 0;
        }

        if (pending.PeerId != peerId)
        {
            ResetWork();
            return;
        }
        if (resp.Error is not null)
        {
            FailAndHalt(resp.Error);
            return;
        }
        if (string.IsNullOrEmpty(peerId))
        {
            FailAndHalt("not_paired");
            return;
        }

        string destDir = opts.DestinationDirectory;
        long since = string.Equals(opts.Mode, "all", StringComparison.OrdinalIgnoreCase) ? 0 : opts.SinceMillis;

        lock (_lock)
        {
            if (resp.Offset == 0) LastError = null;
            _queue.Clear();
            foreach (var entry in resp.Entries)
            {
                if (!entry.IsDirectory &&
                    (entry.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
                     entry.MimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase)) &&
                    (since == 0 || entry.AddedAt > since))
                {
                    if (_ledger.IsFailed(entry, destDir, peerId)) LastError ??= "some_files_skipped";
                    else if (!_ledger.Contains(entry, destDir, peerId)) _queue.Add(entry);
                }
            }
            _nextOffset = resp.Offset + PageSize;
            _hasMore = _nextOffset < resp.TotalCount;
        }
        _ = AdvanceAsync();
    }

    private async Task AdvanceAsync()
    {
        var opts = _getOptions();
        if (!opts.Enabled || !_transport.IsConnected) return;

        PendingDownload? next = null;
        bool fetchMore = false;
        int nextOffset = 0;
        var peerId = _transport.CurrentPeerId;
        string destDir = opts.DestinationDirectory;

        lock (_lock)
        {
            if (_pendingDownload is not null) return;
            if (_scanPeerId is not null && _scanPeerId != peerId)
            {
                ResetWorkLocked();
                return;
            }
            if (!string.IsNullOrEmpty(peerId))
            {
                _queue.RemoveAll(e => _ledger.Contains(e, destDir, peerId));
            }
            if (_queue.Count > 0)
            {
                if (string.IsNullOrEmpty(peerId))
                {
                    _haltedUntilReconnect = true;
                    LastError = "not_paired";
                    IsImporting = false;
                    return;
                }
                var entry = _queue[0];
                _queue.RemoveAt(0);
                next = new PendingDownload(
                    Guid.NewGuid().ToString("D"),
                    Guid.NewGuid().ToString("D"),
                    peerId,
                    entry,
                    _utcNow(),
                    RetryCount: 0);
                _pendingDownload = next;
            }
            else if (_hasMore)
            {
                fetchMore = true;
                nextOffset = _nextOffset;
            }
            else
            {
                IsImporting = false;
                if (LastError != "some_files_skipped" && LastError?.StartsWith("skipped:") != true)
                    LastError = null;
            }
        }

        RaiseStateChanged();
        if (next is not null) await SendDownloadRequestAsync(next);
        else if (fetchMore) await RequestPageAsync(nextOffset);
    }

    private async Task SendDownloadRequestAsync(PendingDownload pending)
    {
        if (pending.PeerId != _transport.CurrentPeerId)
        {
            ResetWork();
            return;
        }
        if (!_transport.IsConnected) return;

        _transport.ExpectBrowserUpload(
            pending.RequestId, pending.TransferId, pending.Entry.Name,
            pending.Entry.SizeBytes, isDirectory: false, BrowserUploadPurpose.MediaImport);

        var msg = new Message.StorageDownloadRequest(
            pending.RequestId, pending.TransferId, pending.Entry.EntryId,
            PreviewOnly: false, Silent: true);
        try
        {
            await _transport.SendAsync(msg);
        }
        catch (Exception ex)
        {
            bool stillMine;
            lock (_lock) stillMine = _pendingDownload?.TransferId == pending.TransferId;
            if (stillMine) FailAndHalt(ex.Message);
        }
    }

    private void SkipEntry(PendingDownload pending, string destDir, string reason)
    {
        try
        {
            _ledger.RecordFailure(pending.Entry, destDir, pending.PeerId);
        }
        catch (Exception ex)
        {
            FailAndHalt(ex.Message);
            return;
        }

        bool advance;
        lock (_lock)
        {
            advance = _pendingDownload?.TransferId == pending.TransferId;
            if (advance) _pendingDownload = null;
        }
        _transport.CancelExpectedBrowserUpload(pending.TransferId);
        LastError = $"skipped:{reason}";
        RaiseStateChanged();
        if (advance) _ = AdvanceAsync();
    }

    private void FailAndHalt(string error)
    {
        string? cancelTransferId;
        lock (_lock)
        {
            cancelTransferId = _pendingDownload?.TransferId;
            _pendingDownload = null;
            _pendingList = null;
            _queue.Clear();
            _hasMore = false;
            _haltedUntilReconnect = true;
        }
        if (cancelTransferId is not null) _transport.CancelExpectedBrowserUpload(cancelTransferId);
        LastError = error;
        IsImporting = false;
        RaiseStateChanged();
    }

    private string? ResetWorkLocked()
    {
        string? transferId = _pendingDownload?.TransferId;
        _pendingDownload = null;
        _pendingList = null;
        _queue.Clear();
        _hasMore = false;
        _scanPeerId = null;
        _consecutiveListRetries = 0;
        _haltedUntilReconnect = false;
        return transferId;
    }

    private void StartLoopIfNeeded()
    {
        if (_loopCts is not null) return;
        var cts = new CancellationTokenSource();
        _loopCts = cts;
        _ = Task.Run(() => RunLoopAsync(cts.Token));
    }

    private void StopLoop()
    {
        if (_loopCts is not null)
        {
            _loopCts.Cancel();
            _loopCts.Dispose();
            _loopCts = null;
        }
    }

    private async Task RunLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await TickAsync();
                await _delay(TickInterval, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                try { await _delay(TickInterval, token); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private void RaiseStateChanged() => StateChanged?.Invoke();

    public void Dispose()
    {
        StopLoop();
    }

    private static string GetUniqueDestinationPath(string directory, string fileName)
    {
        string candidate = Path.Combine(directory, fileName);
        if (!File.Exists(candidate)) return candidate;
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int i = 2; i < 10_000; i++)
        {
            string next = Path.Combine(directory, $"{stem} ({i}){ext}");
            if (!File.Exists(next)) return next;
        }
        return Path.Combine(directory, $"{stem} ({Guid.NewGuid():N}){ext}");
    }
}

public static class FileTransferPathUtils
{
    private static readonly char[] InvalidChars =
        Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).Distinct().ToArray();

    public static string SanitizeFileName(string raw)
    {
        var cleaned = new string((raw ?? "").Select(c => InvalidChars.Contains(c) || c < 32 ? '_' : c).ToArray()).Trim();
        cleaned = cleaned.TrimEnd('.', ' ');
        if (cleaned.Length == 0 || cleaned is "." or "..") return "file";
        if (cleaned.Length > 200)
        {
            string ext = Path.GetExtension(cleaned);
            if (ext.Length > 20) ext = ext[..20];
            cleaned = cleaned[..(200 - ext.Length)] + ext;
        }
        return cleaned;
    }

    public static string GuessMimeType(string filePath)
    {
        return Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            ".heic" => "image/heic",
            ".heif" => "image/heif",
            ".avif" => "image/avif",
            ".mp4" => "video/mp4",
            ".mov" => "video/quicktime",
            ".m4v" => "video/x-m4v",
            ".3gp" => "video/3gpp",
            ".webm" => "video/webm",
            ".pdf" => "application/pdf",
            ".txt" => "text/plain",
            ".json" => "application/json",
            ".zip" => "application/zip",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".skeinsync" => SyncFolderConstants.PackageMime,
            _ => "application/octet-stream"
        };
    }
}
