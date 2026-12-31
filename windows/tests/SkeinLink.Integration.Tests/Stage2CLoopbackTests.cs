using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using SkeinLink.Core.Clipboard;
using SkeinLink.Core.Files;
using SkeinLink.Core.Pairing;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows.Clipboard;
using SkeinLink.Platform.Windows.Security;
using SkeinLink.Transports;
using SkeinLink.Transports.Lan;
using Xunit;

namespace SkeinLink.Integration.Tests;

public sealed class Stage2CLoopbackTests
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

    private static string EncodeBase64Url(string text) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static async Task<SslStream> ConnectMtlsAsync(int port, WindowsTlsIdentity clientIdentity)
    {
        var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", port);
        var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "localhost",
            ClientCertificates = new X509CertificateCollection { clientIdentity.Certificate },
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck
        });
        return ssl;
    }

    private static async Task<(string StatusLine, Dictionary<string, string> Headers, byte[] Body)> ReadHttpResponseAsync(SslStream ssl)
    {
        var ms = new MemoryStream();
        var buf = new byte[16 * 1024];
        while (true)
        {
            int n = await ssl.ReadAsync(buf);
            if (n == 0) break;
            ms.Write(buf, 0, n);
        }
        var all = ms.ToArray();
        var sep = Encoding.ASCII.GetBytes("\r\n\r\n");
        int idx = all.AsSpan().IndexOf(sep);
        Assert.True(idx > 0, "Invalid HTTP response");
        string head = Encoding.UTF8.GetString(all, 0, idx);
        var lines = head.Split("\r\n");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon > 0) headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }
        return (lines[0], headers, all[(idx + 4)..]);
    }

    [Fact]
    public async Task FileServerHandlesOutgoingRangeResumeIncomingResumablePostReplayAndSyncPackage()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skeinlink-s2c-{Guid.NewGuid():N}");
        var receiveDir = Path.Combine(tempDir, "received");
        var syncDir = Path.Combine(tempDir, "sync");
        var peerSyncDir = Path.Combine(tempDir, "peer-sync");
        var peerSyncState = Path.Combine(tempDir, "peer-sync-state");
        Directory.CreateDirectory(receiveDir);
        Directory.CreateDirectory(syncDir);
        Directory.CreateDirectory(peerSyncDir);

        using var androidCert = WindowsTlsIdentity.CreateEphemeralForTest("CN=FakeAndroid2C");
        var enrollment = new EnrollmentStore(tempDir);
        enrollment.Enroll(androidCert.FingerprintBytes);

        using var host = new SkeinLinkHost(tempDir, new FakeClipboardWatcher(), enableFocusTimer: false);
        try
        {
            await host.StartAsync(lanPort: 0, peerCheckPort: 0, enableMdns: false, fileServerPort: 0);
            Assert.True(host.LanPort > 0);
            Assert.True(host.FileServerPort > 0);
            host.SetFileDownloadDirectory(receiveDir);
            host.SetCreateSkeinLinkSubfolder(false);
            host.SelectSyncFolder(syncDir);

            using var controlTcp = new TcpClient();
            await controlTcp.ConnectAsync("127.0.0.1", host.LanPort);
            using var controlSsl = new SslStream(controlTcp.GetStream(), leaveInnerStreamOpen: false, (_, _, _, _) => true);
            await controlSsl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "localhost",
                ClientCertificates = new X509CertificateCollection { androidCert.Certificate },
                ApplicationProtocols = [new SslApplicationProtocol(LanPeerCheck.ActivationProtocol)],
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            });
            var controlConn = new FramedTlsConnection(controlTcp, controlSsl, []);

            for (int i = 0; i < 50 && !host.IsConnected; i++) await Task.Delay(25);
            Assert.True(host.IsConnected);

            string sourcePath = Path.Combine(tempDir, "outgoing.bin");
            byte[] payload = RandomNumberGenerator.GetBytes(2048);
            string expectedSha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            File.WriteAllBytes(sourcePath, payload);

            host.SendFiles([sourcePath]);

            Message.FileOffer? offer = null;
            for (int i = 0; i < 80 && offer is null; i++)
            {
                var frame = await controlConn.ReceiveAsync();
                if (frame is not null && MessageCodec.Decode(frame) is Message.FileOffer fo) offer = fo;
            }
            Assert.NotNull(offer);
            Assert.Equal(host.FileServerPort, offer.ServerPort);

            using (var ssl = await ConnectMtlsAsync(host.FileServerPort, androidCert))
            {
                var getReq = $"GET /v1/files/{offer.DownloadToken} HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n";
                await ssl.WriteAsync(Encoding.UTF8.GetBytes(getReq));
                var (status, headers, body) = await ReadHttpResponseAsync(ssl);
                Assert.Contains("200 OK", status);
                Assert.Equal(expectedSha, headers["X-Skein-SHA256"]);
                Assert.Equal(payload, body);
            }

            using (var ssl = await ConnectMtlsAsync(host.FileServerPort, androidCert))
            {
                var rangeReq = $"GET /v1/files/{offer.DownloadToken} HTTP/1.1\r\nHost: localhost\r\nRange: bytes=512-\r\nConnection: close\r\n\r\n";
                await ssl.WriteAsync(Encoding.UTF8.GetBytes(rangeReq));
                var (status, headers, body) = await ReadHttpResponseAsync(ssl);
                Assert.Contains("206 Partial Content", status);
                Assert.Equal("bytes 512-2047/2048", headers["Content-Range"]);
                Assert.Equal(payload.AsSpan(512).ToArray(), body);
            }

            await controlConn.SendAsync(MessageCodec.Encode(new Message.FileResult(offer.TransferId, true)));
            for (int i = 0; i < 50 && host.FileTransfers.Items.FirstOrDefault(x => x.Id == offer.TransferId)?.State != FileTransferState.Completed; i++)
                await Task.Delay(25);
            Assert.Equal(FileTransferState.Completed, host.FileTransfers.Items.First(x => x.Id == offer.TransferId).State);

            byte[] incoming = RandomNumberGenerator.GetBytes(1024);
            string inSha = Convert.ToHexString(SHA256.HashData(incoming)).ToLowerInvariant();
            string inTid = "tx-resumable-1";
            string encName = EncodeBase64Url("report.bin");

            using (var ssl = await ConnectMtlsAsync(host.FileServerPort, androidCert))
            {
                var postHead =
                    $"POST /v1/files/{inTid} HTTP/1.1\r\nHost: localhost\r\n" +
                    $"Content-Type: application/octet-stream\r\n" +
                    $"Content-Length: {incoming.Length}\r\n" +
                    $"X-Skein-Offset: 0\r\n" +
                    $"X-Skein-Total-Length: {incoming.Length}\r\n" +
                    $"X-Skein-SHA256: {inSha}\r\n" +
                    $"X-Skein-Filename: {encName}\r\nConnection: close\r\n\r\n";
                await ssl.WriteAsync(Encoding.UTF8.GetBytes(postHead));
                await ssl.WriteAsync(incoming.AsMemory(0, 400));
                await ssl.FlushAsync();

                for (int i = 0; i < 40 && !(host.FileTransfers.Items.FirstOrDefault(x => x.Id == inTid)?.Progress > 0); i++)
                {
                    await Task.Delay(25);
                }
                Assert.True(host.FileTransfers.Items.FirstOrDefault(x => x.Id == inTid)?.Progress > 0);
                await ssl.ShutdownAsync();
            }

            long confirmedOffset = 0;
            for (int attempt = 0; attempt < 20; attempt++)
            {
                await Task.Delay(50);
                using var ssl = await ConnectMtlsAsync(host.FileServerPort, androidCert);
                var headReq =
                    $"HEAD /v1/files/{inTid} HTTP/1.1\r\nHost: localhost\r\n" +
                    $"X-Skein-Total-Length: {incoming.Length}\r\n" +
                    $"X-Skein-SHA256: {inSha}\r\n" +
                    $"X-Skein-Filename: {encName}\r\nConnection: close\r\n\r\n";
                await ssl.WriteAsync(Encoding.UTF8.GetBytes(headReq));
                var (status, headers, _) = await ReadHttpResponseAsync(ssl);
                Assert.Contains("200 OK", status);
                Assert.Equal("false", headers["X-Skein-Completed"]);
                confirmedOffset = long.Parse(headers["X-Skein-Offset"]);
                if (confirmedOffset == 400) break;
            }
            Assert.Equal(400, confirmedOffset);

            using (var ssl = await ConnectMtlsAsync(host.FileServerPort, androidCert))
            {
                long rem = incoming.Length - confirmedOffset;
                var postHead =
                    $"POST /v1/files/{inTid} HTTP/1.1\r\nHost: localhost\r\n" +
                    $"Content-Type: application/octet-stream\r\n" +
                    $"Content-Length: {rem}\r\n" +
                    $"X-Skein-Offset: {confirmedOffset}\r\n" +
                    $"X-Skein-Total-Length: {incoming.Length}\r\n" +
                    $"X-Skein-SHA256: {inSha}\r\n" +
                    $"X-Skein-Filename: {encName}\r\nConnection: close\r\n\r\n";
                await ssl.WriteAsync(Encoding.UTF8.GetBytes(postHead));
                await ssl.WriteAsync(incoming.AsMemory((int)confirmedOffset));
                await ssl.FlushAsync();
                var (status, _, _) = await ReadHttpResponseAsync(ssl);
                Assert.Contains("201 Created", status);
            }

            Assert.Equal(incoming, File.ReadAllBytes(Path.Combine(receiveDir, "report.bin")));

            using (var ssl = await ConnectMtlsAsync(host.FileServerPort, androidCert))
            {
                var postHead =
                    $"POST /v1/files/{inTid} HTTP/1.1\r\nHost: localhost\r\n" +
                    $"Content-Type: application/octet-stream\r\n" +
                    $"Content-Length: {incoming.Length}\r\n" +
                    $"X-Skein-Offset: 0\r\n" +
                    $"X-Skein-Total-Length: {incoming.Length}\r\n" +
                    $"X-Skein-SHA256: {inSha}\r\n" +
                    $"X-Skein-Filename: {encName}\r\nConnection: close\r\n\r\n";
                await ssl.WriteAsync(Encoding.UTF8.GetBytes(postHead));
                var (status, _, _) = await ReadHttpResponseAsync(ssl);
                Assert.Contains("201 Created", status);
            }
            Assert.Single(Directory.GetFiles(receiveDir));

            File.WriteAllText(Path.Combine(peerSyncDir, "synced.txt"), "from-android-sync");
            var peerMgr = new SyncFolderManager(peerSyncState);
            var pkg = peerMgr.PreparePackage(peerSyncDir, "android-1")!;
            byte[] pkgBytes = File.ReadAllBytes(pkg.PackagePath);
            string pkgSha = Convert.ToHexString(SHA256.HashData(pkgBytes)).ToLowerInvariant();
            string pkgName = EncodeBase64Url(Path.GetFileName(pkg.PackagePath));
            using (var ssl = await ConnectMtlsAsync(host.FileServerPort, androidCert))
            {
                var postHead =
                    $"POST /v1/files/sync-tx-1 HTTP/1.1\r\nHost: localhost\r\n" +
                    $"Content-Type: {SyncFolderConstants.PackageMime}\r\n" +
                    $"Content-Length: {pkgBytes.Length}\r\n" +
                    $"X-Skein-Offset: 0\r\n" +
                    $"X-Skein-Total-Length: {pkgBytes.Length}\r\n" +
                    $"X-Skein-SHA256: {pkgSha}\r\n" +
                    $"X-Skein-Filename: {pkgName}\r\nConnection: close\r\n\r\n";
                await ssl.WriteAsync(Encoding.UTF8.GetBytes(postHead));
                await ssl.WriteAsync(pkgBytes);
                await ssl.FlushAsync();
                var (status, _, _) = await ReadHttpResponseAsync(ssl);
                Assert.Contains("201 Created", status);
            }
            Assert.Equal("from-android-sync", File.ReadAllText(Path.Combine(syncDir, "synced.txt")));

            host.LoadFileBrowserRoot();
            Message.StorageListRequest? listReq = null;
            for (int i = 0; i < 60 && listReq is null; i++)
            {
                var frame = await controlConn.ReceiveAsync();
                if (frame is not null && MessageCodec.Decode(frame) is Message.StorageListRequest lr) listReq = lr;
            }
            Assert.NotNull(listReq);

            await controlConn.SendAsync(MessageCodec.Encode(new Message.StorageListResponse(
                listReq.RequestId, "", "", "Storage", 0, 1,
                [new StorageEntry("media:all", "Photos & Videos", "inode/directory", 0, 1000, true)])));
            for (int i = 0; i < 40 && host.FileBrowser.RootEntries.Count == 0; i++) await Task.Delay(25);
            Assert.Single(host.FileBrowser.RootEntries);
            Assert.Equal("media:all", host.FileBrowser.RootEntries[0].EntryId);

            await host.StopAsync();
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
