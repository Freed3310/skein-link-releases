using SkeinLink.Core.Files;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows.Files;

namespace SkeinLink.Transports;

public sealed partial class SkeinLinkHost
{
    public string ResolveFileReceiveDirectory() =>
        WindowsShellFileActions.ResolveReceiveDirectory(Settings.FileDownloadDirectory, Settings.CreateSkeinLinkSubfolder);

    public string FileDownloadDisplayPath =>
        ResolveFileReceiveDirectory();

    public string ResolveMediaImportDirectory()
    {
        if (!string.IsNullOrWhiteSpace(Settings.MediaImportDirectory)) return Settings.MediaImportDirectory;
        return WindowsShellFileActions.GetDefaultPicturesSkeinLinkDirectory();
    }

    public string MediaImportDisplayPath => ResolveMediaImportDirectory();

    public void SendFiles(IEnumerable<string> filePaths)
    {
        if (!IsPaired || _fileServer is null) return;
        var list = filePaths.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) return;

        _ = Task.Run(async () =>
        {
            foreach (var path in list)
            {
                try
                {
                    var offer = _fileServer.OfferFile(path, AndroidDeviceName, PairedAndroidFingerprintHex, recordsHistory: true);
                    if (HasBulkConnection && _router is not null)
                    {
                        await _router.SendBulkControlAsync(offer).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    FeedbackToastRequested?.Invoke(ex.Message);
                    NotifyStateChanged();
                }
            }
        });
    }

    public void PauseFileTransfer(string transferId) => _fileServer?.Pause(transferId);

    public void ResumeFileTransfer(string transferId)
    {
        var msg = _fileServer?.Resume(transferId);
        if (msg is not null && HasBulkConnection && _router is not null)
        {
            _ = SendBulkControlBestEffortAsync(msg);
        }
    }

    public void CancelFileTransfer(string transferId) => _fileServer?.Cancel(transferId);

    public void ClearFileTransferHistory() => _fileServer?.ClearFinishedHistory();

    public void OpenLocalFile(string path) => WindowsShellFileActions.OpenFile(path);

    public void RevealLocalFile(string path) => WindowsShellFileActions.RevealInExplorer(path);

    public void SetFileDownloadDirectory(string? path)
    {
        Settings.FileDownloadDirectory = string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
        _settingsStore.Save(Settings);
        NotifyStateChanged();
    }

    public void SetCreateSkeinLinkSubfolder(bool enabled)
    {
        Settings.CreateSkeinLinkSubfolder = enabled;
        _settingsStore.Save(Settings);
        NotifyStateChanged();
    }

    public void SetMediaImportEnabled(bool enabled)
    {
        UpdateSettings(s =>
        {
            if (enabled && !s.MediaImportEnabled && string.Equals(s.MediaImportMode, "new", StringComparison.OrdinalIgnoreCase))
            {
                s.MediaImportSinceMillis = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }
            s.MediaImportEnabled = enabled;
        });
        MediaImport.Refresh();
    }

    public void SetMediaImportMode(string mode)
    {
        string normalized = string.Equals(mode, "all", StringComparison.OrdinalIgnoreCase) ? "all" : "new";
        UpdateSettings(s =>
        {
            if (normalized == "new" && s.MediaImportMode != "new")
            {
                s.MediaImportSinceMillis = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }
            s.MediaImportMode = normalized;
        });
        MediaImport.Refresh();
    }

    public void SetMediaImportDirectory(string? path)
    {
        Settings.MediaImportDirectory = string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
        _settingsStore.Save(Settings);
        MediaImport.Refresh();
        NotifyStateChanged();
    }

    public void SelectSyncFolder(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath)) return;
        string full = Path.GetFullPath(directoryPath);
        string? pendingId = SyncFolder.ResetForFolderChange();
        if (pendingId is not null) _fileServer?.Cancel(pendingId);
        Settings.SyncFolderPath = full;
        _settingsStore.Save(Settings);
        RestartSyncSchedulerIfNeeded();
        NotifyStateChanged();
    }

    public void DisableSyncFolder()
    {
        StopSyncScheduler();
        string? pendingId = SyncFolder.ResetForFolderChange();
        if (pendingId is not null) _fileServer?.Cancel(pendingId);
        Settings.SyncFolderPath = null;
        _settingsStore.Save(Settings);
        NotifyStateChanged();
    }

    public bool CanScanDocument => HasBulkConnection && !IsRemoteScanPending && !DocumentScan.IsActive;

    public async Task StartDocumentScanAsync()
    {
        if (!HasBulkConnection || _router is null)
        {
            DocumentScan.ShowConnectionRequired();
            return;
        }
        if (!CanScanDocument) return;
        var req = DocumentScan.Begin();
        if (req is null) return;
        await SendBulkControlBestEffortAsync(req).ConfigureAwait(false);
    }

    public void CancelDocumentScan()
    {
        string? id = DocumentScan.Cancel();
        if (id is not null) _fileServer?.Cancel(id);
    }

    public void DismissDocumentScan() => DocumentScan.Reset();

    public async Task<Message.DataPermissionStatus?> RequestAndroidDataPermissionsAsync(TimeSpan? timeout = null)
    {
        if (!HasBulkConnection || _router is null) return null;
        var reqId = Guid.NewGuid().ToString("D");
        var tcs = new TaskCompletionSource<Message.DataPermissionStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_stateLock) _pendingPermissionChecks[reqId] = tcs;

        try
        {
            await _router.SendBulkControlAsync(new Message.DataPermissionStatusRequest(reqId)).ConfigureAwait(false);
            using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(5));
            using var reg = cts.Token.Register(() => tcs.TrySetCanceled());
            return await tcs.Task.ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
        finally
        {
            lock (_stateLock) _pendingPermissionChecks.Remove(reqId);
        }
    }

    public Task OpenAndroidAppSettingsAsync() => SendBulkControlBestEffortAsync(Message.OpenAppSettings.Instance);

    public void LoadFileBrowserRoot() => _ = SendBrowserListRequestAsync(FileBrowser.InitialRequest());

    public void ResetFileBrowserToRoot() => _ = SendBrowserListRequestAsync(FileBrowser.FilesSectionRequest());

    public void OpenFileBrowserPhotos()
    {
        if (FileBrowser.PhotoSectionRequest() is { } req)
            _ = SendBrowserListRequestAsync(req);
    }

    public void RefreshFileBrowserPhotos()
    {
        if (FileBrowser.RefreshPhotoSectionRequest() is { } req)
            _ = SendBrowserListRequestAsync(req);
    }

    public void OpenFileBrowserDirectory(StorageEntry entry)
    {
        if (FileBrowser.OpenRequest(entry) is { } req)
            _ = SendBrowserListRequestAsync(req);
    }

    public void OpenFileBrowserSidebarEntry(StorageEntry entry)
    {
        if (FileBrowser.SidebarRequest(entry) is { } req)
            _ = SendBrowserListRequestAsync(req);
    }

    public void SelectFileBrowserMediaKind(MediaKind kind)
    {
        if (FileBrowser.SelectMediaKindRequest(kind) is { } req)
            _ = SendBrowserListRequestAsync(req);
    }

    public void FileBrowserBack()
    {
        if (FileBrowser.BackRequest() is { } req)
            _ = SendBrowserListRequestAsync(req);
    }

    public void FileBrowserForward()
    {
        if (FileBrowser.ForwardRequest() is { } req)
            _ = SendBrowserListRequestAsync(req);
    }

    public void ReloadFileBrowser()
    {
        if (FileBrowser.ReloadRequest() is { } req)
            _ = SendBrowserListRequestAsync(req);
    }

    public void LoadMoreFileBrowser()
    {
        if (FileBrowser.NextPageRequest() is { } req)
            _ = SendBrowserListRequestAsync(req);
    }

    public void OpenFileBrowserBreadcrumb(int index)
    {
        if (FileBrowser.BreadcrumbRequest(index) is { } req)
            _ = SendBrowserListRequestAsync(req);
    }

    public void RequestFileBrowserThumbnail(StorageEntry entry, int maxPixelSize = 256)
    {
        if (FileBrowser.RequestThumbnail(entry, maxPixelSize) is { } req)
            _ = SendBrowserThumbnailRequestAsync(req);
    }

    public void DownloadFileBrowserEntry(StorageEntry entry)
    {
        if (!HasBulkConnection || _router is null || _fileServer is null)
        {
            FileBrowser.FailDownload(null, null, "connection_required");
            return;
        }
        var dl = FileBrowser.BeginDownload(entry);
        if (dl is null) return;
        _fileServer.ExpectBrowserUpload(dl.RequestId, dl.TransferId, entry.Name, entry.SizeBytes, entry.IsDirectory, BrowserUploadPurpose.Download);
        _ = Task.Run(async () =>
        {
            try
            {
                await _router.SendBulkControlAsync(dl.Message).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _fileServer.CancelExpectedBrowserUpload(dl.TransferId);
                FileBrowser.FailDownload(dl.RequestId, dl.TransferId, ex.Message);
            }
        });
    }

    public void PreviewFileBrowserEntry(StorageEntry entry)
    {
        if (!HasBulkConnection || _router is null || _fileServer is null)
        {
            FileBrowser.FailPreview(null, null, "connection_required");
            return;
        }
        var pv = FileBrowser.BeginPreview(entry);
        if (pv is null) return;
        _fileServer.ExpectBrowserUpload(pv.RequestId, pv.TransferId, entry.Name, entry.SizeBytes, isDirectory: false, BrowserUploadPurpose.Preview);
        SchedulePreviewTimeout(pv.RequestId, pv.TransferId);
        _ = Task.Run(async () =>
        {
            try
            {
                await _router.SendBulkControlAsync(pv.Message).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                CancelPreviewTimeout();
                _fileServer.CancelExpectedBrowserUpload(pv.TransferId);
                FileBrowser.FailPreview(pv.RequestId, pv.TransferId, ex.Message);
            }
        });
    }

    public void UploadFilesToCurrentBrowserDirectory(IEnumerable<string> filePaths)
    {
        string destinationId = FileBrowser.CurrentLocation.Id;
        if (string.IsNullOrEmpty(destinationId))
        {
            FileBrowser.FailDownload(null, null, "open_folder_first");
            return;
        }
        if (!HasBulkConnection || _router is null || _fileServer is null)
        {
            FileBrowser.FailDownload(null, null, "connection_required");
            return;
        }
        var list = filePaths.Where(File.Exists).ToList();
        _ = Task.Run(async () =>
        {
            foreach (var path in list)
            {
                Message.FileOffer? offer = null;
                try
                {
                    offer = _fileServer.OfferFile(path, AndroidDeviceName, PairedAndroidFingerprintHex, recordsHistory: true);
                    var uploadReq = _fileServer.BindStorageUpload(offer.TransferId, Guid.NewGuid().ToString("D"), destinationId);
                    await _router.SendBulkControlAsync(uploadReq).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    if (offer is not null) _fileServer.FailOffer(offer.TransferId);
                    FileBrowser.FailDownload(null, null, ex.Message);
                }
            }
        });
    }

    public void CopyFileBrowserSelection() => FileBrowser.CopySelection();

    public void PasteFileBrowserSelection()
    {
        if (FileBrowser.PasteRequest() is { } req)
            _ = SendBrowserMutationRequestAsync(req);
    }

    public void DuplicateFileBrowserSelection()
    {
        if (FileBrowser.DuplicateRequest() is { } req)
            _ = SendBrowserMutationRequestAsync(req);
    }

    public void DeleteFileBrowserSelection()
    {
        if (FileBrowser.DeleteRequest() is { } req)
            _ = SendBrowserMutationRequestAsync(req);
    }

    public void RenameFileBrowserSelection(string newName)
    {
        if (FileBrowser.RenameRequest(newName) is { } req)
            _ = SendBrowserMutationRequestAsync(req);
    }

    private async Task SendBrowserListRequestAsync(Message.StorageListRequest req)
    {
        if (!HasBulkConnection || _router is null)
        {
            FileBrowser.FailListRequest(req.RequestId, "connection_required");
            return;
        }
        RegisterBrowserTimeout(req.RequestId, TimeSpan.FromSeconds(30), () =>
            FileBrowser.FailListRequest(req.RequestId, "timeout"));
        try
        {
            await _router.SendBulkControlAsync(req).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            CancelBrowserTimeout(req.RequestId);
            FileBrowser.FailListRequest(req.RequestId, ex.Message);
        }
    }

    private async Task SendBrowserThumbnailRequestAsync(Message.StorageThumbnailRequest req)
    {
        if (!HasBulkConnection || _router is null)
        {
            if (FileBrowser.FailThumbnail(req.RequestId) is { } next)
                _ = SendBrowserThumbnailRequestAsync(next);
            return;
        }
        RegisterBrowserTimeout(req.RequestId, TimeSpan.FromSeconds(15), () =>
        {
            if (FileBrowser.FailThumbnail(req.RequestId) is { } next)
                _ = SendBrowserThumbnailRequestAsync(next);
        });
        try
        {
            await _router.SendBulkControlAsync(req).ConfigureAwait(false);
        }
        catch
        {
            CancelBrowserTimeout(req.RequestId);
            if (FileBrowser.FailThumbnail(req.RequestId) is { } next)
                _ = SendBrowserThumbnailRequestAsync(next);
        }
    }

    private async Task SendBrowserMutationRequestAsync(Message.StorageMutationRequest req)
    {
        if (!HasBulkConnection || _router is null)
        {
            FileBrowser.FailMutation(req.RequestId, "connection_required");
            return;
        }
        var timeout = req.Action == "rename" ? TimeSpan.FromSeconds(15) : TimeSpan.FromMinutes(10);
        RegisterBrowserTimeout(req.RequestId, timeout, () =>
            FileBrowser.FailMutation(req.RequestId, "timeout"));
        try
        {
            await _router.SendBulkControlAsync(req).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            CancelBrowserTimeout(req.RequestId);
            FileBrowser.FailMutation(req.RequestId, ex.Message);
        }
    }

    private void RegisterBrowserTimeout(string requestId, TimeSpan delay, Action onTimeout)
    {
        var cts = new CancellationTokenSource();
        lock (_stateLock)
        {
            if (_browserRequestTimeouts.Remove(requestId, out var old))
            {
                old.Cancel();
                old.Dispose();
            }
            _browserRequestTimeouts[requestId] = cts;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delay, cts.Token).ConfigureAwait(false);
                bool removed;
                lock (_stateLock) removed = _browserRequestTimeouts.Remove(requestId);
                if (removed) onTimeout();
            }
            catch (OperationCanceledException) { }
        });
    }

    private void CancelBrowserTimeout(string requestId)
    {
        CancellationTokenSource? cts;
        lock (_stateLock) _browserRequestTimeouts.Remove(requestId, out cts);
        if (cts is not null) { cts.Cancel(); cts.Dispose(); }
    }

    private void SchedulePreviewTimeout(string requestId, string transferId)
    {
        CancelPreviewTimeout();
        var cts = new CancellationTokenSource();
        _previewTimeoutCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(60), cts.Token).ConfigureAwait(false);
                while (_fileServer?.IsUploadActive(transferId, TimeSpan.FromSeconds(60)) == true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), cts.Token).ConfigureAwait(false);
                }
                _fileServer?.CancelExpectedBrowserUpload(transferId);
                _fileServer?.Cancel(transferId);
                FileBrowser.FailPreview(requestId, transferId, "timeout");
            }
            catch (OperationCanceledException) { }
        });
    }

    private void CancelPreviewTimeout()
    {
        _previewTimeoutCts?.Cancel();
        _previewTimeoutCts?.Dispose();
        _previewTimeoutCts = null;
    }

    private async Task FlushPendingOutgoingOffersAsync()
    {
        if (!HasBulkConnection || _router is null || _fileServer is null) return;
        foreach (var offer in _fileServer.PendingOfferMessages(PairedAndroidFingerprintHex))
        {
            try { await _router.SendBulkControlAsync(offer).ConfigureAwait(false); }
            catch { break; }
        }
    }

    private void RestartSyncSchedulerIfNeeded()
    {
        StopSyncScheduler();
        string? dir = Settings.SyncFolderPath;
        if (!HasBulkConnection || string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;

        var scheduler = new SyncFolderScheduler(
            dir,
            d =>
            {
                try { return new WindowsSyncFolderWatcher(d); }
                catch { return null; }
            },
            CheckAndSendSyncFolderAsync);
        _syncScheduler = scheduler;
        scheduler.Start();
    }

    private void StopSyncScheduler()
    {
        _syncScheduler?.Dispose();
        _syncScheduler = null;
    }

    private async Task<SyncFolderCheckResult> CheckAndSendSyncFolderAsync()
    {
        if (!HasBulkConnection || _router is null || _fileServer is null) return SyncFolderCheckResult.Unchanged;
        string? dir = Settings.SyncFolderPath;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return SyncFolderCheckResult.Failed;
        if (SyncFolder.HasPendingOutgoing) return SyncFolderCheckResult.AwaitingTransfer;

        try
        {
            var prepared = await Task.Run(() => SyncFolder.PreparePackage(dir, DeviceId)).ConfigureAwait(false);
            if (prepared is null) return SyncFolderCheckResult.Unchanged;

            var offer = _fileServer.OfferFile(
                prepared.PackagePath,
                AndroidDeviceName,
                PairedAndroidFingerprintHex,
                mimeTypeOverride: SyncFolderConstants.PackageMime,
                recordsHistory: false);
            SyncFolder.RecordOutgoing(offer.TransferId, prepared.Manifest);
            SyncFolder.DiscardPreparedPackage(prepared.PackagePath);
            await _router.SendBulkControlAsync(offer).ConfigureAwait(false);
            return SyncFolderCheckResult.AwaitingTransfer;
        }
        catch (Exception ex)
        {
            SyncFolder.ReportError(ex.Message);
            return SyncFolderCheckResult.Failed;
        }
    }
}
