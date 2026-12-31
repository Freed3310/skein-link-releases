using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using SkeinLink.Core.Mirror;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows.Mirror;
using SkeinLink.Platform.Windows.Security;
using SkeinLink.Transports;
using Xunit;

namespace SkeinLink.Integration.Tests;

public sealed class Stage3CMirrorIntegrationTests
{
    [Fact]
    public void BroadcastSoftwareFallbackProducesH264Keyframe()
    {
        using var encoder = VideoTransform.Open(640, 360, 30, bitrate: 2_000_000, software: true);
        Assert.False(encoder.Hardware);
        var frame = MakeSolidNv12(640, 360, 90, 128, 128);
        bool hasKey = false;
        for (int i = 0; i < 30 && !hasKey; i++)
            encoder.Process(frame, 33333L * i, (bytes, _, key) => hasKey |= key && bytes.Length > 0, CancellationToken.None);
        Assert.True(hasKey);
    }

    private static byte[] MakeSolidNv12(int w, int h, byte yVal, byte uVal, byte vVal)
    {
        var b = new byte[w * h * 3 / 2];
        Array.Fill(b, yVal, 0, w * h);
        int uvOff = w * h;
        for (int i = uvOff; i < b.Length; i += 2) { b[i] = uVal; b[i + 1] = vVal; }
        return b;
    }

    [Theory]
    [InlineData(82, 90, 240, 0, 0, 255)]       // Red
    [InlineData(145, 54, 34, 0, 255, 0)]       // Green
    [InlineData(41, 240, 110, 255, 0, 0)]      // Blue
    [InlineData(235, 128, 128, 255, 255, 255)] // White
    [InlineData(16, 128, 128, 0, 0, 0)]        // Black
    public void MirrorPixelsToBgraMatchesExpectedColors(byte y, byte u, byte v, int expB, int expG, int expR)
    {
        const int w = 64, h = 64;
        var nv12 = MakeSolidNv12(w, h, y, u, v);
        var bgra = new byte[w * h * 4];

        MirrorPixels.ToBgra(nv12, w, h, bgra);

        int mid = (h / 2 * w + w / 2) * 4;
        Assert.InRange(bgra[mid], expB - 3, expB + 3);
        Assert.InRange(bgra[mid + 1], expG - 3, expG + 3);
        Assert.InRange(bgra[mid + 2], expR - 3, expR + 3);
        Assert.Equal(255, bgra[mid + 3]);
    }

    [Fact]
    public void MirrorPixelsToBgraSupportsMacroblockPaddingWithoutAllocation()
    {
        const int w = 572, h = 1280;
        const int stride = 576, rows = 1280;
        var padded = new byte[stride * rows * 3 / 2];
        Array.Fill<byte>(padded, 200);
        for (int y = 0; y < h; y++)
            Array.Fill<byte>(padded, 41, y * stride, w);
        int uvOff = stride * rows;
        for (int y = 0; y < h / 2; y++)
        {
            int row = uvOff + y * stride;
            for (int x = 0; x < w; x += 2) { padded[row + x] = 240; padded[row + x + 1] = 110; }
        }

        var dst = new byte[w * h * 4];
        MirrorPixels.ToBgra(padded, w, h, dst);

        long before = GC.GetAllocatedBytesForCurrentThread();
        MirrorPixels.ToBgra(padded, w, h, dst);
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert.True(after - before < 16 * 1024, $"Expected minimal allocation, got {after - before} bytes");
        int px = ((h - 2) * w + (w - 2)) * 4;
        Assert.InRange(dst[px], 250, 255);
        Assert.InRange(dst[px + 1], 0, 5);
        Assert.InRange(dst[px + 2], 0, 5);
        Assert.Equal(255, dst[px + 3]);
    }

    [Theory]
    [InlineData(false)] // DXVA/HW preferred
    [InlineData(true)]  // SW MFT fallback
    public void HevcDecodeProducesValidColorFramesOnThisWindowsHost(bool software)
    {
        const int w = 572, h = 1280;
        using var encoder = VideoTransform.Open(w, h, 30, bitrate: 2_000_000, hevc: true);
        var solidRed = MakeSolidNv12(w, h, 82, 90, 240);
        var units = new List<byte[]>();
        for (int i = 0; i < 6; i++)
            encoder.Process(solidRed, i * 33333L, (bytes, _, _) => units.Add(bytes), CancellationToken.None);

        Assert.NotEmpty(units);
        Assert.True(MirrorCodecDetector.IsHevc(units[0]));

        using var decoder = VideoTransform.Open(w, h, 30, hevc: true, software: software);
        var bgra = new byte[w * h * 4];
        int decodedFrames = 0;
        foreach (var unit in units)
        {
            decoder.Process(unit, 0, (nv12, _, _) =>
            {
                decodedFrames++;
                MirrorPixels.ToBgra(nv12, w, h, bgra);
            }, CancellationToken.None);
        }

        Assert.True(decodedFrames >= 4, $"Expected >= 4 decoded HEVC frames (sw={software}, backend={decoder.BackendName}), got {decodedFrames}");
        int mid = (h / 2 * w + w / 2) * 4;
        Assert.InRange(bgra[mid], 0, 5);
        Assert.InRange(bgra[mid + 1], 0, 5);
        Assert.InRange(bgra[mid + 2], 248, 255);
    }

    [Fact]
    public void VideoDecoderFactoryFallsBackToFfmpegAndThrowsClearExceptionWhenUnavailable()
    {
        var fakeFfmpeg = new StubDecoder(hardware: false, name: "FFmpeg-stub");
        using var selected = VideoDecoderFactory.Open(
            572, 1280, 30, hevc: true,
            mediaFoundationFactory: _ => throw new NotSupportedException("No MFT"),
            ffmpegFactory: _ => fakeFfmpeg);
        Assert.Same(fakeFfmpeg, selected);

        var ex = Assert.Throws<VideoDecoderUnavailableException>(() => VideoDecoderFactory.Open(
            572, 1280, 30, hevc: true,
            mediaFoundationFactory: _ => throw new NotSupportedException("No HEVC MFT"),
            ffmpegFactory: _ => null));
        Assert.True(ex.IsHevc);
        Assert.Contains("HEVC", ex.Message);
        Assert.Contains("No HEVC MFT", ex.TechnicalDetails);

        var ex264 = Assert.Throws<VideoDecoderUnavailableException>(() => VideoDecoderFactory.Open(
            572, 1280, 30, hevc: false,
            mediaFoundationFactory: _ => throw new NotSupportedException("No H264 MFT"),
            ffmpegFactory: _ => null));
        Assert.False(ex264.IsHevc);
        Assert.Contains("H.264", ex264.Message);
    }

    [Fact]
    public async Task FfmpegVideoDecoderReadsNv12FrameAndTerminatesProcessOnDispose()
    {
        const int w = 2, h = 2;
        string psPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
        string script = "$s=[Console]::OpenStandardOutput();$s.Write([byte[]](16,16,16,16,128,128),0,6);$s.Flush();Start-Sleep -Seconds 30";
        string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));

        FfmpegVideoDecoder? decoder = FfmpegVideoDecoder.TryOpen(
            w, h, hevc: false,
            explicitPath: psPath,
            customArguments: $"-NoProfile -NonInteractive -EncodedCommand {encoded}");
        Assert.NotNull(decoder);

        int pid = decoder!.ProcessId;
        var delivered = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        decoder.Process([0x00, 0x00, 0x01, 0x65], 12345L, (nv12, pts, _) =>
        {
            if (pts == 12345L)
                delivered.TrySetResult((byte[])nv12.Clone());
        }, CancellationToken.None);

        var frame = await delivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new byte[] { 16, 16, 16, 16, 128, 128 }, frame);

        decoder.Dispose();
        Assert.True(decoder.HasExited);
        Assert.ThrowsAny<ArgumentException>(() => Process.GetProcessById(pid));
    }

    [Fact]
    public async Task MirrorRecoversCleanlyAfterPublisherAndViewerDisconnects()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"slw_mirror_rec_{Guid.NewGuid():N}");
        using var androidCert = WindowsTlsIdentity.CreateEphemeralForTest("CN=MirrorTestAndroid");
        var androidBleKey = Enumerable.Range(20, 32).Select(i => (byte)i).ToArray();
        using var host = new SkeinLinkHost(tempDir);
        try
        {
            await host.StartAsync(lanPort: 0, peerCheckPort: 0, enableMdns: false);
            var payload = host.CurrentPairingPayload!;
            var nonce = HexColon.Decode(payload.PairingNonce);
            var expectedMacBleKey = HexColon.Decode(payload.MacBleStaticKey!);
            var expectedServerFp = HexColon.Decode(payload.MacCertFingerprint);

            await PairStageAsync(host.PeerCheckPort, androidCert.Certificate, expectedServerFp, nonce, androidBleKey, expectedMacBleKey);
            host.ConfirmPendingPairing();
            await PairStageAsync(host.PeerCheckPort, androidCert.Certificate, expectedServerFp, nonce, androidBleKey, expectedMacBleKey);

            var lanTcp = new TcpClient();
            await lanTcp.ConnectAsync("127.0.0.1", host.LanPort);
            var lanSsl = new SslStream(lanTcp.GetStream(), false);
            await lanSsl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "localhost",
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ClientCertificates = new X509CertificateCollection { androidCert.Certificate },
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                ApplicationProtocols = [new SslApplicationProtocol(LanPeerCheck.ActivationProtocol)],
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                    cert is not null && Fingerprint.Sha256(new X509Certificate2(cert).RawData).AsSpan().SequenceEqual(expectedServerFp)
            });

            var hello = await Framing.ReadFrameAsync(lanSsl);
            Assert.NotNull(hello);
            var challenge = hello.AsSpan(2 + hello[1], 32).ToArray();
            var activate = new byte[73];
            activate[0] = 7;
            challenge.CopyTo(activate.AsSpan(1, 32));
            nonce.CopyTo(activate.AsSpan(33, 32));
            BinaryPrimitives.WriteUInt64BigEndian(activate.AsSpan(65, 8), 1UL);
            await Framing.WriteFrameAsync(lanSsl, activate);
            await Framing.WriteFrameAsync(lanSsl, MessageCodec.Encode(new Message.SyncSettings(20, true, true, [], 100, "android-mirror")));
            _ = await Framing.ReadFrameAsync(lanSsl);

            await WaitUntilAsync(() => host.HasBulkConnection, TimeSpan.FromSeconds(5));

            int streamCount = 0;
            var stream1Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var stream1Closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondFrame = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.AndroidStream += async (MirrorHeader _, Stream stream, CancellationToken ct) =>
            {
                int idx = Interlocked.Increment(ref streamCount);
                try
                {
                    var f = await MirrorFrame.ReadAsync(stream, ct);
                    if (idx == 1)
                    {
                        stream1Started.TrySetResult();
                        try { await MirrorFrame.ReadAsync(stream, ct); } catch { }
                    }
                    else if (idx == 2)
                    {
                        secondFrame.TrySetResult(f.Data);
                    }
                }
                finally
                {
                    if (idx == 1) stream1Closed.TrySetResult();
                }
            };

            string? fault = null;
            host.MirrorFault += why => fault = why;



            using (var pub1 = await ConnectMirrorAsync(host.MirrorPort, androidCert.Certificate, expectedServerFp))
            {
                await pub1.WriteAsync(new MirrorHeader(572, 1280).Encode());
                await pub1.FlushAsync();
                await new MirrorFrame([1, 2, 3, 4], 10, 1).WriteAsync(pub1, CancellationToken.None);
                await pub1.FlushAsync();
                await stream1Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await pub1.FlushAsync();

            }
            Assert.Null(fault);
            await stream1Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));

            using (var pub2 = await ConnectMirrorAsync(host.MirrorPort, androidCert.Certificate, expectedServerFp))
            {
                await pub2.WriteAsync(new MirrorHeader(572, 1280).Encode());
                await new MirrorFrame([9, 8, 7], 20, 1).WriteAsync(pub2, CancellationToken.None);
                var data = await secondFrame.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(new byte[] { 9, 8, 7 }, data);
            }

            var quality = new MirrorQuality(cloud: false);
            host.StartBroadcast(new MirrorHeader(1280, 720), quality);
            using (var viewer1 = await ConnectMirrorAsync(host.MirrorPort, androidCert.Certificate, expectedServerFp))
            {
                await viewer1.WriteAsync(new MirrorHeader(0, 0, Viewer: true).Encode());
                var hdrBuf = new byte[20];
                await viewer1.ReadExactlyAsync(hdrBuf);
                Assert.Equal(1280, MirrorHeader.Parse(hdrBuf).Width);
                host.PublishFrame(new MirrorFrame([0xAA, 0xBB], 100, 1));
                var got = await MirrorFrame.ReadAsync(viewer1, CancellationToken.None);
                Assert.Equal(new byte[] { 0xAA, 0xBB }, got.Data);
            }

            await Task.Delay(150);

            using (var viewer2 = await ConnectMirrorAsync(host.MirrorPort, androidCert.Certificate, expectedServerFp))
            {
                await viewer2.WriteAsync(new MirrorHeader(0, 0, Viewer: true).Encode());
                var hdrBuf = new byte[20];
                await viewer2.ReadExactlyAsync(hdrBuf);
                Assert.Equal(720, MirrorHeader.Parse(hdrBuf).Height);
                host.PublishFrame(new MirrorFrame([0xCC, 0xDD], 200, 1));
                var got = await MirrorFrame.ReadAsync(viewer2, CancellationToken.None);
                Assert.Equal(new byte[] { 0xCC, 0xDD }, got.Data);
            }

            var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host.MirrorDisconnected += () => disconnected.TrySetResult();
            lanSsl.Dispose();
            lanTcp.Dispose();
            await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(host.HasBulkConnection);
            Assert.Null(host.BroadcastQuality);
        }
        finally
        {
            await host.StopAsync();
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    internal static async Task<SslStream> ConnectMirrorAsync(int port, X509Certificate2 clientCert, byte[] expectedServerFp)
    {
        var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false, (_, cert, _, _) =>
            cert is not null && Fingerprint.Sha256(new X509Certificate2(cert).RawData).AsSpan().SequenceEqual(expectedServerFp));
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "localhost",
            ClientCertificates = new X509CertificateCollection { clientCert },
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck
        });
        return ssl;
    }

    internal static async Task PairStageAsync(
        int port, X509Certificate2 androidCert, byte[] expectedServerFp, byte[] nonce, byte[] androidBleKey, byte[] expectedMacBleKey)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", port);
        using var ssl = new SslStream(tcp.GetStream(), false, (_, cert, _, _) =>
            cert is not null && Fingerprint.Sha256(new X509Certificate2(cert).RawData).AsSpan().SequenceEqual(expectedServerFp));
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "localhost",
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            ClientCertificates = new X509CertificateCollection { androidCert },
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            ApplicationProtocols = [new SslApplicationProtocol(LanPeerCheck.ApplicationProtocol)]
        });
        var hello = await Framing.ReadFrameAsync(ssl);
        Assert.NotNull(hello);
        var challenge = hello!.AsSpan(2 + hello[1], 32).ToArray();
        var prepare = new byte[1 + 32 + 96];
        prepare[0] = 4;
        challenge.CopyTo(prepare.AsSpan(1, 32));
        nonce.CopyTo(prepare.AsSpan(33, 32));
        androidBleKey.CopyTo(prepare.AsSpan(65, 32));
        expectedMacBleKey.CopyTo(prepare.AsSpan(97, 32));
        await Framing.WriteFrameAsync(ssl, prepare);
        _ = await Framing.ReadFrameAsync(ssl);
    }
    internal static async Task WaitUntilAsync(Func<bool> cond, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (!cond())
        {
            if (sw.Elapsed > timeout) throw new TimeoutException();
            await Task.Delay(25);
        }
    }

    private sealed class StubDecoder(bool hardware, string name) : IVideoDecoder
    {
        public bool Hardware => hardware;
        public string BackendName => name;
        public void Process(byte[] data, long ptsUs, Action<byte[], long, bool> deliver, CancellationToken token) { }
        public void Dispose() { }
    }
}
