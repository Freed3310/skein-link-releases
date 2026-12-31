using System.Net;
using System.Net.Sockets;
using SkeinLink.Core.Crypto;
using SkeinLink.Core.Usb;
using SkeinLink.Platform.Windows;
using SkeinLink.Transports.Usb;
using Xunit;

namespace SkeinLink.Integration.Tests;

public sealed class UsbIntegrationTests
{
    [Theory]
    [InlineData(0x8D)]
    [InlineData(0x8E)]
    public async Task ReconnectCarriesControlAndBulkWithoutReplay(byte low)
    {
        var pc = BleX25519KeyPair.Generate();
        var phone = BleX25519KeyPair.Generate();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        for (byte attempt = 1; attempt <= 2; attempt++)
        {
            var (a,b) = Stage3ATransportTests.MemoryPipeStream.CreatePair();
            var host = Task.Run(() =>
            {
                var noise = SecureStreamSession.Handshake(a, pc, true, SessionDomain.UsbV2, phone.PublicKeyRaw);
                var usb = new UsbSession(noise, a.CloseWrite);
                usb.Run(low == 0x8D ? port : 0, low == 0x8E ? port : 0,
                    bytes => usb.Send(new(MuxKind.Control, 0, bytes)), timeout.Token);
            });
            var peer = SecureStreamSession.Handshake(b, phone, false, SessionDomain.UsbV2, pc.PublicKeyRaw);
            void Send(MuxKind kind, uint id, byte[] bytes) => peer.WriteFrame(new MuxFrame(kind,id,bytes).Encode());
            Send(MuxKind.Open, 5, [0,22]);
            Assert.Equal(MuxKind.Close, MuxFrame.Decode(peer.ReadFrame()).Kind);
            Send(MuxKind.Open, 3, [0xE2,low]);
            Send(MuxKind.Data, 3, [attempt,2,3]);
            Send(MuxKind.Control, 0, [attempt]);
            using var server = await listener.AcceptTcpClientAsync(timeout.Token);
            var buffer = new byte[3];
            await server.GetStream().ReadExactlyAsync(buffer, timeout.Token);
            Assert.Equal(new byte[] {attempt,2,3}, buffer);
            Assert.Equal(attempt, MuxFrame.Decode(peer.ReadFrame()).Payload.Single());
            await server.GetStream().WriteAsync(buffer, timeout.Token);
            var data = MuxFrame.Decode(peer.ReadFrame());
            Assert.Equal((MuxKind.Data,3u), (data.Kind,data.Id));
            Assert.Equal(buffer, data.Payload);
            b.CloseWrite();
            await host.WaitAsync(timeout.Token);
            Assert.Equal(0, await server.GetStream().ReadAsync(buffer, timeout.Token));
        }
    }

    [Fact]
    public void EnumerateOnWindows()
    {
        Assert.All(UsbDevices.Present(), device => Assert.StartsWith("USB", device.Id));
        using var monitor = new UsbPowerMonitor(_ => { });
    }
}
