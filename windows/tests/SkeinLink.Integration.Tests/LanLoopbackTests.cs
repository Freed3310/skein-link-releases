using System.Buffers.Binary;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows.Network;
using SkeinLink.Platform.Windows.Security;
using SkeinLink.Transports;
using Xunit;

namespace SkeinLink.Integration.Tests;

public sealed class LanLoopbackTests
{
    [Fact]
    public async Task RefreshReplacesQrAndRestartsFiveMinuteWindow()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"skeinlink-qr-{Guid.NewGuid():N}");
        using var host = new SkeinLinkHost(dir);
        try
        {
            await host.StartAsync(lanPort: 0, peerCheckPort: 0, enableMdns: false);
            var first = Assert.IsType<PairingPayload>(host.CurrentPairingPayload);
            var before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Assert.True(first.IsExpired(before + 120L * 86400000));
            host.RefreshVisibleQr();
            var fresh = Assert.IsType<PairingPayload>(host.CurrentPairingPayload);
            Assert.NotEqual(first.PairingNonce, fresh.PairingNonce);
            Assert.Equal(fresh.Encode(), host.PairingQrCborBytes);
            Assert.InRange(fresh.ExpiresAt, before + 300000, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 300000);
            Assert.False(fresh.IsExpired());
            host.RefreshVisibleQr(first);
            Assert.Same(fresh, host.CurrentPairingPayload);
        }
        finally
        {
            await host.StopAsync();
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task StagedEnrollmentActivationAndPeerStatusWorkOverSChannelMtls()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skeinlink-int-{Guid.NewGuid():N}");
        using var androidCert = WindowsTlsIdentity.CreateEphemeralForTest("CN=FakeAndroid");
        var androidBleKey = Enumerable.Range(10, 32).Select(i => (byte)i).ToArray();

        using var host = new SkeinLinkHost(tempDir);
        try
        {
            await host.StartAsync(lanPort: 0, peerCheckPort: 0, enableMdns: false);
            Assert.True(host.IsListening, host.StartupError);
            var payload = host.CurrentPairingPayload!;
            var nonce = HexColon.Decode(payload.PairingNonce);
            var expectedMacBleKey = HexColon.Decode(payload.MacBleStaticKey!);
            var expectedServerFp = HexColon.Decode(payload.MacCertFingerprint);

            var prepState1 = await SendPrepareAsync(host.PeerCheckPort, androidCert.Certificate, expectedServerFp, nonce, androidBleKey, expectedMacBleKey);
            Assert.Equal((byte)PreparationState.WaitingForMac, prepState1);
            Assert.NotNull(host.SasCode);
            Assert.Equal(6, host.SasCode!.Length);
            host.RefreshVisibleQr();
            Assert.Equal(PairingStage.ConfirmSas, host.CurrentPairingStage);
            Assert.Same(payload, host.CurrentPairingPayload);

            host.ConfirmPendingPairing();
            Assert.True(host.AwaitingPairingActivation);

            var prepState2 = await SendPrepareAsync(host.PeerCheckPort, androidCert.Certificate, expectedServerFp, nonce, androidBleKey, expectedMacBleKey);
            Assert.Equal((byte)PreparationState.Prepared, prepState2);

            using var tcp = new TcpClient();
            await tcp.ConnectAsync("127.0.0.1", host.LanPort);
            using var ssl = new SslStream(tcp.GetStream(), false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "localhost",
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                ClientCertificates = new X509CertificateCollection { androidCert.Certificate },
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                ApplicationProtocols = [new SslApplicationProtocol(LanPeerCheck.ActivationProtocol)],
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                    cert is not null && Fingerprint.Sha256(new X509Certificate2(cert).RawData).AsSpan().SequenceEqual(expectedServerFp)
            });

            var hello = await Framing.ReadFrameAsync(ssl);
            Assert.NotNull(hello);
        var challenge = hello!.AsSpan(2 + hello[1], 32).ToArray();
            var activate = new byte[73];
            activate[0] = 7;
            challenge.CopyTo(activate.AsSpan(1, 32));
            nonce.CopyTo(activate.AsSpan(33, 32));
            BinaryPrimitives.WriteUInt64BigEndian(activate.AsSpan(65, 8), 1UL);
            await Framing.WriteFrameAsync(ssl, activate);
            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(new Message.SyncSettings(
                20, true, true, [], 100, "android-test")));

            var ready = await Framing.ReadFrameAsync(ssl);
            Assert.Equal(8, ready![0]);
            Assert.IsType<Message.BleIdentity>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));
            Assert.IsType<Message.SyncSettings>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));

            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(
                new Message.PeerStatus(84, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), IsCharging: true)));

            for (int i = 0; i < 40 && host.PeerBatteryLevel != 84; i++) await Task.Delay(50);
            Assert.True(host.IsPaired);
            Assert.Equal(HostConnectionState.Connected, host.ConnectionState);
            Assert.Equal(84, host.PeerBatteryLevel);
            Assert.Equal(true, host.PeerIsCharging);
        }
        finally
        {
            await host.StopAsync();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task LegacyFirstTimePairingWithoutAlpnWorksOverSChannelMtls()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skeinlink-leg-{Guid.NewGuid():N}");
        using var androidCert = WindowsTlsIdentity.CreateEphemeralForTest("CN=FakeAndroidLegacy");
        using var host = new SkeinLinkHost(tempDir);
        try
        {
            await host.StartAsync(lanPort: 0, peerCheckPort: 0, enableMdns: false);
            var payload = host.CurrentPairingPayload!;
            var nonce = HexColon.Decode(payload.PairingNonce);
            var expectedServerFp = HexColon.Decode(payload.MacCertFingerprint);

            byte[] seenServerFp = [];
            using (var probeTcp = new TcpClient())
            {
                await probeTcp.ConnectAsync("127.0.0.1", host.LanPort);
                using var probeSsl = new SslStream(probeTcp.GetStream(), false);
                await probeSsl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = "localhost",
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    ClientCertificates = new X509CertificateCollection { androidCert.Certificate },
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    RemoteCertificateValidationCallback = (_, cert, _, _) =>
                    {
                        if (cert is null) return false;
                        seenServerFp = Fingerprint.Sha256(new X509Certificate2(cert).RawData);
                        return seenServerFp.AsSpan().SequenceEqual(expectedServerFp);
                    }
                });
            }

            var expectedCode = SasTranscript.DeriveShortCode(
                SasTranscript.Compute(nonce, expectedServerFp, androidCert.FingerprintBytes));

            for (int i = 0; i < 40 && host.SasCode is null; i++) await Task.Delay(50);
            Assert.Equal(expectedCode, host.SasCode);

            host.ConfirmPendingPairing();
            Assert.True(host.IsPaired);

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
            Assert.IsType<Message.SyncSettings>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));

            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(
                new Message.PeerStatus(77, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), IsCharging: false)));

            for (int i = 0; i < 40 && host.PeerBatteryLevel != 77; i++) await Task.Delay(50);
            Assert.Equal(HostConnectionState.Connected, host.ConnectionState);
            Assert.Equal(77, host.PeerBatteryLevel);
            Assert.Equal(false, host.PeerIsCharging);
        }
        finally
        {
            await host.StopAsync();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void NetworkResolverAndMdnsAdvertiserWorkWithoutCrashing()
    {
        var ip = LocalNetworkResolver.GetPrimaryIPv4Address();
        Assert.False(string.IsNullOrWhiteSpace(ip));

        using var mdns = new WindowsMdnsAdvertiser();
        bool started = mdns.Start($"win-smoke-{Guid.NewGuid():N}", ProtocolConstants.MdnsServiceType, 57996);
        Assert.True(started, mdns.Status);
        mdns.Stop();
    }

    [Fact]
    public async Task LanHeartbeatKeepsConnectionAliveAndExtractsAndroidDeviceName()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skeinlink-hb-{Guid.NewGuid():N}");
        using var androidCert = WindowsTlsIdentity.CreateEphemeralForTest("CN=FakeAndroidHb");
        using var host = new SkeinLinkHost(tempDir);
        try
        {
            await host.StartAsync(
                lanPort: 0,
                peerCheckPort: 0,
                enableMdns: false,
                heartbeatInterval: TimeSpan.FromMilliseconds(200));
            var payload = host.CurrentPairingPayload!;
            var expectedServerFp = HexColon.Decode(payload.MacCertFingerprint);

            using (var probeTcp = new TcpClient())
            {
                await probeTcp.ConnectAsync("127.0.0.1", host.LanPort);
                using var probeSsl = new SslStream(probeTcp.GetStream(), false);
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
            Assert.IsType<Message.SyncSettings>(MessageCodec.Decode(await Framing.ReadFrameAsync(ssl)));

            var catalog = new Message.Unknown("notification_app_catalog", CborValue.MakeMap(
                ("catalogId", new CborValue.Text("cat-1")),
                ("deviceName", new CborValue.Text("Test phone")),
                ("pageIndex", new CborValue.Uint(0)),
                ("pageCount", new CborValue.Uint(1)),
                ("apps", new CborValue.Array([]))));
            await Framing.WriteFrameAsync(ssl, MessageCodec.Encode(catalog));

            var hb1 = MessageCodec.Decode(await Framing.ReadFrameAsync(ssl));
            var hb2 = MessageCodec.Decode(await Framing.ReadFrameAsync(ssl));
            Assert.IsType<Message.PeerStatus>(hb1);
            Assert.IsType<Message.PeerStatus>(hb2);

            for (int i = 0; i < 40 && host.AndroidDeviceName != "Test phone"; i++) await Task.Delay(50);
            Assert.Equal("Test phone", host.AndroidDeviceName);
            Assert.True(File.Exists(Path.Combine(tempDir, "lan.log")));
        }
        finally
        {
            await host.StopAsync();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private static async Task<byte> SendPrepareAsync(
        int port,
        X509Certificate2 clientCert,
        byte[] expectedServerFp,
        byte[] nonce,
        byte[] androidBleKey,
        byte[] expectedMacBleKey)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", port);
        using var ssl = new SslStream(tcp.GetStream(), false);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "localhost",
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            ClientCertificates = new X509CertificateCollection { clientCert },
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            ApplicationProtocols = [new SslApplicationProtocol(LanPeerCheck.ApplicationProtocol)],
            RemoteCertificateValidationCallback = (_, cert, _, _) =>
                cert is not null && Fingerprint.Sha256(new X509Certificate2(cert).RawData).AsSpan().SequenceEqual(expectedServerFp)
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
        var response = await Framing.ReadFrameAsync(ssl);
        Assert.NotNull(response);
        return response![1];
    }
}
