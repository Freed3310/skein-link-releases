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

public sealed class MicrophoneIntegrationTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public async Task PinnedLanOnlyManualRestartAndBoundedPcm()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"slw_mic_{Guid.NewGuid():N}");
        using var androidCert = WindowsTlsIdentity.CreateEphemeralForTest("CN=MicTestAndroid");
        var androidBleKey = Enumerable.Range(20, 32).Select(i => (byte)i).ToArray();
        using var host = new SkeinLinkHost(tempDir);
        try
        {
            await host.StartAsync(lanPort: 0, peerCheckPort: 0, enableMdns: false, enableSecondaryTransports: false);
            var payload = host.CurrentPairingPayload!;
            var nonce = HexColon.Decode(payload.PairingNonce);
            var expectedMacBleKey = HexColon.Decode(payload.MacBleStaticKey!);
            var expectedServerFp = HexColon.Decode(payload.MacCertFingerprint);

            await Stage3CMirrorIntegrationTests.PairStageAsync(host.PeerCheckPort, androidCert.Certificate, expectedServerFp, nonce, androidBleKey, expectedMacBleKey);
            host.ConfirmPendingPairing();
            await Stage3CMirrorIntegrationTests.PairStageAsync(host.PeerCheckPort, androidCert.Certificate, expectedServerFp, nonce, androidBleKey, expectedMacBleKey);

            using var lanTcp = new TcpClient();
            await lanTcp.ConnectAsync("127.0.0.1", host.LanPort);
            using var lanSsl = new SslStream(lanTcp.GetStream(), false);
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

            await Stage3CMirrorIntegrationTests.WaitUntilAsync(() => host.HasBulkConnection, TimeSpan.FromSeconds(5));

            Task Wait(Func<bool> condition) => Stage3CMirrorIntegrationTests.WaitUntilAsync(condition, TimeSpan.FromSeconds(5));
            Task<SslStream> Connect(int port, X509Certificate2 certificate) =>
                Stage3CMirrorIntegrationTests.ConnectMirrorAsync(port, certificate, expectedServerFp);
            byte[] header = Convert.FromHexString("534B4155000000010000BB800000000100000002");
            var packet = new byte[9604];
            BinaryPrimitives.WriteInt32BigEndian(packet, 9600);
            BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(4), -12345);
            Assert.False(host.Microphone.Active);
            int port = host.StartMicrophoneCheck(0);
            Assert.True(port > 0);
            Assert.Equal(port, host.StartMicrophoneCheck(0));
            using var other = WindowsTlsIdentity.CreateEphemeralForTest("CN=UnknownAndroid");
            try
            {
                using var foreign = await Connect(port, other.Certificate);
                await foreign.WriteAsync(header);
                await foreign.WriteAsync(packet);
            }
            catch (Exception ex) when (ex is AuthenticationException or IOException) { }
            await Wait(() => !host.Microphone.Active);
            Assert.Equal(0, host.Microphone.Bytes);

            using (var broken = await Connect(host.StartMicrophoneCheck(0), androidCert.Certificate))
            {
                await broken.WriteAsync(header);
                await broken.WriteAsync(packet.AsMemory(0, 100));
            }
            await Wait(() => host.Microphone.State == MicState.Disconnected);
            Assert.Equal(0, host.Microphone.Bytes);

            using var good = await Connect(host.StartMicrophoneCheck(0), androidCert.Certificate);
            foreach (byte value in header) await good.WriteAsync(new byte[] { value });
            var latencies = new List<double>();
            for (int i = 1; i <= 30; i++)
            {
                var start = Stopwatch.GetTimestamp();
                await good.WriteAsync(packet.AsMemory(0, 3));
                await good.WriteAsync(packet.AsMemory(3));
                using var timeout = new CancellationTokenSource(3000);
                while (host.Microphone.Frames < i) await Task.Delay(1, timeout.Token);
                latencies.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                Assert.Equal(12345, host.Microphone.Peak);
            }
            latencies.Sort();
            Assert.Equal(30, host.Microphone.Frames);
            Assert.Equal(288000, host.Microphone.Bytes);
            output.WriteLine($"30/30, 288000 bytes, observed ms median={latencies[15]:F2} p95={latencies[28]:F2}");
            host.StopMicrophoneCheck();
            host.StopMicrophoneCheck();
            Assert.False(host.Microphone.Active);
            using var again = await Connect(host.StartMicrophoneCheck(0), androidCert.Certificate);
            await again.WriteAsync(header);
            await again.WriteAsync(packet);
            await Wait(() => host.Microphone.Frames == 1);
            lanSsl.Dispose();
            await Wait(() => host.Microphone.State == MicState.RouteLost);
            Assert.Equal(0, host.StartMicrophoneCheck(0));
        }
        finally
        {
            await host.StopAsync();
            host.Dispose();
            Directory.Delete(tempDir, true);
        }
    }
}
