using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using SkeinLink.Core.Clipboard;
using SkeinLink.Core.Pairing;
using SkeinLink.Core.Personal;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows.Clipboard;
using SkeinLink.Platform.Windows.Security;
using SkeinLink.Transports;
using SkeinLink.Transports.Lan;
using Xunit;

namespace SkeinLink.Integration.Tests;

public sealed class Stage3BPersonalTests
{
    private static readonly string EmptySha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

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

    private static async Task<SslStream> ConnectMtlsAsync(int port, WindowsTlsIdentity clientIdentity, string? alpn = null)
    {
        var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", port);
        var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false, (_, _, _, _) => true);
        var opts = new SslClientAuthenticationOptions
        {
            TargetHost = "localhost",
            ClientCertificates = new X509CertificateCollection { clientIdentity.Certificate },
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck
        };
        if (alpn is not null) opts.ApplicationProtocols = [new SslApplicationProtocol(alpn)];
        await ssl.AuthenticateAsClientAsync(opts);
        return ssl;
    }

    private static async Task<(string StatusLine, Dictionary<string, string> Headers, byte[] Body)> ReadHttpResponseAsync(SslStream ssl)
    {
        using var ms = new MemoryStream();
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

    private static async Task<Message> WaitForMessageAsync<T>(FramedTlsConnection conn, TimeSpan timeout) where T : Message
    {
        using var cts = new CancellationTokenSource(timeout);
        while (!cts.IsCancellationRequested)
        {
            var payload = await conn.ReceiveAsync(cancellationToken: cts.Token);
            if (payload is null) break;
            var msg = MessageCodec.Decode(payload);
            if (msg is T) return msg;
        }
        throw new TimeoutException($"Did not receive {typeof(T).Name} within {timeout}.");
    }

    [Fact]
    public async Task MmsStagingServesFileOverMtlsWithoutRecordingHistoryAndHandlesPersonalProtocol()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"skeinlink-s3b-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var mmsPath = Path.Combine(tempDir, "photo.jpg");
        var mmsBytes = new byte[4096];
        RandomNumberGenerator.Fill(mmsBytes);
        await File.WriteAllBytesAsync(mmsPath, mmsBytes);
        var expectedSha = Convert.ToHexString(SHA256.HashData(mmsBytes)).ToLowerInvariant();

        using var androidCert = WindowsTlsIdentity.CreateEphemeralForTest("CN=FakeAndroid3B");
        var enrollment = new EnrollmentStore(tempDir);
        enrollment.Enroll(androidCert.FingerprintBytes);

        using var host = new SkeinLinkHost(tempDir, new FakeClipboardWatcher(), enableFocusTimer: false);
        try
        {
            await host.StartAsync(lanPort: 0, peerCheckPort: 0, enableMdns: false, fileServerPort: 0);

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

            for (int i = 0; i < 60 && !host.IsConnected; i++) await Task.Delay(25);
            Assert.True(host.IsConnected);

            await host.RequestContactsAsync("Al");
            var reqContacts = (Message.ContactListRequest)await WaitForMessageAsync<Message.ContactListRequest>(controlConn, TimeSpan.FromSeconds(5));
            Assert.Equal("Al", reqContacts.Query);
            await controlConn.SendAsync(MessageCodec.Encode(new Message.ContactList(
                reqContacts.RequestId,
                [new ContactInfo("c1", "Alice", [new ContactPhone("mobile", "+79991234567")])])));
            for (int i = 0; i < 40 && host.PersonalData.Contacts.Count == 0; i++) await Task.Delay(25);
            Assert.Single(host.PersonalData.Contacts);
            Assert.Equal("Alice", host.PersonalData.Contacts[0].DisplayName);

            await controlConn.SendAsync(MessageCodec.Encode(new Message.SmsChanged(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())));
            var threadsReq = (Message.SmsThreadsRequest)await WaitForMessageAsync<Message.SmsThreadsRequest>(controlConn, TimeSpan.FromSeconds(5));
            Assert.NotEmpty(threadsReq.RequestId);

            host.PersonalData.Section = PersonalSection.Messages;
            host.PersonalData.IsWindowOpen = true;
            await controlConn.SendAsync(MessageCodec.Encode(new Message.SmsThreads(threadsReq.RequestId,
                [new SmsConversation("42", "+79991234567", "Alice", "Hello", 100, 0)])));
            var first = (Message.SmsThreadRequest)await WaitForMessageAsync<Message.SmsThreadRequest>(controlConn, TimeSpan.FromSeconds(5));
            Assert.Equal("42", first.ThreadId);
            await controlConn.SendAsync(MessageCodec.Encode(new Message.SmsThread(first.RequestId,
                first.ThreadId, first.Address, "Alice", [new SmsItem("1", "Hello", 100, false)])));
            for (int i = 0; i < 40 && host.PersonalData.Messages.Count == 0; i++) await Task.Delay(25);
            Assert.Equal("Hello", Assert.Single(host.PersonalData.Messages).Body);

            await host.SendMmsAsync("+79991234567", mmsPath, "See photo");
            var sendMms = (Message.SendMms)await WaitForMessageAsync<Message.SendMms>(controlConn, TimeSpan.FromSeconds(5));
            Assert.Equal(host.FileServerPort, sendMms.ServerPort);
            Assert.Equal(mmsBytes.Length, sendMms.SizeBytes);
            Assert.Equal("image/jpeg", sendMms.MimeType);
            Assert.Empty(host.FileTransfers.Items);

            using var httpSsl = await ConnectMtlsAsync(host.FileServerPort, androidCert);
            var httpReq = $"GET /v1/files/{sendMms.DownloadToken} HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n";
            await httpSsl.WriteAsync(Encoding.ASCII.GetBytes(httpReq));
            await httpSsl.FlushAsync();
            var (statusLine, headers, body) = await ReadHttpResponseAsync(httpSsl);
            Assert.StartsWith("HTTP/1.1 200 OK", statusLine);
            Assert.Equal("image/jpeg", headers["Content-Type"]);
            Assert.Equal(mmsBytes.Length.ToString(), headers["Content-Length"]);
            Assert.Equal(expectedSha, headers["X-Skein-SHA256"]);
            Assert.Equal(EmptySha256, headers["X-Skein-Prefix-SHA256"]);
            Assert.Equal("close", headers["Connection"]);
            Assert.Equal(mmsBytes, body);
            await controlConn.SendAsync(MessageCodec.Encode(new Message.SendSmsResult(sendMms.RequestId, false, "permission_required")));
            for (int i = 0; i < 40 && host.PersonalData.Error is null; i++) await Task.Delay(25);
            Assert.Equal("permission_required", host.PersonalData.Error);
            using var retry = await ConnectMtlsAsync(host.FileServerPort, androidCert);
            await retry.WriteAsync(Encoding.ASCII.GetBytes(httpReq));
            await retry.FlushAsync();
            var expired = await ReadHttpResponseAsync(retry);
            Assert.StartsWith("HTTP/1.1 404", expired.StatusLine);
            Assert.Empty(expired.Body);
            Assert.Empty(host.FileTransfers.Items);

            await controlConn.SendAsync(MessageCodec.Encode(new Message.CallState("ringing", "+79991234567", "Alice")));
            for (int i = 0; i < 40 && host.PersonalData.Call.State != "ringing"; i++) await Task.Delay(25);
            Assert.Equal("ringing", host.PersonalData.Call.State);

            await host.SendCallActionAsync("answer");
            var callAction = (Message.CallAction)await WaitForMessageAsync<Message.CallAction>(controlConn, TimeSpan.FromSeconds(5));
            Assert.Equal("answer", callAction.Action);

            controlConn.Dispose();
            for (int i = 0; i < 80 && host.PersonalData.Call.State != "idle"; i++) await Task.Delay(25);
            Assert.Equal("idle", host.PersonalData.Call.State);
        }
        finally
        {
            host.Dispose();
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
