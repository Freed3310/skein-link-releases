using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using SkeinLink.Core.Clipboard;
using SkeinLink.Core.Files;
using SkeinLink.Core.Protocol;
using SkeinLink.Core.StartPanel;
using SkeinLink.Platform.Windows.Clipboard;
using SkeinLink.Platform.Windows.Security;
using SkeinLink.Platform.Windows.Shell;
using SkeinLink.Transports;
using Xunit;

namespace SkeinLink.Integration.Tests;

public sealed class Stage3StartPanelIntegrationTests
{
    private sealed class RecordingClipboardWatcher : IClipboardWatcher
    {
        public event Action<ClipboardContent>? LocalChangeDetected;
        public bool IsFocusPaused { get; set; }
        public Action? BeforeCopy { get; set; }
        public bool ShouldFailCopy { get; set; }
        public int ReadCurrentContentCalls { get; private set; }
        public int TryCopyCalls { get; private set; }
        public List<ClipboardContent> CopiedItems { get; } = [];

        public void Start() { }
        public void Stop() { }
        public void ApplyRemoteText(string text) { }
        public void ApplyRemoteImage(byte[] data, string mimeType) { }
        public void CopyToClipboard(ClipboardContent content) => _ = TryCopyToClipboard(content);

        public bool TryCopyToClipboard(ClipboardContent content)
        {
            BeforeCopy?.Invoke();
            TryCopyCalls++;
            if (ShouldFailCopy) return false;
            CopiedItems.Add(content);
            if (!IsFocusPaused) LocalChangeDetected?.Invoke(content);
            return true;
        }

        public bool CopySensitiveText(string text)
        {
            TryCopyCalls++;
            if (ShouldFailCopy) return false;
            CopiedItems.Add(new ClipboardContent.Text(text));
            return true;
        }

        public ClipboardContent? ReadCurrentContent()
        {
            ReadCurrentContentCalls++;
            return null;
        }

        public void Dispose() { }
    }

    private sealed class NullUrlLauncher : IUrlLauncher
    {
        public bool OpenUrl(string rawUrl) => true;
    }

    private sealed class RecordingMediaTransport : IMediaImportTransport
    {
        public bool IsConnected { get; set; } = true;
        public string? CurrentPeerId { get; set; } = "PEER-A";
        public string CurrentLinkToken { get; set; } = "tok-1";
        public int SendCount { get; private set; }
        public long BytesSent { get; private set; }
        public int ExpectUploadCount { get; private set; }

        public Task SendAsync(Message message, CancellationToken ct = default)
        {
            SendCount++;
            BytesSent += MessageCodec.Encode(message).Length;
            return Task.CompletedTask;
        }

        public void ExpectBrowserUpload(string requestId, string transferId, string fileName, long sizeBytes, bool isDirectory, BrowserUploadPurpose purpose)
        {
            ExpectUploadCount++;
        }

        public void CancelExpectedBrowserUpload(string transferId) { }
        public void CancelTransfer(string transferId) { }
        public DateTimeOffset? GetBrowserUploadLastActivity(string transferId) => null;
    }

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"skeinlink-sp-int-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static async Task<(TcpClient Tcp, SslStream Ssl)> ConnectAndroidLoopbackAsync(
        int port, WindowsTlsIdentity androidIdentity)
    {
        var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", port);
        var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "localhost",
            ClientCertificates = new X509CertificateCollection { androidIdentity.Certificate },
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck
        });
        return (tcp, ssl);
    }

    private static async Task<Message> ReadNextMessageAsync(Stream s, int timeoutMs = 4000)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        var frame = await Framing.ReadFrameAsync(s, cancellationToken: cts.Token)
            ?? throw new EndOfStreamException("Unexpected EOF");
        return MessageCodec.Decode(frame);
    }

    private static async Task SendMessageAsync(Stream s, Message msg)
    {
        var payload = MessageCodec.Encode(msg);
        await Framing.WriteFrameAsync(s, payload);
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> cond, int timeoutMs = 4000)
    {
        var deadline = DateTimeOffset.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (cond()) return true;
            await Task.Delay(20);
        }
        return cond();
    }

    [Fact]
    public async Task StartPanelOpenUpdateCloseAndSettingsToggle_ZeroTransferAttemptsZeroBytesZeroClipboardRead()
    {
        var hostDir = TempDir();
        var androidDir = TempDir();
        var watcher = new RecordingClipboardWatcher();

        using var androidId = WindowsTlsIdentity.LoadOrCreate(androidDir);
        using var host = new SkeinLinkHost(
            dataDirectory: hostDir,
            clipboardWatcher: watcher,
            urlLauncher: new NullUrlLauncher(),
            enableFocusTimer: false);

        try
        {
            await host.StartAsync(lanPort: 0, peerCheckPort: 0, enableMdns: false, heartbeatInterval: TimeSpan.FromMinutes(10), fileServerPort: 0, enableSecondaryTransports: false);
            var (tcp1, ssl1) = await ConnectAndroidLoopbackAsync(host.LanPort, androidId);
            await using (ssl1)
            using (tcp1)
            {
                Assert.True(await WaitUntilAsync(() => host.SasCode is not null));
                host.ConfirmPendingPairing();
                host.CompletePairingSuccess();
                Assert.True(await WaitUntilAsync(() => host.IsPaired));
            }

            var (tcp, ssl) = await ConnectAndroidLoopbackAsync(host.LanPort, androidId);
            await using var _ssl = ssl;
            using var _tcp = tcp;

            Assert.True(await WaitUntilAsync(() => host.IsConnected));

            Assert.IsType<Message.BleIdentity>(await ReadNextMessageAsync(ssl));
            Assert.IsType<Message.SyncSettings>(await ReadNextMessageAsync(ssl));
            await Task.Delay(150);

            int baselineClipboardReads = watcher.ReadCurrentContentCalls;
            int baselineTransfers = host.FileTransfers.Items.Count;
            bool baselineClipSync = host.Settings.ClipboardSyncEnabled;
            long baselineSyncUpdatedAt = host.Settings.SyncSettingsUpdatedAt;

            long wireBytesReceivedByAndroid = 0;
            int wireFramesReceivedByAndroid = 0;
            using var sniffCts = new CancellationTokenSource();
            var sniffTask = Task.Run(async () =>
            {
                var buf = new byte[4096];
                try
                {
                    while (!sniffCts.IsCancellationRequested)
                    {
                        int n = await ssl.ReadAsync(buf, sniffCts.Token);
                        if (n <= 0) break;
                        Interlocked.Add(ref wireBytesReceivedByAndroid, n);
                        Interlocked.Increment(ref wireFramesReceivedByAndroid);
                    }
                }
                catch { }
            });

            var fakeMediaTransport = new RecordingMediaTransport();
            var mediaLedger = new MediaImportLedger(Path.Combine(hostDir, "media-check"));
            using var mediaCoordinator = new MediaImportCoordinator(
                mediaLedger,
                fakeMediaTransport,
                () => new MediaImportOptions { Enabled = false, DestinationDirectory = hostDir });

            for (int i = 0; i < 10; i++)
            {
                host.UpdateLocalSettings(s =>
                {
                    s.StartPanelEnabled = (i % 2) == 0;
                    s.StartPanelShowRecentCopiedText = (i % 3) == 0;
                });
                var vis = StartPanelVisibilityOptions.FromSettings(host.Settings);
                _ = StartPanelLayoutState.Compute(vis, host.IsConnected, host.PeerBatteryLevel);
                _ = StartPanelRecentSelector.Select(
                    host.ClipboardHistory.Entries,
                    host.FileTransfers.Items,
                    vis,
                    host.IsPaired,
                    host.PairedAndroidFingerprintHex,
                    host.Settings.StartPanelPairEpochMs);
            }

            var emptySelection = new List<string>();
            host.SendFiles(emptySelection);

            await Task.Delay(250);
            sniffCts.Cancel();
            try { await sniffTask; } catch { }

            Assert.Equal(0, Interlocked.Read(ref wireBytesReceivedByAndroid));
            Assert.Equal(0, Volatile.Read(ref wireFramesReceivedByAndroid));
            Assert.Equal(baselineClipboardReads, watcher.ReadCurrentContentCalls);

            _ssl.Close();
            _tcp.Close();
            Assert.True(await WaitUntilAsync(() => !host.IsConnected));

            int readsBeforeOfflinePanel = watcher.ReadCurrentContentCalls;
            var visOffline = StartPanelVisibilityOptions.FromSettings(host.Settings);
            var layoutOffline = StartPanelLayoutState.Compute(visOffline, host.IsConnected, host.PeerBatteryLevel);
            Assert.False(layoutOffline.ShowBattery);
            _ = StartPanelRecentSelector.Select(
                host.ClipboardHistory.Entries, host.FileTransfers.Items, visOffline,
                host.IsPaired, host.PairedAndroidFingerprintHex, host.Settings.StartPanelPairEpochMs);
            Assert.Equal(readsBeforeOfflinePanel, watcher.ReadCurrentContentCalls);

            var (tcp2, ssl2) = await ConnectAndroidLoopbackAsync(host.LanPort, androidId);
            await using var _ssl2 = ssl2;
            using var _tcp2 = tcp2;
            Assert.True(await WaitUntilAsync(() => host.IsConnected));
            Assert.IsType<Message.BleIdentity>(await ReadNextMessageAsync(ssl2));
            Assert.IsType<Message.SyncSettings>(await ReadNextMessageAsync(ssl2));
            await Task.Delay(150);

            int readsAfterReconnect = watcher.ReadCurrentContentCalls;
            long postReconnectBytes = 0;
            using var sniff2Cts = new CancellationTokenSource();
            var sniff2Task = Task.Run(async () =>
            {
                var buf = new byte[4096];
                try
                {
                    while (!sniff2Cts.IsCancellationRequested)
                    {
                        int n = await ssl2.ReadAsync(buf, sniff2Cts.Token);
                        if (n <= 0) break;
                        Interlocked.Add(ref postReconnectBytes, n);
                    }
                }
                catch { }
            });

            for (int i = 0; i < 5; i++)
            {
                host.UpdateLocalSettings(s => s.StartPanelShowDeviceImage = (i % 2) == 0);
                var vis = StartPanelVisibilityOptions.FromSettings(host.Settings);
                _ = StartPanelRecentSelector.Select(
                    host.ClipboardHistory.Entries, host.FileTransfers.Items, vis,
                    host.IsPaired, host.PairedAndroidFingerprintHex, host.Settings.StartPanelPairEpochMs);
            }
            await Task.Delay(250);
            sniff2Cts.Cancel();
            try { await sniff2Task; } catch { }

            Assert.Equal(0, Interlocked.Read(ref postReconnectBytes));
            Assert.Equal(0, fakeMediaTransport.SendCount);
            Assert.Equal(0, fakeMediaTransport.BytesSent);
            Assert.Equal(0, fakeMediaTransport.ExpectUploadCount);
            Assert.Equal(readsAfterReconnect, watcher.ReadCurrentContentCalls);
            Assert.Equal(baselineTransfers, host.FileTransfers.Items.Count);
            Assert.Equal(baselineClipSync, host.Settings.ClipboardSyncEnabled);
            Assert.Equal(baselineSyncUpdatedAt, host.Settings.SyncSettingsUpdatedAt);

            await host.StopAsync();
        }
        finally
        {
            try { Directory.Delete(hostDir, true); } catch { }
            try { Directory.Delete(androidDir, true); } catch { }
        }
    }

    [Fact]
    public async Task CopyHistoryImage_DoesNotBlockDispatcherOrDuplicatePendingCopy()
    {
        var dir = TempDir();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var watcher = new RecordingClipboardWatcher
        {
            BeforeCopy = () =>
            {
                entered.SetResult();
                Assert.True(release.Wait(TimeSpan.FromSeconds(5)));
            }
        };
        try
        {
            using var host = new SkeinLinkHost(dataDirectory: dir, clipboardWatcher: watcher,
                urlLauncher: new NullUrlLauncher(), enableFocusTimer: false);
            byte[] data = [137, 80, 78, 71, 13, 10, 26, 10];
            host.ClipboardHistory.RecordImage(data, "image/png", "img", 10000, ClipboardHistorySource.Local);
            var entry = Assert.Single(host.ClipboardHistory.Entries);
            var pending = host.CopyHistoryEntryAsync(entry);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Assert.False(pending.IsCompleted);
                Assert.False(await host.CopyHistoryEntryAsync(entry));
            }
            finally { release.Set(); }
            Assert.True(await pending);
            Assert.Equal(data, Assert.IsType<ClipboardContent.Image>(Assert.Single(watcher.CopiedItems)).Data);
            Assert.Single(host.ClipboardHistory.Entries);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task CopyRecentClipboardEntry_PreservesMultiline_NoDuplicates_AndRespectsCopyFailure()
    {
        var dir = TempDir();
        var watcher = new RecordingClipboardWatcher();
        using var host = new SkeinLinkHost(
            dataDirectory: dir,
            clipboardWatcher: watcher,
            urlLauncher: new NullUrlLauncher(),
            enableFocusTimer: false);
        try
        {
            const string multiline = "Line 1\r\nLine 2\nLine 3";
            host.ClipboardHistory.RecordText(multiline, "evt-ml", 10_000, ClipboardHistorySource.Local);
            Assert.Single(host.ClipboardHistory.Entries);

            var entry = host.ClipboardHistory.Entries[0];
            bool ok1 = await host.CopyHistoryEntryAsync(entry);
            Assert.True(ok1);
            Assert.Equal(1, watcher.TryCopyCalls);
            Assert.Single(host.ClipboardHistory.Entries);
            var copied = Assert.IsType<ClipboardContent.Text>(watcher.CopiedItems[0]);
            Assert.Equal(multiline, copied.Value);

            bool ok2 = await host.CopyHistoryEntryAsync(host.ClipboardHistory.Entries[0]);
            Assert.True(ok2);
            Assert.Equal(2, watcher.TryCopyCalls);
            Assert.Single(host.ClipboardHistory.Entries);

            watcher.ShouldFailCopy = true;
            bool okFail = await host.CopyHistoryEntryAsync(host.ClipboardHistory.Entries[0]);
            Assert.False(okFail);
            Assert.Equal(3, watcher.TryCopyCalls);
            Assert.Equal(2, watcher.CopiedItems.Count);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task FindPhoneAndUnpair_ToggleStartStopAndIsolatePreviousPeerData()
    {
        var hostDir = TempDir();
        var androidDir = TempDir();
        var watcher = new RecordingClipboardWatcher();

        using var androidId = WindowsTlsIdentity.LoadOrCreate(androidDir);
        using var host = new SkeinLinkHost(
            dataDirectory: hostDir,
            clipboardWatcher: watcher,
            urlLauncher: new NullUrlLauncher(),
            enableFocusTimer: false);

        try
        {
            await host.StartAsync(lanPort: 0, peerCheckPort: 0, enableMdns: false, heartbeatInterval: TimeSpan.FromMinutes(10), fileServerPort: 0, enableSecondaryTransports: false);
            var (tcp1, ssl1) = await ConnectAndroidLoopbackAsync(host.LanPort, androidId);
            await using (ssl1)
            using (tcp1)
            {
                Assert.True(await WaitUntilAsync(() => host.SasCode is not null));
                host.ConfirmPendingPairing();
                host.CompletePairingSuccess();
                Assert.True(await WaitUntilAsync(() => host.IsPaired));
            }

            var (tcp, ssl) = await ConnectAndroidLoopbackAsync(host.LanPort, androidId);
            await using var _ssl = ssl;
            using var _tcp = tcp;

            Assert.True(await WaitUntilAsync(() => host.IsConnected));

            Assert.IsType<Message.BleIdentity>(await ReadNextMessageAsync(ssl));
            Assert.IsType<Message.SyncSettings>(await ReadNextMessageAsync(ssl));

            await host.ToggleFindPhoneAsync();
            Assert.True(host.IsFindingPhone);
            var startCmd = Assert.IsType<Message.FindPhoneCommand>(await ReadNextMessageAsync(ssl));
            Assert.Equal("start", startCmd.Action);

            await SendMessageAsync(ssl, new Message.FindPhoneState(startCmd.RequestId, "sess-42", true, null));
            Assert.True(await WaitUntilAsync(() => host.IsFindingPhone && host.ActiveFindPhoneSessionId == "sess-42"));

            await SendMessageAsync(ssl, new Message.FindPhoneState("android-stop", "sess-42", false, null));
            Assert.True(await WaitUntilAsync(() => !host.IsFindingPhone));

            await host.ToggleFindPhoneAsync();
            var refused = Assert.IsType<Message.FindPhoneCommand>(await ReadNextMessageAsync(ssl));
            Assert.Equal("start", refused.Action);
            await SendMessageAsync(ssl, new Message.FindPhoneState(refused.RequestId, "", false, "denied"));
            Assert.True(await WaitUntilAsync(() => !host.IsFindingPhone && !string.IsNullOrEmpty(host.LastError)));

            await host.ToggleFindPhoneAsync();
            var again = Assert.IsType<Message.FindPhoneCommand>(await ReadNextMessageAsync(ssl));
            await SendMessageAsync(ssl, new Message.FindPhoneState(again.RequestId, "sess-43", true, null));
            Assert.True(await WaitUntilAsync(() => host.ActiveFindPhoneSessionId == "sess-43"));
            await host.ToggleFindPhoneAsync();
            var stop = Assert.IsType<Message.FindPhoneCommand>(await ReadNextMessageAsync(ssl));
            Assert.Equal("stop", stop.Action);
            Assert.Equal("sess-43", stop.SessionId);
            await SendMessageAsync(ssl, new Message.FindPhoneState(stop.RequestId, "sess-43", false, null));
            Assert.True(await WaitUntilAsync(() => !host.IsFindingPhone && host.ActiveFindPhoneSessionId is null));

            await SendMessageAsync(ssl, new Message.Clipboard("Secret from Peer A", 20_000, "clip-peer-a", "android-1"));
            Assert.True(await WaitUntilAsync(() => host.ClipboardHistory.Entries.Any(e => e.EventId == "clip-peer-a")));

            var peerAEntry = host.ClipboardHistory.Entries.Single(e => e.EventId == "clip-peer-a");
            Assert.Equal(host.PairedAndroidFingerprintHex, peerAEntry.PeerId);

            await host.ToggleFindPhoneAsync();
            var last = Assert.IsType<Message.FindPhoneCommand>(await ReadNextMessageAsync(ssl));
            Assert.Equal("start", last.Action);
            Assert.True(host.IsFindingPhone);
            ssl.Close();
            tcp.Close();
            Assert.True(await WaitUntilAsync(() => !host.IsConnected && !host.IsFindingPhone && !host.CanFindPhone));

            await host.UnpairAsync();
            Assert.False(host.IsPaired);
            Assert.True(host.Settings.StartPanelPairEpochMs > 0);

            var vis = StartPanelVisibilityOptions.Default with
            {
                Enabled = true,
                ShowRecentCopiedText = true,
                ShowRecentReceivedFiles = true
            };
            Assert.Empty(StartPanelRecentSelector.Select(
                host.ClipboardHistory.Entries, host.FileTransfers.Items, vis,
                isPaired: host.IsPaired, currentPeerId: host.PairedAndroidFingerprintHex,
                pairEpochMs: host.Settings.StartPanelPairEpochMs));

            var peerBItems = StartPanelRecentSelector.Select(
                host.ClipboardHistory.Entries, host.FileTransfers.Items, vis,
                isPaired: true, currentPeerId: "FF:EE:DD:CC",
                pairEpochMs: host.Settings.StartPanelPairEpochMs);
            Assert.DoesNotContain(peerBItems, x => x.SourceId == "clip-peer-a");

            await host.StopAsync();
        }
        finally
        {
            try { Directory.Delete(hostDir, true); } catch { }
            try { Directory.Delete(androidDir, true); } catch { }
        }
    }
}
