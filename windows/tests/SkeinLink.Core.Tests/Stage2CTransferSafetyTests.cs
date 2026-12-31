using System.IO.Compression;
using System.Text;
using SkeinLink.Core.Files;
using SkeinLink.Core.Protocol;
using Xunit;

namespace SkeinLink.Core.Tests;

public sealed class Stage2CTransferSafetyTests : IDisposable
{
    private readonly string _tempDir;

    public Stage2CTransferSafetyTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"slw_2c_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static byte[] MakeFtyp(string brand)
    {
        var bytes = new byte[16];
        bytes[3] = 0x10;
        Encoding.ASCII.GetBytes("ftyp").CopyTo(bytes, 4);
        Encoding.ASCII.GetBytes(brand).CopyTo(bytes, 8);
        return bytes;
    }

    [Fact]
    public void MediaFileValidatorAcceptsValidFormatsAndRejectsMismatches()
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01];
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];
        byte[] mp4 = MakeFtyp("isom");
        byte[] heic = MakeFtyp("heic");
        byte[] avif = MakeFtyp("avif");

        MediaFileValidator.ValidateMediaHeader(jpeg, "image/jpeg");
        MediaFileValidator.ValidateMediaHeader(png, "image/png");
        MediaFileValidator.ValidateMediaHeader(mp4, "video/mp4");
        MediaFileValidator.ValidateMediaHeader(heic, "image/heic");
        MediaFileValidator.ValidateMediaHeader(avif, "image/avif");

        Assert.Throws<MismatchedMediaException>(() => MediaFileValidator.ValidateMediaHeader(mp4, "image/jpeg"));
        Assert.Throws<MismatchedMediaException>(() => MediaFileValidator.ValidateMediaHeader(mp4, "image/png"));
        Assert.Throws<MismatchedMediaException>(() => MediaFileValidator.ValidateMediaHeader(mp4, "image/heic"));
        Assert.Throws<MismatchedMediaException>(() => MediaFileValidator.ValidateMediaHeader(jpeg, "video/mp4"));
        Assert.Throws<MismatchedMediaException>(() => MediaFileValidator.ValidateMediaHeader(png, "image/jpeg"));
        Assert.Throws<MismatchedMediaException>(() => MediaFileValidator.ValidateMediaHeader([], "image/jpeg"));
    }

    [Fact]
    public void MediaFileValidatorChecksPdfBounds()
    {
        string good = Path.Combine(_tempDir, "good.pdf");
        File.WriteAllText(good, "%PDF-1.4\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF\n");
        Assert.True(MediaFileValidator.IsValidPdfFile(good));

        string bad = Path.Combine(_tempDir, "bad.pdf");
        File.WriteAllText(bad, "NOT A PDF AT ALL");
        Assert.False(MediaFileValidator.IsValidPdfFile(bad));

        string truncated = Path.Combine(_tempDir, "trunc.pdf");
        File.WriteAllText(truncated, "%PDF-1.4\nno eof marker");
        Assert.False(MediaFileValidator.IsValidPdfFile(truncated));
    }

    private sealed class FakeMediaTransport : IMediaImportTransport
    {
        public bool IsConnected { get; set; } = true;
        public string? CurrentPeerId { get; set; } = "android-1";
        public string CurrentLinkToken { get; set; } = "link-1";
        public List<Message> Sent { get; } = [];
        public List<string> ExpectedTransferIds { get; } = [];
        public List<string> CancelledTransfers { get; } = [];
        public Dictionary<string, DateTimeOffset> LastActivity { get; } = new();

        public Task SendAsync(Message message, CancellationToken ct = default)
        {
            Sent.Add(message);
            return Task.CompletedTask;
        }

        public void ExpectBrowserUpload(string requestId, string transferId, string fileName, long sizeBytes, bool isDirectory, BrowserUploadPurpose purpose)
            => ExpectedTransferIds.Add(transferId);

        public void CancelExpectedBrowserUpload(string transferId) => CancelledTransfers.Add(transferId);
        public void CancelTransfer(string transferId) => CancelledTransfers.Add(transferId);
        public DateTimeOffset? GetBrowserUploadLastActivity(string transferId) =>
            LastActivity.TryGetValue(transferId, out var dt) ? dt : null;
    }

    [Theory]
    [InlineData(500, false)]
    [InlineData(2000, true)]
    public async Task SkippedWarningOnlyForCurrentSelection(long addedAt, bool shouldWarn)
    {
        var ledger = new MediaImportLedger(_tempDir);
        var transport = new FakeMediaTransport();
        var options = new MediaImportOptions { Enabled = true, Mode = "new", SinceMillis = 1000, DestinationDirectory = _tempDir };
        var entry = new StorageEntry("e1", "photo.jpg", "image/jpeg", 16, 1000, false, AddedAt: addedAt);
        ledger.RecordFailure(entry, _tempDir, "android-1");
        using var coordinator = new MediaImportCoordinator(ledger, transport, () => options);
        await coordinator.TickAsync();
        var list = Assert.IsType<Message.StorageListRequest>(Assert.Single(transport.Sent));
        coordinator.HandleMessage(new Message.StorageListResponse(list.RequestId, "media:all", "", "Photos", 0, 1, [entry]));
        Assert.Equal(shouldWarn ? "some_files_skipped" : null, coordinator.LastError);
        Assert.Single(transport.Sent);
        Assert.True(ledger.IsFailed(entry, _tempDir, "android-1"));
    }

    [Fact]
    public async Task MediaImportRejectsSpoofedMp4AsJpegAndNeverRepeatsOverVirtualHours()
    {
        var clock = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
        var stateDir = Path.Combine(_tempDir, "state-spoof");
        var destDir = Path.Combine(_tempDir, "pictures-spoof");
        var stageDir = Path.Combine(_tempDir, "stage-spoof");
        Directory.CreateDirectory(stageDir);

        var ledger = new MediaImportLedger(stateDir);
        var transport = new FakeMediaTransport();
        var options = new MediaImportOptions { Enabled = true, Mode = "all", DestinationDirectory = destDir };

        using var coordinator = new MediaImportCoordinator(
            ledger, transport, () => options, () => clock, (_, ct) => Task.Delay(Timeout.Infinite, ct));

        await coordinator.TickAsync();
        var listReq = Assert.IsType<Message.StorageListRequest>(Assert.Single(transport.Sent));

        var badEntry = new StorageEntry("e1", "photo.jpg", "image/jpeg", 16, 1000, false, AddedAt: 2000);
        Assert.True(coordinator.HandleMessage(new Message.StorageListResponse(
            listReq.RequestId, "media:all", "", "Photos", 0, 1, [badEntry])));

        await Task.Delay(30);
        var dlReq = transport.Sent.OfType<Message.StorageDownloadRequest>().Single();

        string stagedFile = Path.Combine(stageDir, "photo.jpg");
        File.WriteAllBytes(stagedFile, MakeFtyp("isom"));
        coordinator.FinishMediaImport(dlReq.TransferId, stagedFile);

        Assert.Empty(Directory.Exists(destDir) ? Directory.GetFiles(destDir) : []);
        Assert.True(ledger.IsFailed(badEntry, destDir, "android-1"));
        Assert.Equal(0, coordinator.ImportedCount);

        coordinator.FinishMediaImport(dlReq.TransferId, stagedFile);
        Assert.Equal(0, coordinator.ImportedCount);

        int dlCountBefore = transport.Sent.OfType<Message.StorageDownloadRequest>().Count();
        for (int hour = 1; hour <= 5; hour++)
        {
            clock = clock.AddHours(1);
            await coordinator.TickAsync();
            var nextList = transport.Sent.OfType<Message.StorageListRequest>().Last();
            coordinator.HandleMessage(new Message.StorageListResponse(
                nextList.RequestId, "media:all", "", "Photos", 0, 1, [badEntry]));
            await Task.Delay(10);
        }
        Assert.Equal(dlCountBefore, transport.Sent.OfType<Message.StorageDownloadRequest>().Count());
    }

    [Fact]
    public async Task MediaImportPreservesTransferIdAcrossReconnectAndEnforcesFiniteRetryLimit()
    {
        var clock = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
        var stateDir = Path.Combine(_tempDir, "state-retry");
        var destDir = Path.Combine(_tempDir, "pictures-retry");
        var ledger = new MediaImportLedger(stateDir);
        var transport = new FakeMediaTransport();
        var options = new MediaImportOptions { Enabled = true, Mode = "all", DestinationDirectory = destDir };

        using var coordinator = new MediaImportCoordinator(
            ledger, transport, () => options, () => clock, (_, ct) => Task.Delay(Timeout.Infinite, ct));

        await coordinator.TickAsync();
        var listReq = Assert.IsType<Message.StorageListRequest>(transport.Sent.Single());
        var entry = new StorageEntry("e2", "pic.png", "image/png", 1024, 1000, false, AddedAt: 2000);
        coordinator.HandleMessage(new Message.StorageListResponse(
            listReq.RequestId, "media:all", "", "Photos", 0, 1, [entry]));
        await Task.Delay(30);

        var firstDl = transport.Sent.OfType<Message.StorageDownloadRequest>().Single();

        transport.CurrentLinkToken = "link-2";
        coordinator.Refresh();
        await Task.Delay(30);
        var afterReconnect = transport.Sent.OfType<Message.StorageDownloadRequest>().ToList();
        Assert.Equal(2, afterReconnect.Count);
        Assert.Equal(firstDl.TransferId, afterReconnect[1].TransferId);

        for (int i = 0; i < 10; i++)
        {
            clock = clock.AddMinutes(15);
            await coordinator.TickAsync();
            await Task.Delay(10);
        }

        var allDls = transport.Sent.OfType<Message.StorageDownloadRequest>().ToList();
        Assert.All(allDls, d => Assert.Equal(firstDl.TransferId, d.TransferId));
        Assert.Equal(2 + MediaImportCoordinator.MaxTransientRetries, allDls.Count);
        Assert.Equal("retry_budget_exhausted", coordinator.LastError);
    }

    [Fact]
    public void SafeZipArchiveAcceptsValidAndRejectsTraversal()
    {
        string validZip = Path.Combine(_tempDir, "valid.zip");
        using (var fs = new FileStream(validZip, FileMode.Create))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var e = zip.CreateEntry("sub/hello.txt");
            using var s = e.Open();
            s.Write(Encoding.UTF8.GetBytes("hello world"));
        }
        string outDir = Path.Combine(_tempDir, "extract-ok");
        SafeZipArchive.ExtractValidated(validZip, outDir);
        Assert.Equal("hello world", File.ReadAllText(Path.Combine(outDir, "sub", "hello.txt")));

        string evilZip = Path.Combine(_tempDir, "evil.zip");
        using (var fs = new FileStream(evilZip, FileMode.Create))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var e = zip.CreateEntry("../escape.txt");
            using var s = e.Open();
            s.Write(Encoding.UTF8.GetBytes("boom"));
        }
        Assert.Throws<InvalidFolderArchiveException>(() => SafeZipArchive.Validate(evilZip));
    }

    [Fact]
    public void SyncFolderManagerRoundTripsDetectsConflictAndIdempotentlyReplaysBatch()
    {
        string stateA = Path.Combine(_tempDir, "sync-state-a");
        string stateB = Path.Combine(_tempDir, "sync-state-b");
        string dirA = Path.Combine(_tempDir, "sync-dir-a");
        string dirB = Path.Combine(_tempDir, "sync-dir-b");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);

        var mgrA = new SyncFolderManager(stateA);
        var mgrB = new SyncFolderManager(stateB);

        File.WriteAllText(Path.Combine(dirA, "note.txt"), "hello from A");
        var pkg = mgrA.PreparePackage(dirA, "pc-a");
        Assert.NotNull(pkg);
        mgrA.RecordOutgoing("tx-1", pkg.Manifest);
        mgrA.ApplyResult("tx-1", success: true, error: null);

        mgrB.ApplyPackage(pkg.PackagePath, dirB, "PC-A");
        Assert.Equal("hello from A", File.ReadAllText(Path.Combine(dirB, "note.txt")));

        File.WriteAllText(Path.Combine(dirB, "note.txt"), "local change on B");
        mgrB.ApplyPackage(pkg.PackagePath, dirB, "PC-A");
        Assert.Equal("local change on B", File.ReadAllText(Path.Combine(dirB, "note.txt")));

        File.WriteAllText(Path.Combine(dirA, "note.txt"), "conflicting edit A");
        var pkg2 = mgrA.PreparePackage(dirA, "pc-a");
        Assert.NotNull(pkg2);
        mgrB.ApplyPackage(pkg2.PackagePath, dirB, "PC-A");
        Assert.True(Directory.GetFiles(dirB, "note (conflict*).txt").Length == 1);
    }

    [Fact]
    public void DocumentScanStoreFollowsHappyPathAndRejectsInvalidPdf()
    {
        string storeDir = Path.Combine(_tempDir, "doc-scan");
        var transfers = new FileTransferStore(storeDir);
        using var scan = new DocumentScanStore(transfers);

        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var req = scan.Begin(nowMs);
        Assert.NotNull(req);
        Assert.Equal("document", req.Mode);
        Assert.Equal(DocumentScanPhase.Waiting, scan.Phase);

        Assert.True(scan.AcceptResult(req.RequestId, "document", "PDF", req.RequestId, null, nowMs + 1000));
        Assert.Equal(DocumentScanPhase.Receiving, scan.Phase);

        string pdfPath = Path.Combine(_tempDir, "scanned.pdf");
        File.WriteAllText(pdfPath, "%PDF-1.4\n1 0 obj<<>>endobj\n%%EOF\n");
        transfers.Begin(new FileTransferItem
        {
            Id = req.RequestId,
            FileName = "scanned.pdf",
            MimeType = "application/pdf",
            SizeBytes = new FileInfo(pdfPath).Length,
            Direction = FileTransferDirection.Received,
            State = FileTransferState.Completed,
            Progress = 1,
            LocalPath = pdfPath
        });

        Assert.Equal(DocumentScanPhase.Ready, scan.Phase);
        Assert.Equal(pdfPath, scan.FilePath);

        scan.Reset();
        var req2 = scan.Begin(nowMs + 2000)!;
        string badPath = Path.Combine(_tempDir, "corrupt.pdf");
        File.WriteAllText(badPath, "CORRUPT");
        transfers.Begin(new FileTransferItem
        {
            Id = req2.RequestId,
            FileName = "corrupt.pdf",
            MimeType = "application/pdf",
            SizeBytes = 7,
            Direction = FileTransferDirection.Received,
            State = FileTransferState.Completed,
            Progress = 1,
            LocalPath = badPath
        });
        Assert.Equal(DocumentScanPhase.Failed, scan.Phase);
        Assert.Equal("invalid_pdf", scan.Error);
    }

    [Fact]
    public void PhoneFilesDistinguishesCachedVolumeFromFreshRoot()
    {
        var browser = new FileBrowserStore();
        var initial = browser.InitialRequest();
        var volume = new StorageEntry("volume-1", "Internal storage", "inode/directory", 0, 100, true);
        browser.ApplyListResponse(new Message.StorageListResponse(initial.RequestId, "", "", "Storage", 0, 1, [volume]));
        var root = browser.FilesSectionRequest();
        Assert.True(browser.IsLoadingRoot);
        Assert.Equal(volume, Assert.Single(browser.SortedEntries));
        browser.ApplyListResponse(new Message.StorageListResponse(root.RequestId, "", "", "Storage", 0, 0, []));
        Assert.False(browser.IsLoadingRoot);
        Assert.Empty(browser.SortedEntries);
        browser.FailListRequest(browser.FilesSectionRequest().RequestId, "connection_required");
        Assert.False(browser.IsLoadingRoot);
        Assert.Equal("connection_required", browser.Error);
    }

    [Fact]
    public async Task NewMediaImportSkipsFilesAddedBeforeTheNewComputer()
    {
        var transport = new FakeMediaTransport();
        var options = new MediaImportOptions { Mode = "new", SinceMillis = 2000, DestinationDirectory = Path.Combine(_tempDir, "new") };
        using var coordinator = new MediaImportCoordinator(new MediaImportLedger(_tempDir), transport, () => options);
        await coordinator.TickAsync();
        Assert.Empty(transport.Sent);
        options.Enabled = true;
        await coordinator.TickAsync();
        var request = Assert.IsType<Message.StorageListRequest>(Assert.Single(transport.Sent));
        Assert.Equal(2000L, request.MediaSyncSince);
        var old = new StorageEntry("old", "old.jpg", "image/jpeg", 12, 1000, false, AddedAt: 1000);
        var fresh = new StorageEntry("fresh", "fresh.jpg", "image/jpeg", 12, 3000, false, AddedAt: 3000);
        coordinator.HandleMessage(new Message.StorageListResponse(request.RequestId, "media:all", "", "Photos", 0, 2, [old, fresh]));
        Assert.Equal("fresh", Assert.Single(transport.Sent.OfType<Message.StorageDownloadRequest>()).EntryId);
    }

    [Fact]
    public void FileBrowserMediaSortsNewestFirstByCaptureDateIgnoringFolderNameSort()
    {
        var store = new FileBrowserStore();
        var rootReq = store.InitialRequest();
        store.ApplyListResponse(new Message.StorageListResponse(
            rootReq.RequestId, "", "", "Storage", 0, 2,
            [
                new StorageEntry("volume-1", "Internal", "inode/directory", 0, 100, true),
                new StorageEntry("media:all", "Photos & Videos", "inode/directory", 0, 100, true)
            ], null));

        var photoReq = store.PhotoSectionRequest()!;
        Assert.Equal("media:all", photoReq.DirectoryId);
        store.ApplyListResponse(new Message.StorageListResponse(
            photoReq.RequestId, "media:all", "", "Photos & Videos", 0, 3,
            [
                new StorageEntry("a", "AAA_oldest.jpg", "image/jpeg", 10, ModifiedAt: 1000, IsDirectory: false, TakenAt: 1000),
                new StorageEntry("z", "ZZZ_newest_by_taken.jpg", "image/jpeg", 10, ModifiedAt: 2000, IsDirectory: false, TakenAt: 9000),
                new StorageEntry("m", "MMM_middle_by_modified.jpg", "image/jpeg", 10, ModifiedAt: 5000, IsDirectory: false, TakenAt: 0),
                new StorageEntry("media:albums", "Albums", "inode/directory", 0, 100, true)
            ], null));

        var images = store.SortedEntries.Where(e => !e.IsDirectory).ToList();
        Assert.Equal(["z", "m", "a"], images.Select(e => e.EntryId).ToArray());

        Assert.DoesNotContain(store.FilteredEntries, e => e.EntryId == "media:albums");
    }

    [Fact]
    public void FileBrowserPhotoSectionReloadsWhenEmptyOrReturningFromRoot()
    {
        var store = new FileBrowserStore();
        var req1 = store.PhotoSectionRequest()!;
        Assert.Equal("", req1.DirectoryId);
        Assert.True(store.IsPendingPhotoOpen);

        var (nextList, _, _) = store.ApplyListResponse(new Message.StorageListResponse(
            req1.RequestId, "", "", "Storage", 0, 1,
            [new StorageEntry("media:all", "Photos & Videos", "inode/directory", 0, 100, true)], null));
        Assert.NotNull(nextList);
        Assert.Equal("media:all", nextList!.DirectoryId);

        store.ApplyListResponse(new Message.StorageListResponse(
            nextList.RequestId, "media:all", "", "Photos & Videos", 0, 0, [], null));
        var retryReq = store.PhotoSectionRequest();
        Assert.NotNull(retryReq);
        Assert.Equal("media:all", retryReq!.DirectoryId);
    }

    [Fact]
    public void FileBrowserShortcutsKeepOnlyCuratedFoldersAndIgnoreJunk()
    {
        var store = new FileBrowserStore();
        var rootReq = store.InitialRequest();
        var (_, _, sidebarReq) = store.ApplyListResponse(new Message.StorageListResponse(
            rootReq.RequestId, "", "", "Storage", 0, 1,
            [new StorageEntry("volume-0", "Internal", "inode/directory", 0, 100, true)], null));
        Assert.NotNull(sidebarReq);

        store.ApplyListResponse(new Message.StorageListResponse(
            sidebarReq!.RequestId, "volume-0", "", "Internal", 0, 7,
            [
                new StorageEntry("s1", ".trash-storage", "inode/directory", 0, 100, true),
                new StorageEntry("s2", "Alarms", "inode/directory", 0, 100, true),
                new StorageEntry("s3", "Android", "inode/directory", 0, 100, true),
                new StorageEntry("s4", "Download", "inode/directory", 0, 100, true),
                new StorageEntry("s5", "DCIM", "inode/directory", 0, 100, true),
                new StorageEntry("s6", "Pictures", "inode/directory", 0, 100, true),
                new StorageEntry("s7", "Documents", "inode/directory", 0, 100, true)
            ], null));

        Assert.Equal(["Download", "DCIM", "Pictures", "Documents"], store.ShortcutEntries.Select(e => e.Name).ToArray());
    }

    [Fact]
    public void FileBrowserSelectReplacesOnPlainClickTogglesOnCtrlAndRangesOnShift()
    {
        var store = new FileBrowserStore();
        var rootReq = store.InitialRequest();
        var e1 = new StorageEntry("1", "a.txt", "text/plain", 1, 100, false);
        var e2 = new StorageEntry("2", "b.txt", "text/plain", 1, 100, false);
        var e3 = new StorageEntry("3", "c.txt", "text/plain", 1, 100, false);
        store.ApplyListResponse(new Message.StorageListResponse(rootReq.RequestId, "", "", "Storage", 0, 3, [e1, e2, e3], null));

        store.Select(e1);
        Assert.Equal(["1"], store.SelectedEntryIds.ToArray());

        store.Select(e3);
        Assert.Equal(["3"], store.SelectedEntryIds.ToArray());

        store.Select(e1, ctrl: true);
        Assert.True(store.SelectedEntryIds.SetEquals(["1", "3"]));

        store.Select(e2, shift: true);
        Assert.True(store.SelectedEntryIds.SetEquals(["1", "2", "3"]));

        store.ClearSelection();
        Assert.Empty(store.SelectedEntryIds);
    }

    [Fact]
    public void FileBrowserBeginDownloadAndSuccessClearStaleTimeoutError()
    {
        var store = new FileBrowserStore();
        var req = store.InitialRequest();
        store.FailListRequest(req.RequestId, "timeout");
        Assert.Equal("timeout", store.Error);

        var file = new StorageEntry("f1", "photo.jpg", "image/jpeg", 1234, 100, false);
        var dl = store.BeginDownload(file)!;
        Assert.Null(store.Error);
        Assert.Contains(dl.TransferId, store.ActiveDownloadTransferIds);

        store.FailPreview(null, null, "timeout");
        Assert.Equal("timeout", store.Error);

        store.ApplyDownloadResult(new Message.StorageDownloadResult(dl.RequestId, dl.TransferId, true, null));
        Assert.Null(store.Error);
        Assert.Equal("photo.jpg", store.LastDownloadedName);
        Assert.Empty(store.ActiveDownloadTransferIds);
    }

    [Fact]
    public void FileBrowserBeginPreviewRejectsDirectoriesAndConcurrentPreview()
    {
        var store = new FileBrowserStore();
        var dir = new StorageEntry("d1", "DCIM", "inode/directory", 0, 100, true);
        var file1 = new StorageEntry("f1", "a.jpg", "image/jpeg", 100, 100, false);
        var file2 = new StorageEntry("f2", "b.jpg", "image/jpeg", 200, 100, false);

        Assert.Null(store.BeginPreview(dir));
        Assert.False(store.IsPreviewLoading);

        var pv1 = store.BeginPreview(file1);
        Assert.NotNull(pv1);
        Assert.True(store.IsPreviewLoading);
        Assert.True(store.IsPendingPreview(pv1!.TransferId));

        Assert.Null(store.BeginPreview(file2));

        store.ApplyDownloadResult(new Message.StorageDownloadResult(pv1.RequestId, pv1.TransferId, false, "access_denied"));
        Assert.False(store.IsPreviewLoading);
        Assert.False(store.IsPendingPreview(pv1.TransferId));
        Assert.Equal("access_denied", store.Error);
    }

    [Fact]
    public void FileBrowserDisconnectClearsActiveDownloadsAndPreviewState()
    {
        var store = new FileBrowserStore();
        store.DataConnectionChanged(true);

        var file1 = new StorageEntry("f1", "a.jpg", "image/jpeg", 100, 100, false);
        var file2 = new StorageEntry("f2", "b.jpg", "image/jpeg", 200, 100, false);
        var dl = store.BeginDownload(file1)!;
        var pv = store.BeginPreview(file2)!;
        Assert.Contains(dl.TransferId, store.ActiveDownloadTransferIds);
        Assert.True(store.IsPreviewLoading);
        Assert.True(store.IsPendingPreview(pv.TransferId));

        store.DataConnectionChanged(false);
        Assert.Empty(store.ActiveDownloadTransferIds);
        Assert.False(store.IsPreviewLoading);
        Assert.False(store.IsPendingPreview(pv.TransferId));
    }
}
