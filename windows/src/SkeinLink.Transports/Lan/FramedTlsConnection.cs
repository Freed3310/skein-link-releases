using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using SkeinLink.Core.Protocol;

namespace SkeinLink.Transports.Lan;

public sealed class FramedTlsConnection : IDisposable
{
    private readonly TcpClient _tcpClient;
    private readonly SslStream _sslStream;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private bool _disposed;

    public byte[] PeerCertificateFingerprint { get; }
    public string NegotiatedApplicationProtocol { get; }

    public FramedTlsConnection(TcpClient tcpClient, SslStream sslStream, byte[] peerFingerprint)
    {
        _tcpClient = tcpClient;
        _sslStream = sslStream;
        PeerCertificateFingerprint = peerFingerprint;
        NegotiatedApplicationProtocol = sslStream.NegotiatedApplicationProtocol.Protocol.Length > 0
            ? System.Text.Encoding.ASCII.GetString(sslStream.NegotiatedApplicationProtocol.Protocol.Span)
            : string.Empty;
    }

    public static async Task<FramedTlsConnection> AcceptServerAsync(
        TcpClient tcpClient,
        SslServerAuthenticationOptions options,
        TimeSpan handshakeTimeout,
        CancellationToken cancellationToken)
    {
        tcpClient.NoDelay = true;
        var sslStream = new SslStream(tcpClient.GetStream(), leaveInnerStreamOpen: false);
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(handshakeTimeout);
            await sslStream.AuthenticateAsServerAsync(options, timeoutCts.Token).ConfigureAwait(false);

            if (sslStream.RemoteCertificate is null)
                throw new ProtocolException("Client did not present a TLS certificate.");

            using var remoteCert = new X509Certificate2(sslStream.RemoteCertificate);
            var fingerprint = Fingerprint.Sha256(remoteCert.RawData);
            return new FramedTlsConnection(tcpClient, sslStream, fingerprint);
        }
        catch
        {
            sslStream.Dispose();
            tcpClient.Dispose();
            throw;
        }
    }

    public async Task SendAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Framing.WriteFrameAsync(_sslStream, payload, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public Task<byte[]?> ReceiveAsync(int maxFrameSize = Framing.MaxFrameSize, CancellationToken cancellationToken = default) =>
        Framing.ReadFrameAsync(_sslStream, maxFrameSize, cancellationToken);

    public void Cancel()
    {
        try { _tcpClient.Close(); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _sslStream.Dispose(); } catch { }
        try { _tcpClient.Dispose(); } catch { }
        _writeLock.Dispose();
    }
}
