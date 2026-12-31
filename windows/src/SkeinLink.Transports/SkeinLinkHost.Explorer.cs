using System.Collections.Concurrent;
using SkeinLink.Core.Files;
using SkeinLink.Core.Protocol;
using SkeinLink.Core.Settings;
using SkeinLink.Platform.Windows.Files;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("SkeinLink.Integration.Tests")]

namespace SkeinLink.Transports;

public sealed partial class SkeinLinkHost
{
    internal sealed record ExplorerRoute(string Peer, string Link, string Transport, string Name);
    private readonly object _explorerGate = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<Message.StorageListResponse>> _lists = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _reads = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<Message.StorageUploadResult>> _writes = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<Message.StorageThumbnailResult>> _thumbnails = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<Message.StorageMutationResult>> _mutations = new();
    private readonly ConcurrentDictionary<string, byte> _activeExplorerTransferIds = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _explorerResumeGate = new(1, 1);
    private ExplorerTransferJournal? _explorerJournal;
    private volatile ExplorerRoute? _route;
    private string? _mountedPeer;
    private int _activeExplorerFiles;
    private CancellationTokenSource _directLink = new();
    private readonly ConcurrentDictionary<string, string> _readRequests = new();
    private CancellationTokenSource? _mountLifetime;
    private CancellationTokenSource? _resumeLifetime;
    private Task _mountTask = Task.CompletedTask;
    private PhoneExplorer? _mount;
    private readonly object _explorerLogLock = new();
    private bool _explorerStopped;
    public string? ExplorerStatus { get; private set; }

    private void LogExplorer(string message)
    {
        try
        {
            var line = $"[{DateTimeOffset.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}";
            lock (_explorerLogLock)
            {
                File.AppendAllText(Path.Combine(_dataDirectory, "explorer.log"), line);
            }
        }
        catch { }
    }

    internal ExplorerTransferJournal ExplorerJournal =>
        _explorerJournal ??= new ExplorerTransferJournal(_dataDirectory);

    public void SetShowPhoneInExplorer(bool enabled)
    {
        Settings.ShowPhoneInExplorer = enabled;
        _settingsStore.Save(Settings);
        RefreshExplorer();
        if (!enabled)
        {
            _ = Task.Run(() => RunExplorerTempCleanup(isStartup: false));
        }
        NotifyStateChanged();
    }

    internal void OnExplorerPowerChanged(bool suspended)
    {
        if (!suspended) return;
        lock (_explorerGate)
        {
            _resumeLifetime?.Cancel();
            _directLink.Cancel();
            _directLink.Dispose();
            _directLink = new CancellationTokenSource();
        }
        foreach (var id in _activeExplorerTransferIds.Keys.ToList())
            _fileServer?.PauseExplorer(id);
        ExplorerJournal.PauseActiveTransfersForSuspendOrShutdown("system_suspend");
    }

    internal TempCleanupReport? RunExplorerTempCleanup(bool isStartup)
    {
        if (_fileServer is null) return null;
        string? activeFolder;
        lock (_explorerGate) activeFolder = _mount?.Folder;
        var active = new HashSet<string>(_activeExplorerTransferIds.Keys, StringComparer.Ordinal);
        return _fileServer.RunTempCleanup(
            ExplorerJournal,
            active,
            activeFolder,
            PhoneExplorer.CleanOldExplorerRoot,
            isStartup);
    }

    private void CleanupExplorerForUnpairedPeer(string? oldPeerId)
    {
        if (string.IsNullOrEmpty(oldPeerId)) return;
        var active = new HashSet<string>(_activeExplorerTransferIds.Keys, StringComparer.Ordinal);
        var removed = ExplorerJournal.RemoveForPeer(oldPeerId, active);
        int retained = 0;
        var reasons = new List<string>();
        foreach (var rec in removed)
        {
            if (!string.IsNullOrEmpty(rec.RetainedSourcePath))
                ExplorerTempCleanup.TrySafeDeleteRegularFile(rec.RetainedSourcePath, reasons, ref retained);
        }
        _fileServer?.CleanupForUnpairedPeer(oldPeerId);
        RunExplorerTempCleanup(isStartup: false);
    }

    private ExplorerRoute? CurrentExplorerRoute()
    {
        var transport = _router?.PreferredBulkTransportId;
        if (_explorerStopped || !Settings.ShowPhoneInExplorer || !IsPaired ||
            PairedAndroidFingerprintHex is not { } peer || _fileServer is null ||
            transport is not (TransportPriorityDefaults.Lan or TransportPriorityDefaults.Usb))
            return null;
        return new(peer, _activeLinkToken, transport, AndroidDeviceName);
    }

    private void RefreshExplorer()
    {
        lock (_explorerGate)
        {
            var next = CurrentExplorerRoute();
            bool canHold = _activeExplorerFiles > 0 && !_explorerStopped && Settings.ShowPhoneInExplorer &&
                IsPaired && _mountedPeer != null && PairedAndroidFingerprintHex == _mountedPeer && _fileServer != null;
            if (next == _route && (next != null || _mountedPeer == null || canHold))
            {
                if (next is null) ExplorerStatus = Settings.ShowPhoneInExplorer ? "offline" : null;
                return;
            }
            _route = next;
            _directLink.Cancel();
            _directLink.Dispose();
            _directLink = new CancellationTokenSource();
            _resumeLifetime?.Cancel();
            _resumeLifetime?.Dispose();
            _resumeLifetime = null;

            if (next != null)
            {
                _resumeLifetime = new CancellationTokenSource();
                var resumeToken = _resumeLifetime.Token;
                var resumeRoute = next;
                _ = Task.Run(() => ResumePendingExplorerTransfersAsync(resumeRoute, resumeToken));
            }

            if (canHold)
            {
                LogExplorer($"RefreshExplorer hold mount offline={next == null} activeFiles={_activeExplorerFiles}");
                _mount?.SetOffline(next == null);
                ExplorerStatus = next == null ? "offline" : null;
                return;
            }
            LogExplorer($"RefreshExplorer transition next={next?.Transport ?? "null"} peer={next?.Peer[..Math.Min(8, next.Peer.Length)] ?? "null"} activeFiles={_activeExplorerFiles}");
            _mountedPeer = next?.Peer;
            _mountLifetime?.Cancel();
            _mountLifetime?.Dispose();
            _mountLifetime = new CancellationTokenSource();
            var token = _mountLifetime.Token;
            var previous = _mountTask;
            ExplorerStatus = next is null && Settings.ShowPhoneInExplorer ? "offline" : null;
            _mountTask = Task.Run(async () =>
            {
                try { await previous.ConfigureAwait(false); } catch { }
                try
                {
                    var oldMount = _mount;
                    _mount = null;
                    if (oldMount is not null)
                    {
                        try { oldMount.Dispose(); }
                        catch (Exception ex) { LogExplorer($"Old mount dispose error: {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}"); }
                    }
                    if (next is null || token.IsCancellationRequested)
                    {
                        if (!_explorerStopped) RunExplorerTempCleanup(isStartup: false);
                        return;
                    }
                    ExplorerRoute Live()
                    {
                        token.ThrowIfCancellationRequested();
                        return _route is { } route && route.Peer == next.Peer ? route : throw new IOException("Phone offline");
                    }
                    Exception? lastMountEx = null;
                    for (int mountAttempt = 0; mountAttempt < 3 && !token.IsCancellationRequested; mountAttempt++)
                    {
                        if (mountAttempt > 0)
                            await Task.Delay(TimeSpan.FromSeconds(mountAttempt), token).ConfigureAwait(false);
                        try
                        {
                            _mount = await PhoneExplorer.OpenAsync(_dataDirectory, next.Name,
                                (directory, offset, ct) => ExplorerListAsync(Live(), directory, offset, ct),
                                (entry, deliver, progress, ct) => ExplorerReadAsync(Live(), "", entry.Name, entry, deliver, progress, CancellationToken.None, ct), token,
                                (directory, file, ct) => ExplorerWriteAsync(Live(), directory, file, ct),
                                status =>
                                {
                                    if (token.IsCancellationRequested) return;
                                    ExplorerStatus = status;
                                    NotifyStateChanged();
                                }, (entry, ct) => ExplorerThumbnailAsync(Live(), entry, ct),
                                (request, ct) => ExplorerMutateAsync(Live(), request, ct),
                                (directory, file, name, ct) => ExplorerWriteAsync(Live(), directory, file, ct, name),
                                durableRead: (vol, rel, entry, deliver, progress, explicitCancel, ct) =>
                                    ExplorerReadAsync(Live(), vol, rel, entry, deliver, progress, explicitCancel, ct),
                                durableUpload: (vol, parentRel, dirId, source, original, ct) =>
                                    ExplorerDurableUploadAsync(Live(), vol, parentRel, dirId, source, original, ct),
                                durableTree: (vol, parentRel, dirId, localFolder, adoptDir, adoptFile, ct) =>
                                    ExplorerDurableTreeUploadAsync(Live(), vol, parentRel, dirId, localFolder, adoptDir, adoptFile, ct),
                                log: LogExplorer);
                            lastMountEx = null;
                            break;
                        }
                        catch (Exception ex) when (!token.IsCancellationRequested)
                        {
                            lastMountEx = ex;
                            LogExplorer($"OpenAsync attempt {mountAttempt + 1} failed: {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}");
                        }
                    }
                    if (lastMountEx is not null) throw lastMountEx;
                    RunExplorerTempCleanup(isStartup: false);
                }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested) return;
                    ExplorerStatus = "error";
                    LogExplorer($"Explorer mount terminal error: {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}");
                    System.Diagnostics.Trace.TraceError("Explorer mount: {0}", ex.HResult);
                    NotifyStateChanged();
                }
            });
        }
    }

    private void StopExplorer()
    {
        LogExplorer("StopExplorer start");
        _explorerStopped = true;
        lock (_explorerGate)
        {
            _resumeLifetime?.Cancel();
            _resumeLifetime?.Dispose();
            _resumeLifetime = null;
        }
        foreach (var id in _activeExplorerTransferIds.Keys.ToList())
            _fileServer?.PauseExplorer(id);
        ExplorerJournal.PauseActiveTransfersForSuspendOrShutdown("app_shutdown");
        RefreshExplorer();
        if (!_mountTask.Wait(TimeSpan.FromSeconds(5)))
            LogExplorer("StopExplorer timed out waiting for mount task");
        else
            LogExplorer("StopExplorer done");
    }

    private bool ExplorerResponse(string id, Message message)
    {
        if (message is Message.StorageListResponse list && _lists.TryGetValue(id, out var pending))
        {
            pending.TrySetResult(list);
            return true;
        }
        if (message is Message.StorageDownloadResult result && _reads.TryGetValue(result.TransferId, out var read))
        {
            if (!result.Success && _readRequests.GetValueOrDefault(result.TransferId) == result.RequestId)
                read.TrySetException(TransferError(result.Error));
            return true;
        }
        return false;
    }

    private void ExplorerReady(string transferId, string path)
    {
        if (_reads.TryGetValue(transferId, out var pending) && pending.TrySetResult(path)) return;
        var record = ExplorerJournal.GetTransfer(transferId);
        var ledger = _fileServer?.GetUploadLedgerEntry(transferId);
        if (record is not null && ledger is { State: FileTransferLedgerState.Completed } && File.Exists(path))
        {
            ExplorerJournal.MarkCompleted(transferId, publicationConfirmed: true, deliveredToExplorer: false,
                stagingPath: path, sha256: ledger.Sha256);
            return;
        }
        RemoveExplorerStage(path);
    }

    private static void RemoveExplorerStage(string path)
    {
        try { if (File.Exists(path) && !ExplorerTempCleanup.IsReparsePoint(path)) File.Delete(path); } catch { }
        ExplorerTempCleanup.TryDeleteEmptyDirectory(Path.GetDirectoryName(path));
    }

    private Task SendExplorerAsync(ExplorerRoute route, Message message, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (route != CurrentExplorerRoute()) throw new IOException("Phone disconnected");
        return _router!.SendOnAsync(route.Transport, message, ct);
    }

    private async Task<Message.StorageListResponse> ExplorerListAsync(ExplorerRoute route, string directory, int offset, CancellationToken ct)
    {
        var request = new Message.StorageListRequest(Guid.NewGuid().ToString(), directory, offset);
        var pending = new TaskCompletionSource<Message.StorageListResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _lists[request.RequestId] = pending;
        try
        {
            await SendExplorerAsync(route, request, ct);
            return await pending.Task.WaitAsync(ct);
        }
        finally { _lists.TryRemove(request.RequestId, out _); }
    }

    private async Task<List<StorageEntry>> ListRemoteDirectoryAllAsync(ExplorerRoute route, string directoryId, CancellationToken ct)
    {
        var entries = new List<StorageEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int offset = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var page = await ExplorerListAsync(route, directoryId, offset, ct).ConfigureAwait(false);
            if (page.Error != null || page.DirectoryId != directoryId || page.Offset != offset || page.TotalCount > 100000)
                throw new IOException(page.Error ?? "Invalid directory page");
            foreach (var item in page.Entries)
            {
                if (directoryId.Length == 0 && !item.EntryId.StartsWith("volume-", StringComparison.Ordinal)) continue;
                if (item.Name.EndsWith(".skeinpart", StringComparison.OrdinalIgnoreCase)) continue;
                if (seen.Add(item.Name)) entries.Add(item);
            }
            offset += 250;
            if (offset >= page.TotalCount) return entries;
        }
    }

    private async Task<StorageEntry> ResolveRemotePathAsync(ExplorerRoute route, string volumeId, string relativePath, CancellationToken ct)
    {
        var roots = await ListRemoteDirectoryAllAsync(route, "", ct).ConfigureAwait(false);
        var current = roots.FirstOrDefault(e => e.EntryId == volumeId) ?? throw new IOException("source_missing");
        var norm = ExplorerTransferJournal.NormalizeRelativePath(relativePath);
        if (string.IsNullOrEmpty(norm)) return current;
        foreach (var segment in norm.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var children = await ListRemoteDirectoryAllAsync(route, current.EntryId, ct).ConfigureAwait(false);
            current = children.FirstOrDefault(e => string.Equals(e.Name, segment, StringComparison.OrdinalIgnoreCase))
                ?? throw new IOException("source_missing");
        }
        return current;
    }

    private async Task<byte[]> ExplorerThumbnailAsync(ExplorerRoute route, StorageEntry entry, CancellationToken ct)
    {
        var request = new Message.StorageThumbnailRequest(Guid.NewGuid().ToString(), entry.EntryId);
        var pending = new TaskCompletionSource<Message.StorageThumbnailResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _thumbnails[request.RequestId] = pending;
        try
        {
            await SendExplorerAsync(route, request, ct);
            var result = await pending.Task.WaitAsync(ct);
            if (result.EntryId != entry.EntryId || result.Error != null || result.ImageData.Length is 0 or > 524288)
                throw new IOException("No thumbnail");
            return result.ImageData;
        }
        finally { _thumbnails.TryRemove(request.RequestId, out _); }
    }

    private async Task ExplorerMutateAsync(ExplorerRoute route, Message.StorageMutationRequest request, CancellationToken ct)
    {
        var pending = new TaskCompletionSource<Message.StorageMutationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _mutations[request.RequestId] = pending;
        try
        {
            await SendExplorerAsync(route, request, ct);
            var result = await pending.Task.WaitAsync(ct);
            if (!result.Success) throw new IOException(result.Error ?? "Phone rejected the change");
        }
        finally { _mutations.TryRemove(request.RequestId, out _); }
    }

    internal sealed class InterruptedFile(string? reason) : IOException(reason);

    private static IOException TransferError(string? error) =>
        error?.Split(':')[0] is "INTERRUPTED" or "UNREACHABLE"
            ? new InterruptedFile(error) : new IOException(error ?? "Transfer not confirmed");

    private static bool IsTransientExplorerError(Exception ex, bool linkCancelled, bool hostStopped, bool explicitCancel)
    {
        if (explicitCancel) return false;
        if (hostStopped || linkCancelled) return true;
        if (ex is InterruptedFile or TimeoutException) return true;
        if (ex is OperationCanceledException) return true;
        if (ex is IOException io)
        {
            string msg = io.Message;
            if (msg.Contains("Phone offline", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("Phone disconnected", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("lan_required", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private async Task TransferExplorerAsync(ExplorerRoute initial, string entryId, CancellationToken ct,
        Func<ExplorerRoute, CancellationToken, Task> send,
        Func<ExplorerRoute, CancellationToken, Task>? verifyOverride = null)
    {
        lock (_explorerGate)
        {
            ct.ThrowIfCancellationRequested();
            _activeExplorerFiles++;
        }
        try
        {
            (ExplorerRoute?, CancellationToken) Current()
            {
                lock (_explorerGate) return (_route, _directLink.Token);
            }
            await RunExplorerAttemptsAsync(initial, Current,
                async token =>
                {
                    if (verifyOverride != null)
                    {
                        var (r, _) = Current();
                        await verifyOverride(r ?? throw new IOException("Phone offline"), token).ConfigureAwait(false);
                    }
                    else
                    {
                        await (_mount ?? throw new IOException("Phone offline")).VerifyResumeAsync(entryId, token).ConfigureAwait(false);
                    }
                },
                send, ct);
        }
        finally
        {
            bool shouldUnregisterOffline;
            lock (_explorerGate)
            {
                _activeExplorerFiles--;
                shouldUnregisterOffline = _activeExplorerFiles == 0 && _route == null;
            }
            if (shouldUnregisterOffline)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(200).ConfigureAwait(false);
                    RefreshExplorer();
                });
            }
        }
    }

    internal static async Task RunExplorerAttemptsAsync(ExplorerRoute initial,
        Func<(ExplorerRoute?, CancellationToken)> current, Func<CancellationToken, Task> verify,
        Func<ExplorerRoute, CancellationToken, Task> send, CancellationToken ct,
        TimeSpan? fastWindow = null, int maxFastAttempts = 3)
    {
        var window = fastWindow ?? TimeSpan.FromSeconds(45);
        for (int attempt = 0; ; attempt++)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(window);
            if (attempt > 0) await Task.Delay(TimeSpan.FromSeconds(attempt), wait.Token);
            ExplorerRoute? route;
            CancellationToken link;
            while (true)
            {
                (route, link) = current();
                if (route != null) break;
                await Task.Delay(200, wait.Token);
            }
            if (route.Peer != initial.Peer) throw new IOException("Phone changed");
            using var hop = CancellationTokenSource.CreateLinkedTokenSource(ct, link);
            try
            {
                if (attempt != 0 || route != initial)
                {
                    using var check = CancellationTokenSource.CreateLinkedTokenSource(hop.Token, wait.Token);
                    await verify(check.Token);
                }
                hop.Token.ThrowIfCancellationRequested();
                await send(route, hop.Token);
                return;
            }
            catch (Exception ex) when (attempt + 1 < maxFastAttempts && !ct.IsCancellationRequested &&
                (link.IsCancellationRequested || ex is InterruptedFile))
            {
            }
        }
    }

    private async Task ExplorerWriteAsync(ExplorerRoute route, string directory, FileStream file, CancellationToken ct, string? name = null)
    {
        var server = _fileServer ?? throw new IOException("Phone disconnected");
        string id = Guid.NewGuid().ToString();
        string? digest = null;
        await TransferExplorerAsync(route, directory, ct, async (current, token) =>
        {
            digest ??= await Lan.FileTransferHttpServer.ExplorerPrefixAsync(file, file.Length, token);
            var request = server.StageExplorer(file, directory, id, digest, token, name);
            var pending = new TaskCompletionSource<Message.StorageUploadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _writes[request.RequestId] = pending;
            try
            {
                await SendExplorerAsync(current, request, token);
                var result = await pending.Task.WaitAsync(token);
                if (result.TransferId != id) throw new IOException("Unexpected transfer");
                if (!result.Success) throw TransferError(result.Error);
            }
            finally
            {
                _writes.TryRemove(request.RequestId, out _);
                server.ReleaseExplorerOffer(request);
            }
        });
    }

    private async Task ExplorerDurableUploadAsync(
        ExplorerRoute route,
        string volumeId,
        string parentRelativePath,
        string directoryId,
        FileStream source,
        StorageEntry? originalIfReplace,
        CancellationToken ct)
    {
        var journal = ExplorerJournal;
        string fileName = Path.GetFileName(source.Name);
        string normParent = ExplorerTransferJournal.NormalizeRelativePath(parentRelativePath);
        string relPath = string.IsNullOrEmpty(normParent) ? fileName : $"{normParent}/{fileName}";

        ExplorerTransferRecord? existing = journal.FindUploadForTarget(route.Peer, volumeId, normParent, fileName);
        ExplorerTransferRecord record;

        if (existing is not null &&
            existing.IsReplace == (originalIfReplace != null) &&
            existing.SizeBytes == source.Length &&
            !string.IsNullOrEmpty(existing.RetainedSourcePath) &&
            File.Exists(existing.RetainedSourcePath))
        {
            string liveSha = await Lan.FileTransferHttpServer.ExplorerPrefixAsync(source, source.Length, ct).ConfigureAwait(false);
            if (string.Equals(liveSha, existing.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                record = existing;
            }
            else
            {
                journal.MarkCancelled(existing.TransferId, "source_replaced_locally");
                int r = 0; var reasons = new List<string>();
                ExplorerTempCleanup.TrySafeDeleteRegularFile(existing.RetainedSourcePath, reasons, ref r);
                record = await CreateDurableUploadRecordAsync(route.Peer, volumeId, normParent, relPath, fileName, source, originalIfReplace, null, ct).ConfigureAwait(false);
            }
        }
        else
        {
            if (originalIfReplace == null)
            {
                var before = await ListRemoteDirectoryAllAsync(route, directoryId, ct).ConfigureAwait(false);
                if (before.Any(e => string.Equals(e.Name, fileName, StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("Name conflict");
            }
            var activeBatch = journal.FindActiveBatchForDirectory(route.Peer, volumeId, normParent);
            record = await CreateDurableUploadRecordAsync(route.Peer, volumeId, normParent, relPath, fileName, source, originalIfReplace, activeBatch?.BatchId, ct).ConfigureAwait(false);
            if (activeBatch is not null)
                journal.AddFileToBatch(activeBatch.BatchId, record.TransferId);
        }

        await ExecuteDurableUploadAsync(record, route, ct).ConfigureAwait(false);
    }

    private async Task<ExplorerTransferRecord> CreateDurableUploadRecordAsync(
        string peerId,
        string volumeId,
        string parentRelativePath,
        string relativePath,
        string fileName,
        FileStream source,
        StorageEntry? originalIfReplace,
        string? batchId,
        CancellationToken ct)
    {
        var journal = ExplorerJournal;
        string transferId = Guid.NewGuid().ToString("D");
        var (retainedPath, sizeBytes, sha256) = await journal.RetainSourceAsync(source, transferId, ct).ConfigureAwait(false);
        var record = new ExplorerTransferRecord
        {
            TransferId = transferId,
            BatchId = batchId,
            PeerId = peerId,
            Direction = ExplorerTransferDirection.WindowsToAndroid,
            VolumeId = volumeId,
            RelativePath = relativePath,
            ParentRelativePath = parentRelativePath,
            FileName = fileName,
            SizeBytes = sizeBytes,
            SourceModifiedAtMs = new DateTimeOffset(File.GetLastWriteTimeUtc(source.Name), TimeSpan.Zero).ToUnixTimeMilliseconds(),
            Sha256 = sha256,
            LocalOriginalPath = source.Name,
            RetainedSourcePath = retainedPath,
            IsReplace = originalIfReplace != null,
            ExpectedTargetSize = originalIfReplace?.SizeBytes,
            ExpectedTargetModifiedAtMs = originalIfReplace?.ModifiedAt,
            StagingRemoteName = originalIfReplace != null ? $"skein-{Guid.NewGuid():N}.tmp" : null,
            State = ExplorerTransferState.WaitingForDevice
        };
        journal.UpsertTransfer(record);
        return record;
    }

    private async Task ExplorerDurableTreeUploadAsync(
        ExplorerRoute route,
        string volumeId,
        string parentRelativePath,
        string parentDirectoryId,
        string localFolderPath,
        Action<string, StorageEntry> adoptFolder,
        Action<FileStream, StorageEntry> adoptFile,
        CancellationToken ct)
    {
        var journal = ExplorerJournal;
        string rootName = Path.GetFileName(localFolderPath);
        string normParent = ExplorerTransferJournal.NormalizeRelativePath(parentRelativePath);
        string batchRootRel = string.IsNullOrEmpty(normParent) ? rootName : $"{normParent}/{rootName}";

        var existingBatch = journal.FindActiveBatchForDirectory(route.Peer, volumeId, batchRootRel);
        if (existingBatch == null)
        {
            var parentEntries = await ListRemoteDirectoryAllAsync(route, parentDirectoryId, ct).ConfigureAwait(false);
            if (parentEntries.Any(e => string.Equals(e.Name, rootName, StringComparison.OrdinalIgnoreCase)))
                throw new IOException("Name conflict");
        }

        var directories = new List<string> { batchRootRel };
        var localByRel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [batchRootRel] = localFolderPath };
        var filesToStage = new List<(string LocalPath, string ParentRel, string FileName)>();

        void ScanLocal(string dir, string rel)
        {
            ct.ThrowIfCancellationRequested();
            if (ExplorerTempCleanup.IsReparsePoint(dir)) return;
            foreach (var child in Directory.EnumerateFileSystemEntries(dir).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                if (ExplorerTempCleanup.IsReparsePoint(child)) continue;
                string childName = Path.GetFileName(child);
                string childRel = $"{rel}/{childName}";
                if (Directory.Exists(child))
                {
                    directories.Add(childRel);
                    localByRel[childRel] = child;
                    ScanLocal(child, childRel);
                }
                else if (File.Exists(child))
                {
                    if (childName.StartsWith("~$", StringComparison.Ordinal) ||
                        Path.GetExtension(childName).ToLowerInvariant() is ".tmp" or ".part" or ".crdownload")
                        continue;
                    filesToStage.Add((child, rel, childName));
                }
            }
        }
        ScanLocal(localFolderPath, batchRootRel);

        string batchId = existingBatch?.BatchId ?? Guid.NewGuid().ToString("D");
        var mergedDirs = existingBatch is null
            ? directories
            : existingBatch.Directories.Union(directories, StringComparer.OrdinalIgnoreCase).OrderBy(d => d.Count(c => c == '/')).ToList();
        var fileIds = existingBatch is null ? new List<string>() : new List<string>(existingBatch.FileTransferIds);

        var batch = existingBatch is null
            ? new ExplorerFolderBatch
            {
                BatchId = batchId,
                PeerId = route.Peer,
                Direction = ExplorerTransferDirection.WindowsToAndroid,
                VolumeId = volumeId,
                RootRelativePath = batchRootRel,
                Directories = mergedDirs,
                CreatedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                FileTransferIds = fileIds,
                State = ExplorerTransferState.Active
            }
            : existingBatch with { Directories = mergedDirs, State = ExplorerTransferState.Active };
        journal.UpsertBatch(batch);

        var localFileStreams = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (localPath, parentRel, fileName) in filesToStage)
        {
            ct.ThrowIfCancellationRequested();
            await using var fs = await OpenClosedLocalFileAsync(localPath, ct).ConfigureAwait(false);
            var existingRec = journal.FindUploadForTarget(route.Peer, volumeId, parentRel, fileName);
            if (existingRec is not null)
            {
                if (!fileIds.Contains(existingRec.TransferId, StringComparer.Ordinal))
                {
                    fileIds.Add(existingRec.TransferId);
                    journal.AddFileToBatch(batchId, existingRec.TransferId);
                }
                localFileStreams[existingRec.TransferId] = localPath;
                continue;
            }
            string rel = $"{parentRel}/{fileName}";
            var rec = await CreateDurableUploadRecordAsync(route.Peer, volumeId, parentRel, rel, fileName, fs, null, batchId, ct).ConfigureAwait(false);
            fileIds.Add(rec.TransferId);
            journal.AddFileToBatch(batchId, rec.TransferId);
            localFileStreams[rec.TransferId] = localPath;
        }

        await ExecuteFolderBatchAsync(journal.GetBatch(batchId)!, route, localByRel, localFileStreams, adoptFolder, adoptFile, ct).ConfigureAwait(false);
    }

    private static async Task<FileStream> OpenClosedLocalFileAsync(string path, CancellationToken ct)
    {
        for (;;)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, false);
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) == 32)
            {
                await Task.Delay(300, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task ExecuteFolderBatchAsync(
        ExplorerFolderBatch batch,
        ExplorerRoute route,
        Dictionary<string, string>? localDirsByRel,
        Dictionary<string, string>? localFilesByTransferId,
        Action<string, StorageEntry>? adoptFolder,
        Action<FileStream, StorageEntry>? adoptFile,
        CancellationToken ct)
    {
        var journal = ExplorerJournal;
        if (route.Peer != batch.PeerId) return;

        foreach (var dirRel in batch.Directories.OrderBy(d => d.Count(c => c == '/')))
        {
            ct.ThrowIfCancellationRequested();
            string normDir = ExplorerTransferJournal.NormalizeRelativePath(dirRel);
            if (batch.CreatedDirectories.Contains(normDir)) continue;

            int slash = normDir.LastIndexOf('/');
            string parentRel = slash > 0 ? normDir[..slash] : "";
            string dirName = slash > 0 ? normDir[(slash + 1)..] : normDir;

            var parentEntry = await ResolveRemotePathAsync(route, batch.VolumeId, parentRel, ct).ConfigureAwait(false);
            var existingChildren = await ListRemoteDirectoryAllAsync(route, parentEntry.EntryId, ct).ConfigureAwait(false);
            var existingDir = existingChildren.FirstOrDefault(e => string.Equals(e.Name, dirName, StringComparison.OrdinalIgnoreCase));
            StorageEntry savedDir;
            if (existingDir is not null)
            {
                if (!existingDir.IsDirectory) throw new IOException("Name conflict");
                savedDir = existingDir;
            }
            else
            {
                await ExplorerMutateAsync(route,
                    new Message.StorageMutationRequest(Guid.NewGuid().ToString(), "mkdir", [parentEntry.EntryId], "", dirName),
                    ct).ConfigureAwait(false);
                savedDir = (await ListRemoteDirectoryAllAsync(route, parentEntry.EntryId, ct).ConfigureAwait(false))
                    .Single(e => e.IsDirectory && string.Equals(e.Name, dirName, StringComparison.OrdinalIgnoreCase));
            }
            journal.MarkBatchDirectoryCreated(batch.BatchId, normDir);
            if (adoptFolder != null && localDirsByRel != null && localDirsByRel.TryGetValue(normDir, out var localDir))
                adoptFolder(localDir, savedDir);
        }

        var latestBatch = journal.GetBatch(batch.BatchId) ?? batch;
        foreach (var transferId in latestBatch.FileTransferIds)
        {
            ct.ThrowIfCancellationRequested();
            var rec = journal.GetTransfer(transferId);
            if (rec is null || rec.State == ExplorerTransferState.Completed) continue;
            if (rec.State is ExplorerTransferState.Failed or ExplorerTransferState.Cancelled) continue;

            var savedFile = await ExecuteDurableUploadAsync(rec, route, ct).ConfigureAwait(false);
            if (savedFile is not null && adoptFile != null &&
                localFilesByTransferId != null && localFilesByTransferId.TryGetValue(transferId, out var localPath) &&
                File.Exists(localPath))
            {
                try
                {
                    await using var adoptStream = new FileStream(localPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, 4096, false);
                    adoptFile(adoptStream, savedFile);
                }
                catch { }
            }
        }

        journal.RefreshBatchState(batch.BatchId);
    }

    private async Task<StorageEntry?> ExecuteDurableUploadAsync(ExplorerTransferRecord initialRecord, ExplorerRoute route, CancellationToken ct)
    {
        var server = _fileServer ?? throw new IOException("Phone disconnected");
        var journal = ExplorerJournal;
        var record = journal.GetTransfer(initialRecord.TransferId) ?? initialRecord;
        if (record.State == ExplorerTransferState.Completed) return null;
        if (route.Peer != record.PeerId) throw new IOException("Phone changed");

        if (!journal.CanAttemptNow(record, out var delay, out var stopReason))
        {
            if (stopReason is not null)
            {
                journal.MarkFailed(record.TransferId, stopReason);
                throw new IOException(stopReason);
            }
            if (delay > TimeSpan.Zero) await Task.Delay(delay, ct).ConfigureAwait(false);
        }

        if (string.IsNullOrEmpty(record.RetainedSourcePath) || !File.Exists(record.RetainedSourcePath) ||
            ExplorerTempCleanup.IsReparsePoint(record.RetainedSourcePath))
        {
            journal.MarkFailed(record.TransferId, "source_missing");
            throw new IOException("source_missing");
        }
        if (new FileInfo(record.RetainedSourcePath).Length != record.SizeBytes ||
            !string.Equals(SyncFolderManager.ComputeSha256(record.RetainedSourcePath), record.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            journal.MarkFailed(record.TransferId, "source_changed");
            throw new IOException("source_changed");
        }

        _activeExplorerTransferIds[record.TransferId] = 0;
        StorageEntry? confirmedSaved = null;
        try
        {
            await TransferExplorerAsync(route, record.VolumeId, ct, async (current, token) =>
            {
                var latest = journal.GetTransfer(record.TransferId) ?? record;
                if (!journal.CanAttemptNow(latest, out var attemptDelay, out var attemptStop))
                {
                    if (attemptStop is not null) throw new IOException(attemptStop);
                    if (attemptDelay > TimeSpan.Zero) await Task.Delay(attemptDelay, token).ConfigureAwait(false);
                }

                var parentDir = await ResolveRemotePathAsync(current, latest.VolumeId, latest.ParentRelativePath, token).ConfigureAwait(false);
                if (!parentDir.IsDirectory) throw new IOException("destination_missing");

                var before = await ListRemoteDirectoryAllAsync(current, parentDir.EntryId, token).ConfigureAwait(false);
                if (latest.IsReplace)
                {
                    var currentTarget = before.FirstOrDefault(e => !e.IsDirectory && string.Equals(e.Name, latest.FileName, StringComparison.OrdinalIgnoreCase));
                    if (latest.ReplaceMutationSent)
                    {
                        bool stageStillThere = latest.StagingRemoteName is not null &&
                            before.Any(e => string.Equals(e.Name, latest.StagingRemoteName, StringComparison.OrdinalIgnoreCase));
                        if (!stageStillThere && currentTarget is not null && currentTarget.SizeBytes == latest.SizeBytes)
                        {
                            confirmedSaved = currentTarget;
                            return;
                        }
                        throw new IOException("uncertain_replace");
                    }
                    if (currentTarget is null ||
                        currentTarget.SizeBytes != latest.ExpectedTargetSize ||
                        currentTarget.ModifiedAt != latest.ExpectedTargetModifiedAtMs)
                    {
                        if (latest.StagingRemoteName is not null)
                        {
                            var oldStage = before.FirstOrDefault(e => string.Equals(e.Name, latest.StagingRemoteName, StringComparison.OrdinalIgnoreCase));
                            if (oldStage is not null)
                                try { await ExplorerMutateAsync(current, new Message.StorageMutationRequest(Guid.NewGuid().ToString(), "delete", [oldStage.EntryId], "", ""), token).ConfigureAwait(false); } catch { }
                        }
                        throw new IOException("conflict_target_modified");
                    }
                }
                else if (latest.Attempts == 0 && before.Any(e => string.Equals(e.Name, latest.FileName, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new IOException("name_already_exists");
                }

                journal.RecordAttemptStarted(latest.TransferId);
                string remoteName = latest.IsReplace ? (latest.StagingRemoteName ?? throw new IOException("invalid_replace_state")) : latest.FileName;
                var request = server.StageExplorerRetained(latest.RetainedSourcePath!, remoteName, parentDir.EntryId, latest.TransferId, latest.Sha256!, token);
                var pending = new TaskCompletionSource<Message.StorageUploadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                _writes[request.RequestId] = pending;
                try
                {
                    await SendExplorerAsync(current, request, token).ConfigureAwait(false);
                    var result = await pending.Task.WaitAsync(token).ConfigureAwait(false);
                    if (result.TransferId != latest.TransferId) throw new IOException("Unexpected transfer");
                    if (!result.Success) throw TransferError(result.Error);
                }
                finally
                {
                    _writes.TryRemove(request.RequestId, out _);
                    server.ReleaseExplorerOffer(request);
                    if (server.TryTakeExplorerGetProgress(latest.TransferId, out var reqOffset, out var sentBytes) &&
                        (reqOffset > latest.ConfirmedOffset || sentBytes >= 4L * 1024 * 1024))
                    {
                        journal.RecordCheckpoint(latest.TransferId, Math.Max(latest.ConfirmedOffset, reqOffset), latest.PrefixSha256);
                    }
                }

                if (latest.IsReplace)
                {
                    var afterStage = await ListRemoteDirectoryAllAsync(current, parentDir.EntryId, token).ConfigureAwait(false);
                    var originalTarget = afterStage.FirstOrDefault(e => !e.IsDirectory && string.Equals(e.Name, latest.FileName, StringComparison.OrdinalIgnoreCase));
                    var stagedEntry = afterStage.FirstOrDefault(e => !e.IsDirectory && e.Name == remoteName && e.SizeBytes == latest.SizeBytes);
                    if (originalTarget is null || stagedEntry is null) throw new IOException("replace_staging_missing");
                    var version = $"{latest.ExpectedTargetSize}:{latest.ExpectedTargetModifiedAtMs}";
                    journal.MarkPublishing(latest.TransferId, replaceMutationSent: true);
                    try
                    {
                        await ExplorerMutateAsync(current,
                            new Message.StorageMutationRequest(Guid.NewGuid().ToString(), "replace", [originalTarget.EntryId, stagedEntry.EntryId], "", version),
                            token).ConfigureAwait(false);
                    }
                    catch
                    {
                        try { await ExplorerMutateAsync(current, new Message.StorageMutationRequest(Guid.NewGuid().ToString(), "delete", [stagedEntry.EntryId], "", ""), CancellationToken.None).ConfigureAwait(false); } catch { }
                        throw;
                    }
                }

                var after = await ListRemoteDirectoryAllAsync(current, parentDir.EntryId, token).ConfigureAwait(false);
                confirmedSaved = after.SingleOrDefault(e => !e.IsDirectory && string.Equals(e.Name, latest.FileName, StringComparison.OrdinalIgnoreCase) && e.SizeBytes == latest.SizeBytes)
                    ?? throw new IOException("File not found after upload");
            },
            verifyOverride: async (current, token) =>
            {
                var parentDir = await ResolveRemotePathAsync(current, record.VolumeId, record.ParentRelativePath, token).ConfigureAwait(false);
                if (!parentDir.IsDirectory) throw new IOException("destination_missing");
            }).ConfigureAwait(false);

            journal.MarkCompleted(record.TransferId, publicationConfirmed: true, deliveredToExplorer: true);
            int r = 0; var reasons = new List<string>();
            ExplorerTempCleanup.TrySafeDeleteRegularFile(record.RetainedSourcePath, reasons, ref r);
            if (_mount is not null)
            {
                try { await _mount.RefreshRemoteDirectoryAsync(record.VolumeId, record.ParentRelativePath, CancellationToken.None).ConfigureAwait(false); } catch { }
            }
            return confirmedSaved;
        }
        catch (Exception ex)
        {
            bool transient = IsTransientExplorerError(ex, _directLink.IsCancellationRequested || _route == null, _explorerStopped, false);
            if (transient)
            {
                long? observed = null;
                if (server.TryTakeExplorerGetProgress(record.TransferId, out var reqOffset, out var sentBytes))
                {
                    if (reqOffset > record.ConfirmedOffset) observed = reqOffset;
                    else if (sentBytes >= 4L * 1024 * 1024) observed = record.ConfirmedOffset + 1; // Progress made; Android will report exact Range on next GET.
                }
                journal.RecordTransientInterruption(record.TransferId, ex.Message, observedOffset: observed);
            }
            else
            {
                journal.MarkFailed(record.TransferId, ex.Message);
                int r = 0; var reasons = new List<string>();
                ExplorerTempCleanup.TrySafeDeleteRegularFile(record.RetainedSourcePath, reasons, ref r);
            }
            throw;
        }
        finally
        {
            _activeExplorerTransferIds.TryRemove(record.TransferId, out _);
        }
    }

    private async Task ResumePendingExplorerTransfersAsync(ExplorerRoute route, CancellationToken ct)
    {
        if (!await _explorerResumeGate.WaitAsync(0, ct).ConfigureAwait(false)) return;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
            if (_route != route || ct.IsCancellationRequested) return;

            var journal = ExplorerJournal;
            var batches = journal.PendingResumableBatches(route.Peer);
            var handledByBatch = new HashSet<string>(StringComparer.Ordinal);
            foreach (var batch in batches)
            {
                ct.ThrowIfCancellationRequested();
                if (_route != route) return;
                foreach (var fid in batch.FileTransferIds) handledByBatch.Add(fid);
                try
                {
                    ExplorerStatus = "sending";
                    NotifyStateChanged();
                    await ExecuteFolderBatchAsync(batch, route, null, null, null, null, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    System.Diagnostics.Trace.TraceWarning("Explorer batch resume ({0}): {1}", batch.BatchId, ex.Message);
                }
            }

            foreach (var upload in journal.PendingResumableUploads(route.Peer))
            {
                ct.ThrowIfCancellationRequested();
                if (_route != route) return;
                if (handledByBatch.Contains(upload.TransferId)) continue;
                try
                {
                    ExplorerStatus = "sending";
                    NotifyStateChanged();
                    await ExecuteDurableUploadAsync(upload, route, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    System.Diagnostics.Trace.TraceWarning("Explorer upload resume ({0}): {1}", upload.TransferId, ex.Message);
                }
            }

            if (_route == route && ExplorerStatus == "sending")
            {
                ExplorerStatus = null;
                NotifyStateChanged();
            }
            RunExplorerTempCleanup(isStartup: false);
        }
        catch (OperationCanceledException) { }
        finally
        {
            _explorerResumeGate.Release();
        }
    }

    private async Task ExplorerReadAsync(
        ExplorerRoute route,
        string volumeId,
        string relativePath,
        StorageEntry entry,
        Action<Stream> deliver,
        Action<long> progress,
        CancellationToken explicitCancel,
        CancellationToken ct)
    {
        var server = _fileServer ?? throw new IOException("Phone disconnected");
        var journal = ExplorerJournal;
        bool hasStablePath = !string.IsNullOrEmpty(volumeId);
        string normRel = ExplorerTransferJournal.NormalizeRelativePath(relativePath);

        string id;
        long verifiedOffset = 0;

        if (hasStablePath)
        {
            var existing = journal.FindDownloadForRemotePath(route.Peer, volumeId, normRel);
            if (existing is not null &&
                (existing.SizeBytes != entry.SizeBytes || existing.SourceModifiedAtMs != entry.ModifiedAt))
            {
                journal.MarkCancelled(existing.TransferId, "source_changed");
                server.Cancel(existing.TransferId);
                existing = null;
            }

            if (existing is not null)
            {
                if (server.TryGetCompletedExplorerStage(existing.TransferId, route.Peer, entry.SizeBytes, out var readyPath, out var readySha))
                {
                    var currentRemote = await ResolveRemotePathAsync(route, volumeId, normRel, ct).ConfigureAwait(false);
                    if (currentRemote.IsDirectory || currentRemote.SizeBytes != entry.SizeBytes || currentRemote.ModifiedAt != entry.ModifiedAt)
                    {
                        journal.MarkCancelled(existing.TransferId, "source_changed");
                        server.ConsumeExplorerStage(existing.TransferId, readyPath);
                        throw new IOException("Phone item changed");
                    }
                    ExplorerTransferJournal.EnsureFreeSpace(_dataDirectory, entry.SizeBytes + 16L * 1024 * 1024);
                    using (var readyStream = File.OpenRead(readyPath))
                        deliver(readyStream);
                    journal.MarkCompleted(existing.TransferId, publicationConfirmed: true, deliveredToExplorer: true, stagingPath: null, sha256: readySha);
                    server.ConsumeExplorerStage(existing.TransferId, readyPath);
                    return;
                }

                if (!server.TryVerifyExplorerPartial(existing.TransferId, route.Peer, out verifiedOffset, out var verifiedPrefix, out var partialErr))
                {
                    journal.MarkFailed(existing.TransferId, partialErr ?? "corrupted_partial");
                    throw new IOException(partialErr ?? "corrupted_partial");
                }
                if (!journal.CanAttemptNow(existing, out var delay, out var stopReason))
                {
                    if (stopReason is not null)
                    {
                        journal.MarkFailed(existing.TransferId, stopReason);
                        throw new IOException(stopReason);
                    }
                    if (delay > TimeSpan.Zero) await Task.Delay(delay, ct).ConfigureAwait(false);
                }
                id = existing.TransferId;
                journal.RecordCheckpoint(id, verifiedOffset, verifiedPrefix);
            }
            else
            {
                id = Guid.NewGuid().ToString("D");
                journal.UpsertTransfer(new ExplorerTransferRecord
                {
                    TransferId = id,
                    PeerId = route.Peer,
                    Direction = ExplorerTransferDirection.AndroidToWindows,
                    VolumeId = volumeId,
                    RelativePath = normRel,
                    ParentRelativePath = normRel.Contains('/') ? normRel[..normRel.LastIndexOf('/')] : "",
                    FileName = entry.Name,
                    SizeBytes = entry.SizeBytes,
                    SourceModifiedAtMs = entry.ModifiedAt,
                    State = ExplorerTransferState.WaitingForDevice
                });
            }
        }
        else
        {
            id = Guid.NewGuid().ToString("D");
        }

        long remaining = Math.Max(0, entry.SizeBytes - verifiedOffset);
        ExplorerTransferJournal.EnsureFreeSpace(_dataDirectory, entry.SizeBytes + remaining + 16L * 1024 * 1024);

        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _reads[id] = pending;
        _activeExplorerTransferIds[id] = 0;
        bool delivered = false;
        try
        {
            server.ExplorerProgress[id] = progress;
            await TransferExplorerAsync(route, entry.EntryId, ct, async (current, token) =>
            {
                if (pending.Task.IsCompletedSuccessfully) return;
                if (pending.Task.IsFaulted)
                    _reads[id] = pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

                StorageEntry activeEntry = entry;
                if (hasStablePath)
                {
                    var latest = journal.GetTransfer(id);
                    if (latest is not null && !journal.CanAttemptNow(latest, out var d, out var stop))
                    {
                        if (stop is not null) throw new IOException(stop);
                        if (d > TimeSpan.Zero) await Task.Delay(d, token).ConfigureAwait(false);
                    }
                    activeEntry = await ResolveRemotePathAsync(current, volumeId, normRel, token).ConfigureAwait(false);
                    if (activeEntry.IsDirectory || activeEntry.SizeBytes != entry.SizeBytes || activeEntry.ModifiedAt != entry.ModifiedAt)
                        throw new IOException("Phone item changed");
                    journal.RecordAttemptStarted(id);
                }

                var request = new Message.StorageDownloadRequest(Lan.FileTransferHttpServer.NewExplorerRequestId(), id, activeEntry.EntryId, Silent: true);
                _readRequests[id] = request.RequestId;
                server.ExpectBrowserUpload(request.RequestId, id, activeEntry.Name, activeEntry.SizeBytes, false,
                    BrowserUploadPurpose.Explorer, current.Peer, hasStablePath ? $"{volumeId}/{normRel}" : null, activeEntry.ModifiedAt);
                try
                {
                    await SendExplorerAsync(current, request, token).ConfigureAwait(false);
                    await pending.Task.WaitAsync(token).ConfigureAwait(false);
                }
                finally
                {
                    _readRequests.TryRemove(id, out _);
                    if (!pending.Task.IsCompletedSuccessfully)
                    {
                        server.InterruptExplorer(id);
                        if (hasStablePath && server.GetUploadLedgerEntry(id) is { } ledgerNow)
                            journal.RecordCheckpoint(id, ledgerNow.ConfirmedOffset, ledgerNow.PrefixSha256, ledgerNow.Sha256, ledgerNow.TemporaryPath);
                    }
                }
            },
            verifyOverride: hasStablePath
                ? async (current, token) =>
                {
                    var resolved = await ResolveRemotePathAsync(current, volumeId, normRel, token).ConfigureAwait(false);
                    if (resolved.IsDirectory || resolved.SizeBytes != entry.SizeBytes || resolved.ModifiedAt != entry.ModifiedAt)
                        throw new IOException("Phone item changed");
                }
                : null).ConfigureAwait(false);

            string stagePath = await pending.Task.ConfigureAwait(false);
            var completedLedger = server.GetUploadLedgerEntry(id);
            if (hasStablePath)
            {
                journal.MarkCompleted(id, publicationConfirmed: true, deliveredToExplorer: false,
                    stagingPath: stagePath, sha256: completedLedger?.Sha256);
            }
            using (var stream = File.OpenRead(stagePath))
                deliver(stream);
            delivered = true;
            if (hasStablePath) journal.MarkDelivered(id);
            server.ConsumeExplorerStage(id, stagePath);
        }
        catch (Exception ex)
        {
            if (pending.Task.IsCompletedSuccessfully && !delivered)
            {
                if (explicitCancel.IsCancellationRequested)
                {
                    server.ConsumeExplorerStage(id, pending.Task.Result);
                    if (hasStablePath) journal.MarkCancelled(id, "user_cancelled");
                }
            }
            else if (explicitCancel.IsCancellationRequested)
            {
                server.Cancel(id);
                if (hasStablePath) journal.MarkCancelled(id, "user_cancelled");
            }
            else if (IsTransientExplorerError(ex, _directLink.IsCancellationRequested || _route == null, _explorerStopped, false))
            {
                server.PauseExplorer(id);
                if (hasStablePath)
                {
                    var ledgerNow = server.GetUploadLedgerEntry(id);
                    journal.RecordTransientInterruption(id, ex.Message,
                        ledgerNow?.ConfirmedOffset, ledgerNow?.PrefixSha256, ledgerNow?.TemporaryPath);
                }
            }
            else
            {
                server.Cancel(id);
                if (hasStablePath) journal.MarkFailed(id, ex.Message);
            }
            throw;
        }
        finally
        {
            pending.TrySetCanceled();
            _reads.TryRemove(id, out _);
            server.ExplorerProgress.TryRemove(id, out _);
            _activeExplorerTransferIds.TryRemove(id, out _);
        }
    }
}
