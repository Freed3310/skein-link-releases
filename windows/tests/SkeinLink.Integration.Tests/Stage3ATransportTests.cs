using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using SkeinLink.Core.Cloud;
using SkeinLink.Core.Crypto;
using SkeinLink.Core.Protocol;
using SkeinLink.Core.Settings;
using SkeinLink.Transports;
using SkeinLink.Transports.Cloud;
using Xunit;

namespace SkeinLink.Integration.Tests;

public sealed class Stage3ATransportTests
{
    internal sealed class MemoryPipeStream : IByteStream
    {
        private readonly BlockingCollection<byte> _rx;
        private readonly BlockingCollection<byte> _tx;

        public MemoryPipeStream(BlockingCollection<byte> rx, BlockingCollection<byte> tx)
        {
            _rx = rx;
            _tx = tx;
        }

        public static (MemoryPipeStream A, MemoryPipeStream B) CreatePair()
        {
            var aToB = new BlockingCollection<byte>();
            var bToA = new BlockingCollection<byte>();
            return (new MemoryPipeStream(bToA, aToB), new MemoryPipeStream(aToB, bToA));
        }

        public void WriteRawGarbage(byte[] bytes)
        {
            foreach (var b in bytes) _tx.Add(b);
        }

        public void CloseWrite() => _tx.CompleteAdding();

        public byte[]? ReadExactly(int count)
        {
            var buf = new byte[count];
            for (int i = 0; i < count; i++)
            {
                if (!_rx.TryTake(out var b, TimeSpan.FromSeconds(5)))
                {
                    if (i == 0 && _rx.IsCompleted) return null;
                    throw new SecureStreamException("Pipe timed out or closed mid-frame.");
                }
                buf[i] = b;
            }
            return buf;
        }

        public void Write(ReadOnlySpan<byte> data)
        {
            for (int i = 0; i < data.Length; i++) _tx.Add(data[i]);
        }
    }

    private static X509Certificate2 CreateLocalhostCert(string dnsName = "localhost")
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={dnsName}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment | X509KeyUsageFlags.KeyCertSign,
            true));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(dnsName);
        if (dnsName == "localhost") san.AddIpAddress(IPAddress.Loopback);
        req.CertificateExtensions.Add(san.Build());
        using var ephemeral = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        var pfx = ephemeral.Export(X509ContentType.Pfx, "test");
        return new X509Certificate2(pfx, "test", X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
    }

    [Fact]
    public async Task SecureStreamSessionHandshakesWithResyncAndExchangesFrames()
    {
        var (clientPipe, serverPipe) = MemoryPipeStream.CreatePair();
        clientPipe.WriteRawGarbage([0xFF, 0x00, 0x13, 0x37, 0xAA, 0xBB]);
        serverPipe.WriteRawGarbage([0xDE, 0xAD, 0xBE, 0xEF]);

        var clientKey = BleX25519KeyPair.Generate();
        var serverKey = BleX25519KeyPair.Generate();

        var clientTask = Task.Run(() =>
            SecureStreamSession.Handshake(clientPipe, clientKey, isInitiator: true, SessionDomain.CloudV2, serverKey.PublicKeyRaw));
        var serverTask = Task.Run(() =>
            SecureStreamSession.Handshake(serverPipe, serverKey, isInitiator: false, SessionDomain.CloudV2, clientKey.PublicKeyRaw));

        var results = await Task.WhenAll(clientTask, serverTask);
        results[0].WriteFrame("ping-from-client"u8);
        Assert.Equal("ping-from-client"u8.ToArray(), results[1].ReadFrame());
        results[1].WriteFrame("pong-from-server"u8);
        Assert.Equal("pong-from-server"u8.ToArray(), results[0].ReadFrame());
        clientPipe.CloseWrite();
        Assert.Null(results[1].ReadFrame());
    }

    [Fact]
    public async Task CloudRelayTlsPolicyEnforcesTls13HostnameAndTrust()
    {
        using var cert = CreateLocalhostCert("localhost");

        using (var server = StartTlsFixtureServer(cert, SslProtocols.Tls13))
        {
            using var stream = await CloudRelayTlsPolicy.ConnectRelayAsync(
                new CloudRelayEndpoint("localhost", (ushort)server.Port),
                TimeSpan.FromSeconds(5),
                fixtureTrustAnchors: [cert]);
            Assert.NotNull(stream);
        }

        using var wrongCert = CreateLocalhostCert("wrong.example");
        using (var server = StartTlsFixtureServer(wrongCert, SslProtocols.Tls13))
        {
            await Assert.ThrowsAnyAsync<Exception>(() =>
                CloudRelayTlsPolicy.ConnectRelayAsync(
                    new CloudRelayEndpoint("localhost", (ushort)server.Port),
                    TimeSpan.FromSeconds(5),
                    fixtureTrustAnchors: [wrongCert]));
        }

        using (var server = StartTlsFixtureServer(cert, SslProtocols.Tls13))
        {
            await Assert.ThrowsAnyAsync<Exception>(() =>
                CloudRelayTlsPolicy.ConnectRelayAsync(
                    new CloudRelayEndpoint("localhost", (ushort)server.Port),
                    TimeSpan.FromSeconds(5),
                    fixtureTrustAnchors: null));
        }

        using (var server = StartTlsFixtureServer(cert, SslProtocols.Tls12))
        {
            await Assert.ThrowsAnyAsync<Exception>(() =>
                CloudRelayTlsPolicy.ConnectRelayAsync(
                    new CloudRelayEndpoint("localhost", (ushort)server.Port),
                    TimeSpan.FromSeconds(5),
                    fixtureTrustAnchors: [cert]));
        }

        var plainListener = new TcpListener(IPAddress.Loopback, 0);
        plainListener.Start();
        int plainPort = ((IPEndPoint)plainListener.LocalEndpoint).Port;
        using var plainCts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                using var c = await plainListener.AcceptTcpClientAsync(plainCts.Token);
                await Task.Delay(500, plainCts.Token);
            }
            catch { }
        });
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() =>
                CloudRelayTlsPolicy.ConnectRelayAsync(
                    new CloudRelayEndpoint("localhost", (ushort)plainPort),
                    TimeSpan.FromSeconds(3),
                    fixtureTrustAnchors: [cert]));
        }
        finally
        {
            plainCts.Cancel();
            plainListener.Stop();
        }
    }

    [Fact]
    public async Task CloudTransportControlChannelAndFilesDataTunnelWorkEndToEnd()
    {
        using var cert = CreateLocalhostCert("localhost");
        var pcKey = BleX25519KeyPair.Generate();
        var androidKey = BleX25519KeyPair.Generate();
        const string pairId = "win-test-pair";
        const long epoch = 7;

        var localFilesListener = new TcpListener(IPAddress.Loopback, 0);
        localFilesListener.Start();
        int localFilesPort = ((IPEndPoint)localFilesListener.LocalEndpoint).Port;
        var localFilesReceivedTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(async () =>
        {
            using var client = await localFilesListener.AcceptTcpClientAsync();
            var ns = client.GetStream();
            var buf = new byte[64];
            int n = await ns.ReadAsync(buf);
            localFilesReceivedTcs.TrySetResult(Encoding.UTF8.GetString(buf, 0, n));
            await ns.WriteAsync("file-ack"u8.ToArray());
        });

        var relayListener = new TcpListener(IPAddress.Loopback, 0);
        relayListener.Start();
        int relayPort = ((IPEndPoint)relayListener.LocalEndpoint).Port;
        var expectedControlCred = CloudRendezvous.Credential(pairId, androidKey, pcKey.PublicKeyRaw, service: null, epoch: epoch);
        var expectedFilesCred = CloudRendezvous.Credential(pairId, androidKey, pcKey.PublicKeyRaw, service: "files", epoch: epoch, requestId: "req-files-1");
        var tunnelReplyTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        _ = Task.Run(async () =>
        {
            for (int connIdx = 0; connIdx < 2; connIdx++)
            {
                var client = await relayListener.AcceptTcpClientAsync();
                _ = Task.Run(async () =>
                {
                    using var stream = new SslStream(client.GetStream(), false);
                    await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate = cert,
                        EnabledSslProtocols = SslProtocols.Tls13,
                        ClientCertificateRequired = false
                    });
                    var byteStream = new CloudByteStream(client, stream);
                    var hello = new byte[16];
                    "SKLNK-E2"u8.CopyTo(hello);
                    BinaryPrimitives.WriteUInt64BigEndian(hello.AsSpan(8, 8), (ulong)epoch);
                    byteStream.Write(hello);

                    var reg = byteStream.ReadExactly(CloudRelayProtocol.RegistrationFrameSize)!;
                    var channelId = reg.AsSpan(9, 32).ToArray();
                    byteStream.Write([CloudRelayProtocol.Ready]);

                    if (channelId.AsSpan().SequenceEqual(expectedControlCred.ChannelId))
                    {
                        var session = SecureStreamSession.Handshake(
                            byteStream, androidKey, isInitiator: false, SessionDomain.CloudV2, pcKey.PublicKeyRaw);
                        var clipFrame = session.ReadFrame()!;
                        var clipMsg = Assert.IsType<Message.Clipboard>(MessageCodec.Decode(clipFrame));
                        Assert.Equal("hello-cloud", clipMsg.Text);

                        session.WriteFrame(MessageCodec.Encode(new Message.DataTunnelOpen("files", "req-files-1")));
                        await Task.Delay(500);
                    }
                    else if (channelId.AsSpan().SequenceEqual(expectedFilesCred.ChannelId))
                    {
                        byteStream.Write("file-payload"u8);
                        var ack = byteStream.ReadExactly(8)!;
                        tunnelReplyTcs.TrySetResult(Encoding.UTF8.GetString(ack));
                    }
                });
            }
        });

        var tempDir = Path.Combine(Path.GetTempPath(), "slw_cloud_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        using var transport = new CloudTransport(
            new CloudRelayEndpoint("localhost", (ushort)relayPort),
            pairId,
            pcKey,
            androidKey.PublicKeyRaw,
            filesLocalPort: localFilesPort,
            mirrorLocalPort: localFilesPort,
            microphoneLocalPort: localFilesPort,
            fixtureTrustAnchors: [cert],
            logDirectory: tempDir);

        var connectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.StateChanged += s => { if (s == CloudConnectionState.Connected) connectedTcs.TrySetResult(true); };
        transport.PayloadReceived += payload =>
        {
            var msg = MessageCodec.Decode(payload);
            if (msg is Message.DataTunnelOpen tunnel)
                transport.OpenDataTunnel(tunnel.Service, tunnel.RequestId);
        };

        try
        {
            transport.Start();
            await connectedTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await transport.SendAsync(MessageCodec.Encode(new Message.Clipboard("hello-cloud", 1, "evt-1", pairId)));

            Assert.Equal("file-payload", await localFilesReceivedTcs.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal("file-ack", await tunnelReplyTcs.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            transport.Stop();
            relayListener.Stop();
            localFilesListener.Stop();
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public async Task TransportRouterEnforcesPriorityFailoverBleBanAndLanSupersede()
    {
        bool lan = true, ble = true, cloud = true;
        var sent = new List<(string Transport, string Serial)>();
        bool staleLanDropped = false;
        bool bleReconnected = false;

        var router = new TransportRouter(
            isLanConnected: () => lan,
            isUsbConnected: () => false,
            isBleConnected: () => ble,
            isCloudConnected: () => cloud,
            sendLanAsync: (m, _) => { sent.Add(("lan", m.SerialName)); return Task.CompletedTask; },
            sendUsbAsync: (m, _) => { sent.Add(("usb", m.SerialName)); return Task.CompletedTask; },
            sendBleAsync: (m, _) => { sent.Add(("ble", m.SerialName)); return Task.CompletedTask; },
            sendCloudAsync: (m, _) => { sent.Add(("cloud", m.SerialName)); return Task.CompletedTask; },
            disconnectStaleLan: _ => { staleLanDropped = true; lan = false; },
            requestBleReconnect: _ => bleReconnected = true);

        router.Refresh();
        Assert.Equal("lan", router.ActiveTransportId);
        Assert.True(router.HasBulkConnection);

        var t0 = DateTimeOffset.UtcNow;
        router.RecordActivity("lan", t0);
        router.OnIncomingFrame("ble", t0.AddSeconds(3));
        Assert.False(staleLanDropped);

        router.OnIncomingFrame("ble", t0.AddSeconds(11));
        Assert.True(staleLanDropped);

        router.Refresh();
        Assert.Equal("cloud", router.ActiveTransportId);
        Assert.Equal("cloud", router.PreferredBulkTransportId);

        cloud = false;
        router.Refresh(t0.AddSeconds(25));
        Assert.Equal("ble", router.ActiveTransportId);
        Assert.False(router.HasBulkConnection);
        Assert.True(bleReconnected);

        await router.SendLightAsync(new Message.Clipboard("ok", 1, "e1", "d1"));
        Assert.Equal(("ble", "clipboard"), sent[^1]);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            router.SendLightAsync(new Message.FileOffer("t1", "a.txt", "text/plain", 1, "tok", 57997)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            router.SendBulkControlAsync(new Message.StorageListRequest("r1", "dir", 0, 50)));

        lan = true;
        router.Refresh();
        Assert.Equal("lan", router.ActiveTransportId);
        Assert.True(router.HasBulkConnection);
        await router.SendBulkControlAsync(new Message.StorageListRequest("r2", "dir", 0, 50));
        Assert.Equal(("lan", "storage_list_request"), sent[^1]);
    }

    private static FixtureTlsServer StartTlsFixtureServer(X509Certificate2 cert, SslProtocols protocol) =>
        new(cert, protocol);

    private sealed class FixtureTlsServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        public int Port { get; }

        public FixtureTlsServer(X509Certificate2 cert, SslProtocols protocol)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(async () =>
            {
                try
                {
                    using var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                    using var ssl = new SslStream(client.GetStream(), false);
                    await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate = cert,
                        EnabledSslProtocols = protocol,
                        ClientCertificateRequired = false
                    });
                    await Task.Delay(300, _cts.Token);
                }
                catch { }
            });
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
        }
    }
}
