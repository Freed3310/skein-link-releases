using SkeinLink.Core.Clipboard;
using SkeinLink.Core.Files;
using SkeinLink.Core.Settings;
using SkeinLink.Core.StartPanel;
using Xunit;

namespace SkeinLink.Core.Tests;

public sealed class Stage3StartPanelCoreTests
{
    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"skeinlink-sp-core-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void LegacyProfileWithoutStartPanelFields_LoadsSafeDefaults()
    {
        var dir = TempDir();
        try
        {
            var settingsPath = Path.Combine(dir, "settings.json");
            File.WriteAllText(settingsPath, """
            {
              "ShowTrayIcon": true,
              "ClipboardSyncEnabled": true,
              "NotificationsEnabled": true,
              "PairedAndroidName": "Pixel 9"
            }
            """);

            var store = new AppSettingsStore(dir);
            var loaded = store.Load();

            Assert.False(loaded.StartPanelEnabled);
            Assert.True(loaded.StartPanelShowDeviceImage);
            Assert.True(loaded.StartPanelShowDeviceName);
            Assert.True(loaded.StartPanelShowConnectionStatus);
            Assert.True(loaded.StartPanelShowBattery);
            Assert.True(loaded.StartPanelShowActionCall);
            Assert.True(loaded.StartPanelShowActionPhotos);
            Assert.True(loaded.StartPanelShowActionSendFiles);
            Assert.True(loaded.StartPanelShowActionMirror);
            Assert.True(loaded.StartPanelShowActionClipboard);
            Assert.True(loaded.StartPanelShowActionFindAndroid);
            Assert.False(loaded.StartPanelShowRecentCopiedText);
            Assert.False(loaded.StartPanelShowRecentCopiedImages);
            Assert.True(loaded.StartPanelShowRecentReceivedFiles);

            Assert.True(loaded.ShowTrayIcon);
            Assert.True(loaded.ClipboardSyncEnabled);
            Assert.True(loaded.NotificationsEnabled);
            Assert.Equal("Pixel 9", loaded.PairedAndroidName);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void AllStartPanelFlags_PersistAcrossRestartAndCloneWithoutTouchingOtherSettings()
    {
        var dir = TempDir();
        try
        {
            var store = new AppSettingsStore(dir);
            var s = store.Load();
            long origSyncUpdatedAt = s.SyncSettingsUpdatedAt;
            bool origClipSync = s.ClipboardSyncEnabled;
            bool origMediaImport = s.MediaImportEnabled;

            var custom = new StartPanelVisibilityOptions(
                Enabled: true,
                ShowDeviceImage: false,
                ShowDeviceName: true,
                ShowConnectionStatus: false,
                ShowBattery: true,
                ShowActionCall: false,
                ShowActionPhotos: true,
                ShowActionSendFiles: false,
                ShowActionMirror: true,
                ShowActionClipboard: false,
                ShowActionFindAndroid: true,
                ShowRecentCopiedText: true,
                ShowRecentReceivedFiles: false);

            custom.ApplyTo(s);
            store.Save(s);

            var cloned = s.Clone();
            Assert.Equal(custom, StartPanelVisibilityOptions.FromSettings(cloned));

            var reloaded = new AppSettingsStore(dir).Load();
            Assert.Equal(custom, StartPanelVisibilityOptions.FromSettings(reloaded));
            Assert.Equal(origSyncUpdatedAt, reloaded.SyncSettingsUpdatedAt);
            Assert.Equal(origClipSync, reloaded.ClipboardSyncEnabled);
            Assert.Equal(origMediaImport, reloaded.MediaImportEnabled);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void LayoutState_HandlesAllUncheckedGroupsDividersAndZeroBattery()
    {
        var allOff = new StartPanelVisibilityOptions(
            Enabled: true,
            ShowDeviceImage: false, ShowDeviceName: false, ShowConnectionStatus: false, ShowBattery: false,
            ShowActionCall: false, ShowActionPhotos: false, ShowActionSendFiles: false,
            ShowActionMirror: false, ShowActionClipboard: false, ShowActionFindAndroid: false,
            ShowRecentCopiedText: false, ShowRecentReceivedFiles: false);

        var emptyLayout = StartPanelLayoutState.Compute(allOff, isConnected: true, peerBatteryLevel: 50);
        Assert.True(emptyLayout.ShowEmptySelectionHint);
        Assert.False(emptyLayout.ShowHeaderGroup);
        Assert.False(emptyLayout.ShowActionsGroup);
        Assert.False(emptyLayout.ShowRecentGroup);
        Assert.False(emptyLayout.ShowTopDivider);
        Assert.False(emptyLayout.ShowMiddleDivider);
        Assert.True(emptyLayout.ShowBottomDivider);

        var zeroBat = StartPanelLayoutState.Compute(StartPanelVisibilityOptions.Default, isConnected: true, peerBatteryLevel: 0);
        Assert.True(zeroBat.ShowBattery);
        Assert.Equal(0, zeroBat.EffectiveBatteryPercent);
        Assert.True(zeroBat.ShowStatusPipe);

        var nullBat = StartPanelLayoutState.Compute(StartPanelVisibilityOptions.Default, isConnected: true, peerBatteryLevel: null);
        Assert.False(nullBat.ShowBattery);
        Assert.Null(nullBat.EffectiveBatteryPercent);
        Assert.False(nullBat.ShowStatusPipe);
        Assert.True(nullBat.ShowStatusRow);

        var disconnectedStale = StartPanelLayoutState.Compute(StartPanelVisibilityOptions.Default, isConnected: false, peerBatteryLevel: 87);
        Assert.False(disconnectedStale.ShowBattery);
        Assert.Null(disconnectedStale.EffectiveBatteryPercent);
        Assert.False(disconnectedStale.ShowStatusPipe);
        Assert.True(disconnectedStale.ShowStatusRow);

        var onlyBattery = allOff with { ShowBattery = true };
        var batOnlyOnline = StartPanelLayoutState.Compute(onlyBattery, isConnected: true, peerBatteryLevel: 42);
        Assert.True(batOnlyOnline.ShowHeaderGroup);
        Assert.True(batOnlyOnline.ShowStatusRow);
        Assert.True(batOnlyOnline.ShowBattery);
        Assert.False(batOnlyOnline.ShowStatusPipe);
        Assert.False(batOnlyOnline.ShowTopDivider);

        var batOnlyOffline = StartPanelLayoutState.Compute(onlyBattery, isConnected: false, peerBatteryLevel: 42);
        Assert.False(batOnlyOffline.ShowHeaderGroup);
        Assert.False(batOnlyOffline.ShowStatusRow);
        Assert.False(batOnlyOffline.ShowTopDivider);

        var headerAndRecent = allOff with { ShowDeviceName = true, ShowRecentReceivedFiles = true };
        var hrLayout = StartPanelLayoutState.Compute(headerAndRecent, isConnected: true, peerBatteryLevel: null);
        Assert.True(hrLayout.ShowHeaderGroup);
        Assert.False(hrLayout.ShowActionsGroup);
        Assert.True(hrLayout.ShowRecentGroup);
        Assert.True(hrLayout.ShowTopDivider);
        Assert.False(hrLayout.ShowMiddleDivider);

        var actionsOnly = allOff with { ShowActionClipboard = true };
        var aoLayout = StartPanelLayoutState.Compute(actionsOnly, isConnected: true, peerBatteryLevel: null);
        Assert.False(aoLayout.ShowHeaderGroup);
        Assert.True(aoLayout.ShowActionsGroup);
        Assert.False(aoLayout.ShowRecentGroup);
        Assert.False(aoLayout.ShowTopDivider);
        Assert.False(aoLayout.ShowMiddleDivider);
        Assert.False(aoLayout.ShowEmptySelectionHint);
    }

    [Fact]
    public void RecentSelector_AllFourSourceCombinations_MixedChronologicalOrderAndPinStability()
    {
        var dir = TempDir();
        try
        {
            var clipStore = new ClipboardHistoryStore(dir);
            var fileStore = new FileTransferStore(dir);
            const string peerA = "AA:BB:CC:DD";

            clipStore.RecordText("Oldest text", "c1", 1000, ClipboardHistorySource.Local);
            fileStore.Begin(new FileTransferItem
            {
                Id = "f1", FileName = "report.pdf", MimeType = "application/pdf",
                Direction = FileTransferDirection.Received, State = FileTransferState.Completed,
                Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(2000), PeerId = peerA
            });
            clipStore.RecordText("Middle remote\r\nsecond line", "c2", 3000, ClipboardHistorySource.Remote, peerId: peerA);
            fileStore.Begin(new FileTransferItem
            {
                Id = "f2", FileName = "photo_as_file.jpg", MimeType = "image/jpeg",
                Direction = FileTransferDirection.Received, State = FileTransferState.Completed,
                Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(4000), PeerId = peerA
            });
            clipStore.RecordText("Newest local text", "c3", 5000, ClipboardHistorySource.Local);

            clipStore.TogglePin("c1");
            Assert.Equal("c1", clipStore.Entries[0].EventId); // ClipboardHistory puts pinned first

            var baseOpts = StartPanelVisibilityOptions.Default with { Enabled = true };

            var bothOff = StartPanelRecentSelector.Select(
                clipStore.Entries, fileStore.Items,
                baseOpts with { ShowRecentCopiedText = false, ShowRecentReceivedFiles = false },
                isPaired: true, currentPeerId: peerA);
            Assert.Empty(bothOff);

            var onlyText = StartPanelRecentSelector.Select(
                clipStore.Entries, fileStore.Items,
                baseOpts with { ShowRecentCopiedText = true, ShowRecentReceivedFiles = false },
                isPaired: true, currentPeerId: peerA);
            Assert.Equal(["clipboard:c3", "clipboard:c2", "clipboard:c1"], onlyText.Select(x => x.StableId));
            Assert.Equal("Middle remote second line", onlyText[1].SingleLineTitle);

            var resolvedC2 = StartPanelRecentSelector.TryResolveClipboardEntry(
                clipStore.Entries, "c2",
                baseOpts with { ShowRecentCopiedText = true, ShowRecentReceivedFiles = false },
                isPaired: true, currentPeerId: peerA);
            Assert.NotNull(resolvedC2);
            Assert.Equal("Middle remote\r\nsecond line", resolvedC2!.Text);

            var onlyFiles = StartPanelRecentSelector.Select(
                clipStore.Entries, fileStore.Items,
                baseOpts with { ShowRecentCopiedText = false, ShowRecentReceivedFiles = true },
                isPaired: true, currentPeerId: peerA);
            Assert.Equal(["file:f2", "file:f1"], onlyFiles.Select(x => x.StableId));
            Assert.All(onlyFiles, item => Assert.Equal(StartPanelRecentKind.ReceivedFile, item.Kind));

            var bothOn = StartPanelRecentSelector.Select(
                clipStore.Entries, fileStore.Items,
                baseOpts with { ShowRecentCopiedText = true, ShowRecentReceivedFiles = true },
                isPaired: true, currentPeerId: peerA);
            Assert.Equal(["clipboard:c3", "file:f2", "clipboard:c2"], bothOn.Select(x => x.StableId));

            clipStore.Clear();
            var afterClear = StartPanelRecentSelector.Select(
                clipStore.Entries, fileStore.Items,
                baseOpts with { ShowRecentCopiedText = true, ShowRecentReceivedFiles = true },
                isPaired: true, currentPeerId: peerA);
            Assert.Equal(["file:f2", "file:f1", "clipboard:c1"], afterClear.Select(x => x.StableId));

            Assert.Null(StartPanelRecentSelector.TryResolveClipboardEntry(
                clipStore.Entries, "c3",
                baseOpts with { ShowRecentCopiedText = true },
                isPaired: true, currentPeerId: peerA));

            fileStore.ClearFinished();
            var afterFileClear = StartPanelRecentSelector.Select(
                clipStore.Entries, fileStore.Items,
                baseOpts with { ShowRecentCopiedText = true, ShowRecentReceivedFiles = true },
                isPaired: true, currentPeerId: peerA);
            Assert.Equal(["clipboard:c1"], afterFileClear.Select(x => x.StableId));
            Assert.Null(StartPanelRecentSelector.TryResolveReceivedFile(
                fileStore.Items, "f2",
                baseOpts with { ShowRecentReceivedFiles = true },
                isPaired: true, currentPeerId: peerA));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void RecentSelector_FiltersOutOtpImagesServiceTransfersAndOtherPairs()
    {
        const string peerA = "11:22:33";
        const string peerB = "44:55:66";
        var opts = StartPanelVisibilityOptions.Default with
        {
            Enabled = true,
            ShowRecentCopiedText = true,
            ShowRecentReceivedFiles = true
        };

        var clips = new List<ClipboardHistoryEntry>
        {
            new() { EventId = "otp:1", Text = "123456", Timestamp = 9000, Source = ClipboardHistorySource.Remote, IsOneTimeCode = true, PeerId = peerA },
            new() { EventId = "c_otp_flag", Text = "654321", Timestamp = 8900, Source = ClipboardHistorySource.Local, IsOneTimeCode = true },
            new() { EventId = "c_img", Text = "", Timestamp = 8800, Source = ClipboardHistorySource.Local, ImageFileName = "abc.bin", ImageDigest = "abc" },
            new() { EventId = "c_blank", Text = "   \r\n\t ", Timestamp = 8700, Source = ClipboardHistorySource.Local },
            new() { EventId = "c_other_peer", Text = "From peer B", Timestamp = 8600, Source = ClipboardHistorySource.Remote, PeerId = peerB },
            new() { EventId = "c_legacy_old", Text = "Legacy before unpair", Timestamp = 500, Source = ClipboardHistorySource.Remote, PeerId = null },
            new() { EventId = "c_ok", Text = "Valid text", Timestamp = 7000, Source = ClipboardHistorySource.Remote, PeerId = peerA },
            new() { EventId = "c_ok", Text = "Duplicate ID", Timestamp = 7001, Source = ClipboardHistorySource.Remote, PeerId = peerA }
        };

        var files = new List<FileTransferItem>
        {
            new() { Id = "f_sent", FileName = "out.pdf", Direction = FileTransferDirection.Sent, State = FileTransferState.Completed, Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(9500), PeerId = peerA },
            new() { Id = "f_active", FileName = "loading.zip", Direction = FileTransferDirection.Received, State = FileTransferState.InProgress, Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(9400), PeerId = peerA },
            new() { Id = "f_failed", FileName = "bad.zip", Direction = FileTransferDirection.Received, State = FileTransferState.Failed, Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(9300), PeerId = peerA },
            new() { Id = "f_cancel", FileName = "cancel.zip", Direction = FileTransferDirection.Received, State = FileTransferState.Cancelled, Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(9200), PeerId = peerA },
            new() { Id = "f_sync", FileName = "bundle.skeinsync", MimeType = SyncFolderConstants.PackageMime, Direction = FileTransferDirection.Received, State = FileTransferState.Completed, Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(9100), PeerId = peerA },
            new() { Id = "explorer-123", FileName = "x.txt", Direction = FileTransferDirection.Received, State = FileTransferState.Completed, Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(9050), PeerId = peerA },
            new() { Id = "f_preview_path", FileName = "thumb.jpg", Direction = FileTransferDirection.Received, State = FileTransferState.Completed, LocalPath = @"C:\Users\u\AppData\Local\SkeinLink\PreviewCache\id\thumb.jpg", Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(9020), PeerId = peerA },
            new() { Id = "f_other_peer", FileName = "peerB.pdf", Direction = FileTransferDirection.Received, State = FileTransferState.Completed, Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(8500), PeerId = peerB },
            new() { Id = "f_legacy_old", FileName = "old.pdf", Direction = FileTransferDirection.Received, State = FileTransferState.Completed, Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(400), PeerId = null },
            new() { Id = "f_ok", FileName = "tickets.pdf", MimeType = "application/pdf", Direction = FileTransferDirection.Received, State = FileTransferState.Completed, LocalPath = @"C:\Users\u\Downloads\Skein Link\tickets.pdf", Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(6000), PeerId = peerA }
        };

        Assert.Empty(StartPanelRecentSelector.Select(clips, files, opts, isPaired: false, currentPeerId: peerA, pairEpochMs: 1000));

        var result = StartPanelRecentSelector.Select(clips, files, opts, isPaired: true, currentPeerId: peerA, pairEpochMs: 1000);
        Assert.Equal(["clipboard:c_ok", "file:f_ok"], result.Select(r => r.StableId));

        var independent = opts with { ShowActionClipboard = false, ShowActionSendFiles = false };
        var resultIndep = StartPanelRecentSelector.Select(clips, files, independent, isPaired: true, currentPeerId: peerA, pairEpochMs: 1000);
        Assert.Equal(["clipboard:c_ok", "file:f_ok"], resultIndep.Select(r => r.StableId));
    }

    [Fact]
    public void DisabledPanelAndUnknownPeerDoNotExposeRowsOrAcceptStaleClicks()
    {
        ClipboardHistoryEntry[] clips = [new() { EventId = "id", Text = "fixture", Source = ClipboardHistorySource.Remote, Timestamp = 9000 }];
        FileTransferItem[] files = [new() { Id = "id", FileName = "fixture.jpg", Direction = FileTransferDirection.Received,
            State = FileTransferState.Completed, Timestamp = DateTimeOffset.FromUnixTimeMilliseconds(9000) }];
        var on = StartPanelVisibilityOptions.Default with { Enabled = true, ShowRecentCopiedText = true };
        Assert.Equal(2, StartPanelRecentSelector.Select(clips, files, on, true, "A").Count);
        Assert.Same(files[0], StartPanelRecentSelector.TryResolveReceivedFile(files, "id", on, true, "A"));
        foreach (var (options, peer, epoch) in new[] {
            (on with { Enabled = false }, "A", 0L), (on, "", 0L), (on, "B", 8000L),
            (on with { ShowRecentCopiedText = false, ShowRecentReceivedFiles = false }, "A", 0L) })
        {
            Assert.Empty(StartPanelRecentSelector.Select(clips, files, options, true, peer, epoch));
            Assert.Null(StartPanelRecentSelector.TryResolveClipboardEntry(clips, "id", options, true, peer, epoch));
            Assert.Null(StartPanelRecentSelector.TryResolveReceivedFile(files, "id", options, true, peer, epoch));
        }
    }

    [Fact]
    public void CopiedImagesAreOptInIndependentAndBoundToTheCurrentPeer()
    {
        var dir = TempDir();
        try
        {
            var store = new ClipboardHistoryStore(dir);
            store.RecordText("fixture", "text", 10, ClipboardHistorySource.Local);
            store.RecordImage([1, 2, 3], "image/png", "a", 30, ClipboardHistorySource.Remote, "A");
            store.RecordImage([1, 2, 4], "image/png", "pc", 20, ClipboardHistorySource.Local);
            var text = StartPanelVisibilityOptions.Default with { Enabled = true, ShowRecentCopiedText = true };
            Assert.Equal("text", Assert.Single(StartPanelRecentSelector.Select(store.Entries, [], text, true, "A")).SourceId);
            var images = text with { ShowRecentCopiedText = false, ShowRecentCopiedImages = true, ShowRecentReceivedFiles = false };
            var settings = new AppSettings();
            images.ApplyTo(settings);
            Assert.Equal(images, StartPanelVisibilityOptions.FromSettings(settings.Clone()));
            Assert.True(images.HasAnyRecentSource);
            var records = StartPanelRecentSelector.Select(new ClipboardHistoryStore(dir).Entries, [], images, true, "A");
            Assert.Equal(["a", "pc"], records.Select(i => i.SourceId));
            Assert.All(records, i => Assert.Equal(StartPanelRecentKind.CopiedImage, i.Kind));
            Assert.Null(StartPanelRecentSelector.TryResolveClipboardEntry(store.Entries, "a", text, true, "A"));
            Assert.Null(StartPanelRecentSelector.TryResolveClipboardEntry(store.Entries, "a", images, true, "B"));
            Assert.Null(StartPanelRecentSelector.TryResolveClipboardEntry(store.Entries, "text", images, true, "A"));
            store.RecordImage([1, 2, 3], "image/png", "b", 50, ClipboardHistorySource.Remote, "B");
            Assert.Equal("pc", Assert.Single(StartPanelRecentSelector.Select(store.Entries, [], images, true, "A")).SourceId);
            store.Clear();
            Assert.Empty(StartPanelRecentSelector.Select(store.Entries, [], images, true, "B"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void EachIndividualFlag_PersistsAndControlsOnlyItsOwnTarget()
    {
        var dir = TempDir();
        try
        {
            var store = new AppSettingsStore(dir);
            var toggles = new (string Name, Action<AppSettings, bool> Set, Func<AppSettings, bool> Get)[]
            {
                ("Enabled", (s, v) => s.StartPanelEnabled = v, s => s.StartPanelEnabled),
                ("DeviceImage", (s, v) => s.StartPanelShowDeviceImage = v, s => s.StartPanelShowDeviceImage),
                ("DeviceName", (s, v) => s.StartPanelShowDeviceName = v, s => s.StartPanelShowDeviceName),
                ("ConnectionStatus", (s, v) => s.StartPanelShowConnectionStatus = v, s => s.StartPanelShowConnectionStatus),
                ("Battery", (s, v) => s.StartPanelShowBattery = v, s => s.StartPanelShowBattery),
                ("ActionCall", (s, v) => s.StartPanelShowActionCall = v, s => s.StartPanelShowActionCall),
                ("ActionPhotos", (s, v) => s.StartPanelShowActionPhotos = v, s => s.StartPanelShowActionPhotos),
                ("ActionSendFiles", (s, v) => s.StartPanelShowActionSendFiles = v, s => s.StartPanelShowActionSendFiles),
                ("ActionMirror", (s, v) => s.StartPanelShowActionMirror = v, s => s.StartPanelShowActionMirror),
                ("ActionClipboard", (s, v) => s.StartPanelShowActionClipboard = v, s => s.StartPanelShowActionClipboard),
                ("ActionFindAndroid", (s, v) => s.StartPanelShowActionFindAndroid = v, s => s.StartPanelShowActionFindAndroid),
                ("RecentCopiedText", (s, v) => s.StartPanelShowRecentCopiedText = v, s => s.StartPanelShowRecentCopiedText),
                ("RecentCopiedImages", (s, v) => s.StartPanelShowRecentCopiedImages = v, s => s.StartPanelShowRecentCopiedImages),
                ("RecentReceivedFiles", (s, v) => s.StartPanelShowRecentReceivedFiles = v, s => s.StartPanelShowRecentReceivedFiles)
            };

            foreach (var (name, set, get) in toggles)
            {
                var fresh = new AppSettings();
                bool initial = get(fresh);
                set(fresh, !initial);
                store.Save(fresh);

                var reloaded = new AppSettingsStore(dir).Load();
                Assert.True(get(reloaded) == !initial, $"Flag {name} did not persist");
                foreach (var (otherName, _, otherGet) in toggles)
                {
                    if (otherName == name) continue;
                    Assert.Equal(otherGet(new AppSettings()), otherGet(reloaded));
                }
            }

            var opts = StartPanelVisibilityOptions.Default with
            {
                ShowActionPhotos = false,
                ShowActionMirror = false
            };
            Assert.Equal(
                [StartPanelActionKind.Call, StartPanelActionKind.SendFiles, StartPanelActionKind.Clipboard, StartPanelActionKind.FindAndroid],
                opts.VisibleActions());
        }
        finally { Directory.Delete(dir, true); }
    }
}
