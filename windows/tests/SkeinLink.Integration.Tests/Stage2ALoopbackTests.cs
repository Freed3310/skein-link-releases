using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using SkeinLink.Core.Clipboard;
using SkeinLink.Core.Focus;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows.Clipboard;
using SkeinLink.Platform.Windows.Security;
using SkeinLink.Platform.Windows.Shell;
using SkeinLink.Transports;
using Xunit;

namespace SkeinLink.Integration.Tests;

public sealed class Stage2ALoopbackTests
{
    private sealed class FakeClipboardWatcher : IClipboardWatcher
    {
        public event Action<ClipboardContent>? LocalChangeDetected;
        public bool IsFocusPaused { get; set; }
        public List<string> AppliedRemoteTexts { get; } = [];
        public List<(byte[] Data, string Mime)> AppliedRemoteImages { get; } = [];
        public List<string> SensitiveCopies { get; } = [];
        public ClipboardContent? CurrentContent { get; set; }

        public void Start() { }
        public void Stop() { }
        public void ApplyRemoteText(string text) => AppliedRemoteTexts.Add(text);
        public void ApplyRemoteImage(byte[] data, string mimeType) => AppliedRemoteImages.Add((data, mimeType));
        public void CopyToClipboard(ClipboardContent content)
        {
            CurrentContent = content;
            if (!IsFocusPaused) LocalChangeDetected?.Invoke(content);
        }
        public bool CopySensitiveText(string text)
        {
            SensitiveCopies.Add(text);
            return true;
        }
        public ClipboardContent? ReadCurrentContent() => CurrentContent;
        public void EmitLocal(ClipboardContent content)
        {
            CurrentContent = content;
            if (!IsFocusPaused) LocalChangeDetected?.Invoke(content);
        }
        public void Dispose() { }
    }

    private sealed class FakeUrlLauncher : IUrlLauncher
    {
        public List<string> OpenedUrls { get; } = [];
        public bool OpenUrl(string rawUrl)
        {
            OpenedUrls.Add(rawUrl);
            return true;
        }
    }

    [Fact]
    public async Task ClipboardOtpLinkAndFocusWorkEndToEndOverMtls()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skeinlink-s2a-{Guid.NewGuid():N}");
        using var androidCert = WindowsTlsIdentity.CreateEphemeralForTest("CN=FakeAndroid2A");
        var watcher = new FakeClipboardWatcher();
        var launcher = new FakeUrlLauncher();
        var toasts = new List<string>();

        using var host = new SkeinLinkHost(tempDir, watcher, launcher, enableFocusTimer: false);
        host.FeedbackToastRequested += t => toasts.Add(t);
        try
        {
            await host.StartAsync(lanPort: 0, peerCheckPort: 0, enableMdns: false, heartbeatInterval: TimeSpan.FromSeconds(10));
            host.UpdateSettings(s => s.OneTimeCodeEnabled = true);
            var expectedServerFp = HexColon.Decode(host.CurrentPairingPayload!.MacCertFingerprint);

            using (var probe = new TcpClient())
            {
                await probe.ConnectAsync("127.0.0.1", host.LanPort);
                using var probeSsl = new SslStream(probe.GetStream(), false);
                await probeSsl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = "localhost",
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    ClientCertificates = new X509CertificateCollection { androidCert.Certificate },
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    RemoteCertificateValidationCallback = (_, cert, _, _) =>
                        cert is not null && Fingerprint.Sha256(new X509Certificate2(cert).RawData).AsSpan().SequenceEqual(expectedServerFp)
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
                    cert is not null && Fingerprint.Sha256(new X509Certificate2(cert).RawData).AsSpan().SequenceEqual(expectedServerFp)
            });

            Assert.IsType<Message.BleIdentity>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));
            var settingsFrame = Assert.IsType<Message.SyncSettings>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));
            Assert.True(settingsFrame.OneTimeCodeEnabled);

            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.Clipboard("from-android", now, "evt-a1", "android-1")));
            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.Clipboard("from-android-dup", now + 1, "evt-a1", "android-1")));
            for (int i = 0; i < 40 && watcher.AppliedRemoteTexts.Count < 1; i++) await Task.Delay(25);
            Assert.Equal(["from-android"], watcher.AppliedRemoteTexts);

            byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 42];
            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.ClipboardImage(png, "image/png", now + 2, "evt-img1", "android-1")));
            for (int i = 0; i < 40 && watcher.AppliedRemoteImages.Count < 1; i++) await Task.Delay(25);
            Assert.Single(watcher.AppliedRemoteImages);
            Assert.Equal(png, watcher.AppliedRemoteImages[0].Data);

            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.OneTimeCode("654321", "otp-1", now, now + 120_000)));
            for (int i = 0; i < 40 && watcher.SensitiveCopies.Count < 1; i++) await Task.Delay(25);
            Assert.Equal(["654321"], watcher.SensitiveCopies);
            Assert.Contains(host.ClipboardHistory.Entries, e => e.IsOneTimeCode && e.DisplayText(false) == "••••••");
            Assert.NotEmpty(toasts);

            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.LinkHandoff("lnk-1", "https://example.com/hello", now)));
            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.LinkHandoff("lnk-bad", "javascript:alert(1)", now)));
            for (int i = 0; i < 40 && launcher.OpenedUrls.Count < 1; i++) await Task.Delay(25);
            Assert.Equal(["https://example.com/hello"], launcher.OpenedUrls);

            host.FocusMode.Start(FocusDuration.FifteenMinutes);
            Assert.True(watcher.IsFocusPaused);
            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.Clipboard("blocked-during-focus", now + 500, "evt-blk", "android-1")));
            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.OneTimeCode("111222", "otp-blk", now + 500, now + 120_000)));
            await Task.Delay(150);
            Assert.Single(watcher.AppliedRemoteTexts);
            Assert.Single(watcher.SensitiveCopies);

            host.FocusMode.Stop();
            Assert.False(watcher.IsFocusPaused);
            watcher.EmitLocal(new ClipboardContent.Text("from-windows"));
            var outClip = Assert.IsType<Message.Clipboard>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));
            Assert.Equal("from-windows", outClip.Text);

            var (ok, err) = await host.SendLinkAsync("https://skein.link/docs");
            Assert.True(ok, err);
            var outLink = Assert.IsType<Message.LinkHandoff>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));
            Assert.Equal("https://skein.link/docs", outLink.Url);
        }
        finally
        {
            await host.StopAsync();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
