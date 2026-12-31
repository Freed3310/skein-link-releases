using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using SkeinLink.Core.Files;
using SkeinLink.Core.Pairing;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows.Files;
using SkeinLink.Platform.Windows.Security;
using SkeinLink.Transports.Lan;
using Xunit;

namespace SkeinLink.Integration.Tests;

public sealed class ExplorerDurableRecoveryTests : IDisposable
{
    private readonly string _tempDir;
    private readonly WindowsTlsIdentity _serverIdentity;
    private readonly X509Certificate2 _clientCert;
    private readonly EnrollmentStore _enrollment;
    private readonly string _peerId;

    public ExplorerDurableRecoveryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"slw_exp_int_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _serverIdentity = WindowsTlsIdentity.LoadOrCreate(_tempDir);

        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=SkeinTestAndroid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var ephemeral = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        _clientCert = new X509Certificate2(ephemeral.Export(X509ContentType.Pfx));

        _enrollment = new EnrollmentStore(_tempDir);
        byte[] fp = Fingerprint.Sha256(_clientCert.RawData);
        _enrollment.Enroll(fp);
        _peerId = HexColon.Encode(fp);
    }

    public void Dispose()
    {
        _clientCert.Dispose();
        _serverIdentity.Dispose();
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private FileTransferHttpServer CreateServer()
    {
        var store = new FileTransferStore(_tempDir);
        return new FileTransferHttpServer(
            _serverIdentity,
            _enrollment,
            store,
            _tempDir,
            () => Path.Combine(_tempDir, "Downloads"),
            () => "TestPixel");
    }

    private async Task<(TcpClient Tcp, SslStream Ssl)> ConnectClientAsync(int port)
    {
        var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", port);
        var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "localhost",
            ClientCertificates = new X509CertificateCollection { _clientCert }
        });
        return (tcp, ssl);
    }

    private static string Base64Url(string text) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static async Task<(string StatusLine, Dictionary<string, string> Headers, byte[] Body)> ReadHttpResponseAsync(SslStream ssl)
    {
        using var ms = new MemoryStream();
        var buf = new byte[64 * 1024];
        int n;
        while ((n = await ssl.ReadAsync(buf)) > 0)
            ms.Write(buf, 0, n);
        byte[] all = ms.ToArray();
        int sep = all.AsSpan().IndexOf("\r\n\r\n"u8);
        string headerText = Encoding.UTF8.GetString(all, 0, sep);
        var lines = headerText.Split("\r\n");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int c = lines[i].IndexOf(':');
            if (c > 0) headers[lines[i][..c].Trim()] = lines[i][(c + 1)..].Trim();
        }
        return (lines[0], headers, all[(sep + 4)..]);
    }

    [Fact]
    public async Task AndroidToWindows_MultiDropAndServerRestart_ResumesExactOffsetsWithZeroDuplicateBytes()
    {
        byte[] payload = new byte[256 * 1024];
        Random.Shared.NextBytes(payload);
        string sha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        string txId = Guid.NewGuid().ToString("D");

        long totalBytesSentOverWire = 0;

        async Task SendPartialPostAsync(FileTransferHttpServer srv, string reqId, long offset, int sendCount, bool finish)
        {
            srv.ExpectBrowserUpload(reqId, txId, "movie.bin", payload.Length, false,
                BrowserUploadPurpose.Explorer, _peerId, "volume-0/movie.bin", 123456);
            var (tcp, ssl) = await ConnectClientAsync(srv.ListeningPort);
            using (tcp)
            using (ssl)
            {
                string hdr =
                    $"POST /v1/files/{txId} HTTP/1.1\r\n" +
                    $"Host: localhost\r\n" +
                    $"Content-Type: application/octet-stream\r\n" +
                    $"Content-Length: {payload.Length - offset}\r\n" +
                    $"X-Skein-Filename: {Base64Url("movie.bin")}\r\n" +
                    $"X-Skein-Transfer-Id: {txId}\r\n" +
                    $"X-Skein-Offset: {offset}\r\n" +
                    $"X-Skein-Total-Length: {payload.Length}\r\n" +
                    $"X-Skein-SHA256: {sha}\r\n" +
                    $"X-Skein-Browser-Request-Id: {reqId}\r\n\r\n";
                await ssl.WriteAsync(Encoding.UTF8.GetBytes(hdr));
                await ssl.WriteAsync(payload.AsMemory((int)offset, sendCount));
                await ssl.FlushAsync();
                totalBytesSentOverWire += sendCount;
                if (finish)
                {
                    var (status, _, _) = await ReadHttpResponseAsync(ssl);
                    Assert.Contains("201 Created", status);
                }
                else
                {
                    await Task.Delay(50);
                }
            }
            if (!finish) await Task.Delay(120);
        }

        async Task<(long Offset, string Prefix, bool Completed)> HeadAsync(FileTransferHttpServer srv, string? overrideSha = null)
        {
            var (tcp, ssl) = await ConnectClientAsync(srv.ListeningPort);
            using (tcp)
            using (ssl)
            {
                string hdr =
                    $"HEAD /v1/files/{txId} HTTP/1.1\r\n" +
                    $"Host: localhost\r\n" +
                    $"X-Skein-Filename: {Base64Url("movie.bin")}\r\n" +
                    $"X-Skein-Total-Length: {payload.Length}\r\n" +
                    $"X-Skein-SHA256: {overrideSha ?? sha}\r\n\r\n";
                await ssl.WriteAsync(Encoding.UTF8.GetBytes(hdr));
                await ssl.FlushAsync();
                var (status, headers, _) = await ReadHttpResponseAsync(ssl);
                if (status.Contains("409")) return (-1, "", false);
                Assert.Contains("200 OK", status);
                return (long.Parse(headers["X-Skein-Offset"]), headers["X-Skein-Prefix-SHA256"], headers["X-Skein-Completed"] == "true");
            }
        }

        using (var server1 = CreateServer())
        {
            server1.Start(0);
            await SendPartialPostAsync(server1, FileTransferHttpServer.NewExplorerRequestId(), 0, 4096, finish: false);
            var h1 = await HeadAsync(server1);
            Assert.Equal(4096, h1.Offset);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(payload[..4096])).ToLowerInvariant(), h1.Prefix);
            Assert.False(h1.Completed);

            await SendPartialPostAsync(server1, FileTransferHttpServer.NewExplorerRequestId(), 4096, 128 * 1024 - 4096, finish: false);
            server1.PauseExplorer(txId);
        }

        using (var server2 = CreateServer())
        {
            server2.Start(0);
            Assert.True(server2.TryVerifyExplorerPartial(txId, _peerId, out var confirmed, out var prefix, out var err));
            Assert.Null(err);
            Assert.Equal(128 * 1024, confirmed);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(payload[..(128 * 1024)])).ToLowerInvariant(), prefix);

            string alteredSha = new string('f', 64);
            var conflictHead = await HeadAsync(server2, alteredSha);
            Assert.Equal(-1, conflictHead.Offset);

            int to95 = (int)(payload.Length * 0.95) - 128 * 1024;
            await SendPartialPostAsync(server2, FileTransferHttpServer.NewExplorerRequestId(), 128 * 1024, to95, finish: false);
            var h95 = await HeadAsync(server2);
            Assert.Equal(128 * 1024 + to95, h95.Offset);

            string? readyPath = null;
            server2.OnExplorerReady = (id, p) => { if (id == txId) readyPath = p; };
            await SendPartialPostAsync(server2, FileTransferHttpServer.NewExplorerRequestId(), h95.Offset, payload.Length - (int)h95.Offset, finish: true);

            Assert.NotNull(readyPath);
            Assert.Equal(payload.Length, totalBytesSentOverWire); // Zero re-transmitted bytes!
            Assert.Equal(payload, File.ReadAllBytes(readyPath!));

            var doneHead = await HeadAsync(server2);
            Assert.True(doneHead.Completed);
            Assert.Equal(payload.Length, doneHead.Offset);
        }

        using (var server3 = CreateServer())
        {
            Assert.True(server3.TryGetCompletedExplorerStage(txId, _peerId, payload.Length, out var stagePath, out var stageSha));
            Assert.Equal(sha, stageSha);
            Assert.Equal(payload, File.ReadAllBytes(stagePath));
            server3.ConsumeExplorerStage(txId, stagePath);
            Assert.False(File.Exists(stagePath));
            Assert.False(Directory.Exists(Path.GetDirectoryName(stagePath)!));
        }
    }

    [Fact]
    public async Task AndroidToWindows_CorruptedPartialAndExplicitCancel_CleanUpWithoutSilentRetransfer()
    {
        string txCorrupt = Guid.NewGuid().ToString("D");
        string txCancel = Guid.NewGuid().ToString("D");
        string partDir = Path.Combine(_tempDir, "PreviewCache", txCorrupt);
        Directory.CreateDirectory(partDir);
        string partFile = Path.Combine(partDir, $".{txCorrupt}.skeinpart");
        File.WriteAllBytes(partFile, [1, 2, 3, 4, 5, 6, 7, 8]);

        var ledger = new FileTransferLedger(_tempDir);
        ledger.Begin(new FileTransferLedgerEntry
        {
            TransferId = txCorrupt,
            FileName = "corrupt.bin",
            TotalBytes = 100,
            Sha256 = new string('a', 64),
            TemporaryPath = partFile,
            DestinationPath = Path.Combine(partDir, "corrupt.bin"),
            Purpose = BrowserUploadPurpose.Explorer,
            PeerId = _peerId,
            ConfirmedOffset = 8,
            PrefixSha256 = Convert.ToHexString(SHA256.HashData([1, 2, 3, 4, 5, 6, 7, 8])).ToLowerInvariant(),
            State = FileTransferLedgerState.Partial
        });

        File.WriteAllBytes(partFile, [1, 2, 99, 4, 5, 6, 7, 8]);

        using var server = CreateServer();
        Assert.False(server.TryVerifyExplorerPartial(txCorrupt, _peerId, out _, out _, out var err));
        Assert.Equal("corrupted_partial", err);
        Assert.False(File.Exists(partFile));
        Assert.False(Directory.Exists(partDir));

        string cancelDir = Path.Combine(_tempDir, "PreviewCache", txCancel);
        string cancelPart = Path.Combine(cancelDir, $".{txCancel}.skeinpart");
        string cancelReqId = FileTransferHttpServer.NewExplorerRequestId();
        server.Start(0);
        server.ExpectBrowserUpload(cancelReqId, txCancel, "c.bin", 20, false, BrowserUploadPurpose.Explorer, _peerId);
        {
            var (tcp, ssl) = await ConnectClientAsync(server.ListeningPort);
            using (tcp)
            using (ssl)
            {
                string hdr =
                    $"POST /v1/files/{txCancel} HTTP/1.1\r\nHost: localhost\r\nContent-Type: application/octet-stream\r\n" +
                    $"Content-Length: 20\r\nX-Skein-Filename: {Base64Url("c.bin")}\r\nX-Skein-Transfer-Id: {txCancel}\r\n" +
                    $"X-Skein-Offset: 0\r\nX-Skein-Total-Length: 20\r\nX-Skein-SHA256: {new string('b', 64)}\r\n" +
                    $"X-Skein-Browser-Request-Id: {cancelReqId}\r\n\r\n";
                await ssl.WriteAsync(Encoding.UTF8.GetBytes(hdr));
                await ssl.WriteAsync(new byte[] { 1, 2, 3 });
                await ssl.FlushAsync();
                await Task.Delay(50);
            }
        }
        await Task.Delay(120);
        Assert.True(File.Exists(cancelPart));

        server.PauseExplorer(txCancel);
        Assert.True(File.Exists(cancelPart));

        server.Cancel(txCancel);
        Assert.False(File.Exists(cancelPart));
        Assert.False(Directory.Exists(cancelDir));

        Assert.Equal("source_missing", Assert.Throws<IOException>(() =>
            server.StageExplorerRetained(Path.Combine(_tempDir, "does-not-exist.src"), "x.bin", "d", "t1", new string('a', 64), default)).Message);
        Assert.Throws<IOException>(() => ExplorerTransferJournal.EnsureFreeSpace(_tempDir, long.MaxValue / 2));
    }

    [Fact]
    public async Task WindowsToAndroid_RetainedSourceSurvivesProjectionRemovalAndResumesViaRangeWithOneShotTokens()
    {
        byte[] payload = new byte[128 * 1024];
        Random.Shared.NextBytes(payload);
        string expectedSha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        string txId = Guid.NewGuid().ToString("D");

        string ephemeralDir = Path.Combine(_tempDir, "EphemeralProjection");
        Directory.CreateDirectory(ephemeralDir);
        string ephemeralFile = Path.Combine(ephemeralDir, "upload.bin");
        File.WriteAllBytes(ephemeralFile, payload);

        var journal = new ExplorerTransferJournal(_tempDir);
        (string retainedPath, long size, string sha) retained;
        await using (var fs = File.OpenRead(ephemeralFile))
            retained = await journal.RetainSourceAsync(fs, txId, default);
        Assert.Equal(payload.Length, retained.size);
        Assert.Equal(expectedSha, retained.sha);

        File.Delete(ephemeralFile);
        Directory.Delete(ephemeralDir);
        Assert.True(File.Exists(retained.retainedPath));

        using var server = CreateServer();
        server.Start(0);

        var req1 = server.StageExplorerRetained(retained.retainedPath, "upload.bin", "dir-1", txId, expectedSha, default);
        var part1 = new byte[64 * 1024];
        {
            var (tcp, ssl) = await ConnectClientAsync(server.ListeningPort);
            using (tcp)
            using (ssl)
            {
                await ssl.WriteAsync(Encoding.UTF8.GetBytes($"GET /v1/files/{req1.DownloadToken} HTTP/1.1\r\nHost: localhost\r\n\r\n"));
                await ssl.FlushAsync();
                using var ms = new MemoryStream();
                var buf = new byte[16 * 1024];
                int sep = -1;
                while (sep < 0 || ms.Length - (sep + 4) < part1.Length)
                {
                    int n = await ssl.ReadAsync(buf);
                    Assert.True(n > 0);
                    ms.Write(buf, 0, n);
                    if (sep < 0) sep = ms.ToArray().AsSpan().IndexOf("\r\n\r\n"u8);
                }
                Buffer.BlockCopy(ms.ToArray(), sep + 4, part1, 0, part1.Length);
            }
        }
        server.ReleaseExplorerOffer(req1);

        {
            var (tcp, ssl) = await ConnectClientAsync(server.ListeningPort);
            using (tcp)
            using (ssl)
            {
                await ssl.WriteAsync(Encoding.UTF8.GetBytes($"GET /v1/files/{req1.DownloadToken} HTTP/1.1\r\nHost: localhost\r\n\r\n"));
                await ssl.FlushAsync();
                var (status, _, _) = await ReadHttpResponseAsync(ssl);
                Assert.Contains("404", status);
            }
        }

        var req2 = server.StageExplorerRetained(retained.retainedPath, "upload.bin", "dir-1", txId, expectedSha, default);
        Assert.NotEqual(req1.DownloadToken, req2.DownloadToken);
        Assert.NotEqual(req1.RequestId, req2.RequestId);
        byte[] part2;
        {
            var (tcp, ssl) = await ConnectClientAsync(server.ListeningPort);
            using (tcp)
            using (ssl)
            {
                await ssl.WriteAsync(Encoding.UTF8.GetBytes(
                    $"GET /v1/files/{req2.DownloadToken} HTTP/1.1\r\nHost: localhost\r\nRange: bytes={part1.Length}-\r\n\r\n"));
                await ssl.FlushAsync();
                var (status, headers, body) = await ReadHttpResponseAsync(ssl);
                Assert.Contains("206 Partial Content", status);
                Assert.Equal(expectedSha, headers["X-Skein-SHA256"]);
                Assert.Equal(Convert.ToHexString(SHA256.HashData(part1)).ToLowerInvariant(), headers["X-Skein-Prefix-SHA256"]);
                part2 = body;
            }
        }
        server.ReleaseExplorerOffer(req2);

        byte[] combined = [.. part1, .. part2];
        Assert.Equal(payload, combined);

        byte[] tampered = payload.ToArray();
        tampered[10] ^= 0xFF;
        File.WriteAllBytes(retained.retainedPath, tampered);
        var ex = Assert.Throws<IOException>(() =>
            server.StageExplorerRetained(retained.retainedPath, "upload.bin", "dir-1", txId, expectedSha, default));
        Assert.Equal("source_changed", ex.Message);
    }

    [Fact]
    public void OldExplorerRootCleanup_RemovesEmptyRootAndPreservesUserFilesAndJunctionTargets()
    {
        string explorerBase = Path.Combine(_tempDir, "Explorer");
        string emptyRoot = Path.Combine(explorerBase, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(emptyRoot, "Internal storage", "EmptySub"));

        var emptyOutcome = PhoneExplorer.CleanOldExplorerRoot(emptyRoot);
        Assert.True(emptyOutcome.RemovedRoot);
        Assert.Equal(0, emptyOutcome.RetainedCount);
        Assert.False(Directory.Exists(emptyRoot));

        string externalDir = Path.Combine(_tempDir, "ExternalUserData");
        Directory.CreateDirectory(externalDir);
        string externalFile = Path.Combine(externalDir, "precious.txt");
        File.WriteAllText(externalFile, "do-not-delete");

        string dirtyRoot = Path.Combine(explorerBase, Guid.NewGuid().ToString("N"));
        string inner = Path.Combine(dirtyRoot, "Internal storage");
        Directory.CreateDirectory(inner);
        string unsyncedLocal = Path.Combine(inner, "local-edit.txt");
        File.WriteAllText(unsyncedLocal, "unsynced");
        string junctionPath = Path.Combine(inner, "LinkedDocs");
        using (var mk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            "cmd.exe", $"/d /c mklink /J \"{junctionPath}\" \"{externalDir}\"")
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!)
        {
            mk.WaitForExit();
        }

        try
        {
            var dirtyOutcome = PhoneExplorer.CleanOldExplorerRoot(dirtyRoot);
            Assert.False(dirtyOutcome.RemovedRoot);
            Assert.True(dirtyOutcome.RetainedCount >= 2);
            Assert.Equal("unsynced", File.ReadAllText(unsyncedLocal));
            Assert.Equal("do-not-delete", File.ReadAllText(externalFile));
        }
        finally
        {
            if (Directory.Exists(junctionPath)) Directory.Delete(junctionPath, recursive: false);
        }
    }
}
