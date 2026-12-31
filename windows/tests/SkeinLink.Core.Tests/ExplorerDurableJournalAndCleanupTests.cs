using System.Security.Cryptography;
using SkeinLink.Core.Files;
using Xunit;

namespace SkeinLink.Core.Tests;

public sealed class ExplorerDurableJournalAndCleanupTests : IDisposable
{
    private readonly string _tempDir;

    public ExplorerDurableJournalAndCleanupTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"slw_exp_durable_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private sealed class VirtualTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        private DateTimeOffset _now = startUtc;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }

    [Fact]
    public void JournalSurvivesProcessRestartAndConvertsActiveToWaitingWithoutPersistingTokens()
    {
        var clock = new VirtualTimeProvider(new DateTimeOffset(2026, 12, 29, 20, 0, 0, TimeSpan.Zero));
        var journal = new ExplorerTransferJournal(_tempDir, clock);
        journal.UpsertTransfer(new ExplorerTransferRecord
        {
            TransferId = "tx-restart-1",
            PeerId = "peer-pixel-1",
            Direction = ExplorerTransferDirection.AndroidToWindows,
            VolumeId = "volume-0",
            RelativePath = "Work/big.bin",
            ParentRelativePath = "Work",
            FileName = "big.bin",
            SizeBytes = 200_000_000,
            SourceModifiedAtMs = 1_700_000_000_000,
            ConfirmedOffset = 67_108_864,
            PrefixSha256 = new string('a', 64),
            State = ExplorerTransferState.Active,
            Attempts = 1
        });

        string rawJson = File.ReadAllText(Path.Combine(_tempDir, "explorer-transfers.json"));
        Assert.DoesNotContain("DownloadToken", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("RequestId", rawJson, StringComparison.OrdinalIgnoreCase);

        clock.Advance(TimeSpan.FromMinutes(10));
        var reloaded = new ExplorerTransferJournal(_tempDir, clock);
        var rec = Assert.IsType<ExplorerTransferRecord>(reloaded.GetTransfer("tx-restart-1"));
        Assert.Equal(ExplorerTransferState.WaitingForDevice, rec.State);
        Assert.Equal("tx-restart-1", rec.TransferId);
        Assert.Equal(67_108_864, rec.ConfirmedOffset);
        Assert.Equal(new string('a', 64), rec.PrefixSha256);
        Assert.Equal(1, rec.Attempts);
        Assert.NotNull(reloaded.FindDownloadForRemotePath("peer-pixel-1", "volume-0", "Work/big.bin"));
        Assert.Null(reloaded.FindDownloadForRemotePath("peer-other-2", "volume-0", "Work/big.bin"));
    }

    [Fact]
    public void RetryLimitsAndBackoffStopLoopingOverVirtualHoursAndDays()
    {
        var clock = new VirtualTimeProvider(new DateTimeOffset(2026, 12, 29, 20, 0, 0, TimeSpan.Zero));
        var journal = new ExplorerTransferJournal(_tempDir, clock);
        journal.UpsertTransfer(new ExplorerTransferRecord
        {
            TransferId = "tx-no-progress",
            PeerId = "peer-1",
            Direction = ExplorerTransferDirection.WindowsToAndroid,
            VolumeId = "volume-0",
            RelativePath = "Docs/a.bin",
            ParentRelativePath = "Docs",
            FileName = "a.bin",
            SizeBytes = 1024,
            State = ExplorerTransferState.WaitingForDevice
        });

        for (int i = 0; i < ExplorerTransferJournal.MaxNoProgressAttempts; i++)
        {
            var current = journal.GetTransfer("tx-no-progress")!;
            Assert.True(journal.CanAttemptNow(current, out var delay, out var stop));
            Assert.Equal(TimeSpan.Zero, delay);
            Assert.Null(stop);

            journal.RecordAttemptStarted("tx-no-progress");
            var after = journal.RecordTransientInterruption("tx-no-progress", "offline")!;
            if (i + 1 < ExplorerTransferJournal.MaxNoProgressAttempts)
            {
                Assert.Equal(ExplorerTransferState.WaitingForDevice, after.State);
                Assert.False(journal.CanAttemptNow(after, out var wait, out _));
                Assert.True(wait > TimeSpan.Zero);
                clock.Advance(wait + TimeSpan.FromSeconds(1));
            }
            else
            {
                Assert.Equal(ExplorerTransferState.Failed, after.State);
                Assert.Equal("no_progress_retry_limit", after.LastError);
            }
        }

        for (int hour = 1; hour <= 48; hour++)
        {
            clock.Advance(TimeSpan.FromHours(1));
            var rec = journal.GetTransfer("tx-no-progress")!;
            Assert.False(journal.CanAttemptNow(rec, out _, out var stop));
            Assert.NotNull(stop);
        }

        journal.UpsertTransfer(new ExplorerTransferRecord
        {
            TransferId = "tx-total-cap",
            PeerId = "peer-1",
            Direction = ExplorerTransferDirection.AndroidToWindows,
            VolumeId = "volume-0",
            RelativePath = "Docs/b.bin",
            ParentRelativePath = "Docs",
            FileName = "b.bin",
            SizeBytes = 100_000,
            State = ExplorerTransferState.WaitingForDevice
        });
        for (int i = 1; i <= ExplorerTransferJournal.MaxTotalAttempts; i++)
        {
            var cur = journal.GetTransfer("tx-total-cap")!;
            if (!journal.CanAttemptNow(cur, out var wait, out _)) clock.Advance(wait + TimeSpan.FromSeconds(1));
            journal.RecordAttemptStarted("tx-total-cap");
            journal.RecordTransientInterruption("tx-total-cap", "drop", observedOffset: i * 1024);
        }
        var capped = journal.GetTransfer("tx-total-cap")!;
        Assert.Equal(ExplorerTransferState.Failed, capped.State);
        Assert.Equal("retry_limit_reached", capped.LastError);
        Assert.Equal(ExplorerTransferJournal.MaxTotalAttempts, capped.Attempts);
    }

    [Fact]
    public void FolderBatchPreservesEmptyDirectoriesCompletedFilesAndDifferentPeerIsolation()
    {
        var clock = new VirtualTimeProvider(new DateTimeOffset(2026, 12, 29, 20, 0, 0, TimeSpan.Zero));
        var journal = new ExplorerTransferJournal(_tempDir, clock);

        journal.UpsertBatch(new ExplorerFolderBatch
        {
            BatchId = "batch-1",
            PeerId = "peer-A",
            Direction = ExplorerTransferDirection.WindowsToAndroid,
            VolumeId = "volume-0",
            RootRelativePath = "UploadTree",
            Directories = ["UploadTree", "UploadTree/EmptySub", "UploadTree/Nested"],
            CreatedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "UploadTree" },
            FileTransferIds = ["f1", "f2"],
            State = ExplorerTransferState.Active
        });
        journal.UpsertTransfer(new ExplorerTransferRecord
        {
            TransferId = "f1",
            BatchId = "batch-1",
            PeerId = "peer-A",
            Direction = ExplorerTransferDirection.WindowsToAndroid,
            VolumeId = "volume-0",
            RelativePath = "UploadTree/one.bin",
            ParentRelativePath = "UploadTree",
            FileName = "one.bin",
            SizeBytes = 100,
            State = ExplorerTransferState.Completed,
            PublicationConfirmed = true,
            DeliveredToExplorer = true
        });
        journal.UpsertTransfer(new ExplorerTransferRecord
        {
            TransferId = "f2",
            BatchId = "batch-1",
            PeerId = "peer-A",
            Direction = ExplorerTransferDirection.WindowsToAndroid,
            VolumeId = "volume-0",
            RelativePath = "UploadTree/Nested/two.bin",
            ParentRelativePath = "UploadTree/Nested",
            FileName = "two.bin",
            SizeBytes = 200,
            ConfirmedOffset = 80,
            State = ExplorerTransferState.Active
        });

        var reloaded = new ExplorerTransferJournal(_tempDir, clock);
        Assert.Empty(reloaded.PendingResumableBatches("peer-B"));
        Assert.Empty(reloaded.PendingResumableUploads("peer-B"));

        var batch = Assert.Single(reloaded.PendingResumableBatches("peer-A"));
        Assert.Equal(ExplorerTransferState.WaitingForDevice, batch.State);
        Assert.Contains("UploadTree/EmptySub", batch.Directories);
        Assert.DoesNotContain("UploadTree/EmptySub", batch.CreatedDirectories);

        reloaded.MarkBatchDirectoryCreated("batch-1", "UploadTree/EmptySub");
        reloaded.MarkBatchDirectoryCreated("batch-1", "UploadTree/Nested");
        reloaded.MarkCompleted("f2", publicationConfirmed: true, deliveredToExplorer: true);

        var finishedBatch = reloaded.GetBatch("batch-1")!;
        Assert.Equal(ExplorerTransferState.Completed, finishedBatch.State);
        Assert.Empty(reloaded.PendingResumableBatches("peer-A"));
    }

    [Fact]
    public void TempCleanupPreservesResumableAndProtectedItemsWhileRemovingOrphansAndExpiredData()
    {
        var clock = new VirtualTimeProvider(new DateTimeOffset(2026, 12, 29, 20, 0, 0, TimeSpan.Zero));
        var ledger = new FileTransferLedger(_tempDir, clock);
        var journal = new ExplorerTransferJournal(_tempDir, clock);

        string previewRoot = Path.Combine(_tempDir, "PreviewCache");
        Directory.CreateDirectory(previewRoot);

        string partialDir = Path.Combine(previewRoot, "tx-partial");
        Directory.CreateDirectory(partialDir);
        string partialFile = Path.Combine(partialDir, ".tx-partial.skeinpart");
        File.WriteAllBytes(partialFile, [1, 2, 3, 4]);
        ledger.Begin(new FileTransferLedgerEntry
        {
            TransferId = "tx-partial",
            FileName = "big.bin",
            TotalBytes = 100,
            Sha256 = new string('1', 64),
            TemporaryPath = partialFile,
            DestinationPath = Path.Combine(partialDir, "big.bin"),
            Purpose = BrowserUploadPurpose.Explorer,
            PeerId = "peer-1",
            ConfirmedOffset = 4,
            PrefixSha256 = Convert.ToHexString(SHA256.HashData([1, 2, 3, 4])).ToLowerInvariant(),
            State = FileTransferLedgerState.Partial,
            CreatedAtUtc = clock.GetUtcNow(),
            UpdatedAtUtc = clock.GetUtcNow()
        });
        journal.UpsertTransfer(new ExplorerTransferRecord
        {
            TransferId = "tx-partial",
            PeerId = "peer-1",
            Direction = ExplorerTransferDirection.AndroidToWindows,
            VolumeId = "volume-0",
            RelativePath = "big.bin",
            FileName = "big.bin",
            SizeBytes = 100,
            ConfirmedOffset = 4,
            StagingPath = partialFile,
            State = ExplorerTransferState.WaitingForDevice
        });

        string readyDir = Path.Combine(previewRoot, "tx-undelivered");
        Directory.CreateDirectory(readyDir);
        string readyFile = Path.Combine(readyDir, "ready.bin");
        File.WriteAllBytes(readyFile, [9, 8, 7]);
        journal.UpsertTransfer(new ExplorerTransferRecord
        {
            TransferId = "tx-undelivered",
            PeerId = "peer-1",
            Direction = ExplorerTransferDirection.AndroidToWindows,
            VolumeId = "volume-0",
            RelativePath = "ready.bin",
            FileName = "ready.bin",
            SizeBytes = 3,
            StagingPath = readyFile,
            State = ExplorerTransferState.Completed,
            PublicationConfirmed = true,
            DeliveredToExplorer = false
        });

        string cancelDir = Path.Combine(previewRoot, "tx-cancelled");
        Directory.CreateDirectory(cancelDir);
        string cancelFile = Path.Combine(cancelDir, ".tx-cancelled.skeinpart");
        File.WriteAllBytes(cancelFile, [5, 5]);
        ledger.Begin(new FileTransferLedgerEntry
        {
            TransferId = "tx-cancelled",
            FileName = "c.bin",
            TotalBytes = 10,
            Sha256 = new string('2', 64),
            TemporaryPath = cancelFile,
            DestinationPath = Path.Combine(cancelDir, "c.bin"),
            Purpose = BrowserUploadPurpose.Explorer,
            State = FileTransferLedgerState.Cancelled,
            CreatedAtUtc = clock.GetUtcNow(),
            UpdatedAtUtc = clock.GetUtcNow()
        });

        string emptyPreviewDir = Path.Combine(previewRoot, "empty-orphan-dir");
        Directory.CreateDirectory(emptyPreviewDir);

        string keepSrc = Path.Combine(journal.StagingDirectory, "tx-up-keep.src");
        File.WriteAllBytes(keepSrc, [7, 7, 7]);
        journal.UpsertTransfer(new ExplorerTransferRecord
        {
            TransferId = "tx-up-keep",
            PeerId = "peer-1",
            Direction = ExplorerTransferDirection.WindowsToAndroid,
            VolumeId = "volume-0",
            RelativePath = "up.bin",
            FileName = "up.bin",
            SizeBytes = 3,
            RetainedSourcePath = keepSrc,
            State = ExplorerTransferState.WaitingForDevice
        });
        string orphanSrc = Path.Combine(journal.StagingDirectory, "tx-up-orphan.src");
        File.WriteAllBytes(orphanSrc, [8, 8, 8]);
        string orphanJsonTmp = Path.Combine(_tempDir, "explorer-transfers.json.tmp");
        File.WriteAllText(orphanJsonTmp, "{}");

        string previewItemDir = Path.Combine(previewRoot, "tx-preview");
        Directory.CreateDirectory(previewItemDir);
        string previewItemFile = Path.Combine(previewItemDir, "thumb.jpg");
        File.WriteAllBytes(previewItemFile, [1, 2]);
        ledger.Begin(new FileTransferLedgerEntry
        {
            TransferId = "tx-preview",
            FileName = "thumb.jpg",
            TotalBytes = 2,
            Sha256 = new string('3', 64),
            TemporaryPath = Path.Combine(previewItemDir, ".tx-preview.skeinpart"),
            DestinationPath = previewItemFile,
            Purpose = BrowserUploadPurpose.Preview,
            State = FileTransferLedgerState.Completed,
            CreatedAtUtc = clock.GetUtcNow(),
            UpdatedAtUtc = clock.GetUtcNow()
        });

        string lockedSrc = Path.Combine(journal.StagingDirectory, "tx-locked.src");
        File.WriteAllBytes(lockedSrc, [4, 4]);
        using (var lockStream = new FileStream(lockedSrc, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            clock.Advance(TimeSpan.FromHours(1));
            var r1 = ExplorerTempCleanup.Run(_tempDir, ledger, journal, new HashSet<string>(), timeProvider: clock, isStartup: true);

            Assert.True(File.Exists(partialFile));
            Assert.True(File.Exists(readyFile));
            Assert.True(File.Exists(keepSrc));
            Assert.True(File.Exists(previewItemFile)); // < 24h
            Assert.True(File.Exists(lockedSrc));
            Assert.True(r1.RetainedProtectedItems >= 1);

            Assert.False(File.Exists(cancelFile));
            Assert.False(Directory.Exists(cancelDir));
            Assert.False(Directory.Exists(emptyPreviewDir));
            Assert.False(File.Exists(orphanSrc));
            Assert.False(File.Exists(orphanJsonTmp));
        }

        clock.Advance(TimeSpan.FromHours(25));
        ExplorerTempCleanup.Run(_tempDir, ledger, journal, new HashSet<string>(), timeProvider: clock);
        Assert.False(File.Exists(previewItemFile));
        Assert.False(Directory.Exists(previewItemDir));
        Assert.True(File.Exists(partialFile));
        Assert.True(File.Exists(keepSrc));

        clock.Advance(TimeSpan.FromDays(8));
        var r3 = ExplorerTempCleanup.Run(_tempDir, ledger, journal, new HashSet<string>(), timeProvider: clock);
        Assert.False(File.Exists(partialFile));
        Assert.False(Directory.Exists(partialDir));
        Assert.False(File.Exists(keepSrc));
        Assert.True(r3.PrunedJournalEntries >= 1);
    }

    [Fact]
    public void UnpairRemovesOnlyTargetPeerEntriesAndPreservesOtherPeers()
    {
        var journal = new ExplorerTransferJournal(_tempDir);
        journal.UpsertTransfer(new ExplorerTransferRecord
        {
            TransferId = "a1", PeerId = "peer-A", Direction = ExplorerTransferDirection.WindowsToAndroid,
            VolumeId = "volume-0", RelativePath = "a.bin", FileName = "a.bin", State = ExplorerTransferState.WaitingForDevice
        });
        journal.UpsertTransfer(new ExplorerTransferRecord
        {
            TransferId = "b1", PeerId = "peer-B", Direction = ExplorerTransferDirection.WindowsToAndroid,
            VolumeId = "volume-0", RelativePath = "b.bin", FileName = "b.bin", State = ExplorerTransferState.WaitingForDevice
        });

        var removed = journal.RemoveForPeer("peer-A", new HashSet<string>());
        Assert.Single(removed);
        Assert.Null(journal.GetTransfer("a1"));
        Assert.NotNull(journal.GetTransfer("b1"));
    }
}
