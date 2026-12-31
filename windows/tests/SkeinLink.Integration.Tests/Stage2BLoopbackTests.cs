using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using SkeinLink.Core.Clipboard;
using SkeinLink.Core.Focus;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows.Clipboard;
using SkeinLink.Platform.Windows.Input;
using SkeinLink.Platform.Windows.Notifications;
using SkeinLink.Platform.Windows.Security;
using SkeinLink.Platform.Windows.Shell;
using SkeinLink.Transports;
using Xunit;

namespace SkeinLink.Integration.Tests;

public sealed class Stage2BLoopbackTests
{
    private sealed class FakeClipboardWatcher : IClipboardWatcher
    {
        public event Action<ClipboardContent>? LocalChangeDetected { add { } remove { } }
        public bool IsFocusPaused { get; set; }
        public void Start() { }
        public void Stop() { }
        public void ApplyRemoteText(string text) { }
        public void ApplyRemoteImage(byte[] data, string mimeType) { }
        public void CopyToClipboard(ClipboardContent content) { }
        public bool CopySensitiveText(string text) => true;
        public ClipboardContent? ReadCurrentContent() => null;
        public void Dispose() { }
    }

    private sealed class FakeUrlLauncher : IUrlLauncher
    {
        public List<string> Opened { get; } = [];
        public bool OpenUrl(string rawUrl) { Opened.Add(rawUrl); return true; }
    }

    private sealed class FakeTextInserter : ITextInserter
    {
        public List<string> Inserted { get; } = [];
        public bool InsertText(string text) { Inserted.Add(text); return true; }
    }

    private sealed class FakeNotificationPresenter : INotificationPresenter
    {
        public event Action<string>? OpenOnPhoneRequested;
        public event Action<string, string>? ReplyRequested;
        public event Action<string, long, string, string>? QuickActionRequested;
        public event Action? PermissionStateChanged { add { } remove { } }

        public bool PermissionRequired => false;
        public bool FocusActive { get; private set; }
        public List<MirroredNotificationRequest> Shown { get; } = [];
        public List<(string Title, string Body)> Notices { get; } = [];
        public List<string> DismissedTags { get; } = [];
        public List<string> OtpShown { get; } = [];

        public void Initialize() { }
        public void SetFocusActive(bool active) => FocusActive = active;
        public void RefreshPermissionState() { }
        public void PresentNotification(MirroredNotificationRequest request) => Shown.Add(request);
        public void PresentOneTimeCodeCopied(string requestId, long expiresAtMs) => OtpShown.Add(requestId);
        public void PresentReplyNotice(string title, string body) => Notices.Add((title, body));
        public void DismissDeliveredNotification(string tag) => DismissedTags.Add(tag);

        public void TriggerOpen(string id) => OpenOnPhoneRequested?.Invoke(id);
        public void TriggerReply(string id, string text) => ReplyRequested?.Invoke(id, text);
        public void TriggerQuickAction(string id, long pt, string action, string tag) => QuickActionRequested?.Invoke(id, pt, action, tag);
    }

    [Fact]
    public void DisableAllKeepsOldExclusionsAndAllowsIndividualOptIn()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"slw-notif-{Guid.NewGuid():N}");
        try
        {
            using var host = new SkeinLinkHost(dir);
            host.NotificationMirror.RecordSeen("a", "App A");
            host.NotificationMirror.RecordSeen("b", "App B");
            host.SetNotificationAppEnabled("previous", false);
            host.SetNotificationDedup(false, "b");
            Assert.True(host.AllNotificationAppsEnabled);
            host.SetAllNotificationAppsEnabled(false);
            Assert.False(host.AllNotificationAppsEnabled);
            Assert.True(host.Settings.NotificationsEnabled);
            Assert.Equal(new[] { "a", "b", "previous" }, host.Settings.DisabledNotificationAppIds.Order());
            host.SetNotificationAppEnabled("b", true);
            Assert.True(host.NotificationMirror.IsEnabled("b"));
            Assert.False(host.NotificationMirror.IsEnabled("a"));
            Assert.False(host.AllNotificationAppsEnabled);
            host.SetAllNotificationAppsEnabled(true);
            Assert.True(host.AllNotificationAppsEnabled);
            Assert.Equal("previous", Assert.Single(host.Settings.DisabledNotificationAppIds));
            Assert.Contains("b", host.Settings.NotificationDedupExceptions);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task NotificationsCatalogMusicFindPhoneModeAndRemoteScanWorkEndToEnd()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skeinlink-s2b-{Guid.NewGuid():N}");
        using var androidCert = WindowsTlsIdentity.CreateEphemeralForTest("CN=FakeAndroid2B");
        var notif = new FakeNotificationPresenter();
        var inserter = new FakeTextInserter();
        var launcher = new FakeUrlLauncher();

        using var host = new SkeinLinkHost(
            tempDir, new FakeClipboardWatcher(), launcher,
            enableFocusTimer: false, notificationPresenter: notif, textInserter: inserter,
            desktopAppsSnapshot: () => new([new("Telegram", "Telegram", true), new("App A", "a", false)]));

        try
        {
            await host.StartAsync(lanPort: 0, peerCheckPort: 0, enableMdns: false, heartbeatInterval: TimeSpan.FromSeconds(10));
            var serverFp = HexColon.Decode(host.CurrentPairingPayload!.MacCertFingerprint);

            using (var probe = new TcpClient())
            {
                await probe.ConnectAsync("127.0.0.1", host.LanPort);
                using var pssl = new SslStream(probe.GetStream(), false);
                await pssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = "localhost",
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    ClientCertificates = new X509CertificateCollection { androidCert.Certificate },
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    RemoteCertificateValidationCallback = (_, cert, _, _) =>
                        cert is not null && Fingerprint.Sha256(new X509Certificate2(cert).RawData).AsSpan().SequenceEqual(serverFp)
                });
            }
            for (int i = 0; i < 40 && host.SasCode is null; i++) await Task.Delay(50);
            host.ConfirmPendingPairing();

            using var tcp = new TcpClient();
            await tcp.ConnectAsync("127.0.0.1", host.LanPort);
            using var ssl = new SslStream(tcp.GetStream(), false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "localhost",
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ClientCertificates = new X509CertificateCollection { androidCert.Certificate },
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                    cert is not null && Fingerprint.Sha256(new X509Certificate2(cert).RawData).AsSpan().SequenceEqual(serverFp)
            });

            Assert.IsType<Message.BleIdentity>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));
            Assert.IsType<Message.SyncSettings>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));

            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 99];
            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.NotificationAppCatalog(
                "cat-1", "Pixel Test", 1, 2, [new NotificationAppInfo("com.b", "App B", png)])));
            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.NotificationAppCatalog(
                "cat-1", "Pixel Test", 0, 2, [new NotificationAppInfo("com.a", "App A", png)])));
            for (int i = 0; i < 40 && host.NotificationMirror.GetApps().Count < 2; i++) await Task.Delay(25);
            Assert.Equal("Pixel Test", host.AndroidDeviceName);
            Assert.NotNull(host.NotificationMirror.GetIconFilePath("com.a"));

            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.Notification(
                "org.telegram.messenger", "Telegram", "Duplicate", "x", now, "nid-dup")));

            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.Notification(
                "com.a", "App A", "Hello", "World", now, "nid-1",
                CanOpenOnPhone: true, CanReply: true, CanMarkRead: true, CanArchive: true, IsDoNotDisturbActive: false)));
            for (int i = 0; i < 40 && notif.Shown.Count < 1; i++) await Task.Delay(25);
            Assert.Equal("Hello", notif.Shown[0].Title);
            Assert.NotNull(notif.Shown[0].IconFilePath);
            Assert.True(notif.Shown[0].CanReply);
            Assert.Contains(host.NotificationMirror.GetApps(), app => app.AppId == "org.telegram.messenger");

            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.Notification(
                "com.a", "App A", "Blocked DND", "x", now + 1, "nid-dnd", IsDoNotDisturbActive: true)));
            await Task.Delay(100);
            Assert.Single(notif.Shown);

            host.SetNotificationAppEnabled("com.a", false);
            var syncMsg = Assert.IsType<Message.SyncSettings>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));
            Assert.Contains("com.a", syncMsg.DisabledNotificationAppIds);
            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.Notification(
                "com.a", "App A", "Blocked App", "x", now + 2, "nid-app")));
            await Task.Delay(100);
            Assert.Single(notif.Shown);

            host.SetNotificationAppEnabled("com.a", true);
            Assert.IsType<Message.SyncSettings>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));
            host.FocusMode.Start(FocusDuration.FifteenMinutes);
            Assert.True(notif.FocusActive);
            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.Notification(
                "com.a", "App A", "Blocked Focus", "x", now + 3, "nid-focus")));
            await Task.Delay(100);
            Assert.Single(notif.Shown);
            host.FocusMode.Stop();
            Assert.False(notif.FocusActive);

            host.SetNotificationDedup(false, "org.telegram.messenger");
            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.Notification(
                "org.telegram.messenger", "Telegram", "Exception", "x", host.FocusMode.LastEndedAtMs!.Value + 1, "nid-exception")));
            for (int i = 0; i < 40 && notif.Shown.Count < 2; i++) await Task.Delay(25);
            Assert.Equal("Exception", notif.Shown[1].Title);
            host.SetNotificationDedup(true, "org.telegram.messenger");
            Assert.Empty(host.Settings.NotificationDedupExceptions);
            host.SetNotificationDedup(false, "org.telegram.messenger");
            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.Notification(
                "org.telegram.messenger", "Telegram", "Disabled", "x", host.FocusMode.LastEndedAtMs!.Value + 2, "nid-disabled")));
            for (int i = 0; i < 40 && notif.Shown.Count < 3; i++) await Task.Delay(25);
            Assert.Equal("Disabled", notif.Shown[2].Title);

            notif.TriggerReply("nid-1", "Hi back");
            var outReply = Assert.IsType<Message.NotificationReply>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));
            Assert.Equal("nid-1", outReply.NotificationId);
            Assert.Equal("Hi back", outReply.Text);
            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.NotificationReplyResult(outReply.RequestId, false, "failed")));
            for (int i = 0; i < 40 && notif.Notices.Count < 1; i++) await Task.Delay(25);
            Assert.Single(notif.Notices);

            notif.TriggerQuickAction("nid-1", now, "close", "tag-1");
            var outQa = Assert.IsType<Message.NotificationQuickAction>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));
            Assert.Equal("close", outQa.Action);
            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.NotificationQuickActionResult(outQa.RequestId, true)));
            for (int i = 0; i < 40 && notif.DismissedTags.Count < 1; i++) await Task.Delay(25);
            Assert.Equal(["tag-1"], notif.DismissedTags);

            notif.TriggerOpen("nid-1");
            var outOpen = Assert.IsType<Message.NotificationAction>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));
            Assert.Equal("nid-1", outOpen.NotificationId);

            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.MusicState(new MusicStateData(
                "sess-1", "com.music", "Music", "Song", "Artist",
                IsPlaying: true, CanPlayPause: true, CanSkipPrevious: true, CanSkipNext: true,
                CanLike: true, CanDislike: false, IsLiked: false, IsDisliked: false,
                CanSeekTo: true, CanSetVolume: true, VolumeLevel: 5, VolumeMin: 0, VolumeMax: 15,
                PositionMs: 10_000, DurationMs: 200_000, ArtworkJpeg: []))));
            for (int i = 0; i < 40 && host.CurrentMusic is null; i++) await Task.Delay(25);
            Assert.True(host.ShouldShowMusicWidget);

            await host.ControlAndroidMusicAsync("pause");
            var outPause = Assert.IsType<Message.MusicCommand>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));
            Assert.Equal("pause", outPause.Action);

            await host.ControlAndroidMusicAsync("seek", positionMs: 50_000);
            var outSeek = Assert.IsType<Message.MusicCommand>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));
            Assert.Equal("seek", outSeek.Action);
            Assert.Equal(50_000, outSeek.PositionMs);

            await host.ToggleFindPhoneAsync();
            var fpStart = Assert.IsType<Message.FindPhoneCommand>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));
            Assert.Equal("start", fpStart.Action);
            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.FindPhoneState(fpStart.RequestId, "fp-sess", true)));
            for (int i = 0; i < 40 && host.ActiveFindPhoneSessionId != "fp-sess"; i++) await Task.Delay(25);
            Assert.True(host.IsFindingPhone);
            Assert.Equal("fp-sess", host.ActiveFindPhoneSessionId);

            await host.ToggleFindPhoneAsync();
            var fpStop = Assert.IsType<Message.FindPhoneCommand>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));
            Assert.Equal("stop", fpStop.Action);
            Assert.Equal("fp-sess", fpStop.SessionId);

            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.PeerStatus(
                88, now, IsCharging: false, IsDoNotDisturbActive: false, HasNotificationPolicyAccess: true, RingerMode: "normal")));
            for (int i = 0; i < 40 && host.PeerRingerMode != "normal"; i++) await Task.Delay(25);
            await host.SetAndroidPhoneModeAsync("ringer", "vibrate");
            var pmRinger = Assert.IsType<Message.PhoneModeCommand>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));
            Assert.Equal("ringer", pmRinger.Mode);
            Assert.Equal("vibrate", pmRinger.Value);
            Assert.Equal("vibrate", host.PeerRingerMode);

            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.PeerStatus(
                88, now + 50, IsCharging: false, IsDoNotDisturbActive: false, HasNotificationPolicyAccess: true, RingerMode: "normal")));
            await Task.Delay(80);
            Assert.Equal("vibrate", host.PeerRingerMode);

            await host.SetAndroidPhoneModeAsync("dnd", "on");
            var pmDnd = Assert.IsType<Message.PhoneModeCommand>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));
            Assert.Equal("dnd", pmDnd.Mode);
            Assert.Equal("on", pmDnd.Value);
            Assert.True(host.PeerIsDoNotDisturbActive);

            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.PeerStatus(
                88, now + 60, IsCharging: false, IsDoNotDisturbActive: false, HasNotificationPolicyAccess: true, RingerMode: "vibrate")));
            await Task.Delay(80);
            Assert.True(host.PeerIsDoNotDisturbActive);

            await host.RequestRemoteScanAsync();
            var scanReq = Assert.IsType<Message.RemoteScanRequest>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));
            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.RemoteScanResult(
                scanReq.RequestId, "url", "QR_CODE", "https://skein.link")));
            for (int i = 0; i < 40 && host.ActiveRemoteScanCard is null; i++) await Task.Delay(25);
            Assert.True(host.ActiveRemoteScanCard!.IsWebLink);
            Assert.True(host.InsertRemoteScanValue());
            Assert.Equal(["https://skein.link"], inserter.Inserted);
            host.OpenRemoteScanLink();
            Assert.Equal(["https://skein.link"], launcher.Opened);
        }
        finally
        {
            await host.StopAsync();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
