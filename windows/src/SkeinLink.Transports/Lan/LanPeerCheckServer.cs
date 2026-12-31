using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using SkeinLink.Core.Pairing;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows.Security;

namespace SkeinLink.Transports.Lan;

public sealed class LanPeerCheckServer : IDisposable
{
    private const int MaxConcurrentConnections = 4;
    private static readonly TimeSpan ExchangeTimeout = TimeSpan.FromSeconds(5);

    private readonly WindowsTlsIdentity _tlsIdentity;
    private readonly EnrollmentStore _enrollmentStore;
    private readonly string _deviceId;
    private readonly Func<byte[], byte[]?, bool, Task<bool>> _onRevocation;
    private readonly Func<byte[], PreparationCommand, PreparationState> _onPreparation;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private int _activeConnections;

    public int ListeningPort { get; private set; }

    public LanPeerCheckServer(
        WindowsTlsIdentity tlsIdentity,
        EnrollmentStore enrollmentStore,
        string deviceId,
        Func<byte[], byte[]?, bool, Task<bool>> onRevocation,
        Func<byte[], PreparationCommand, PreparationState> onPreparation)
    {
        _tlsIdentity = tlsIdentity;
        _enrollmentStore = enrollmentStore;
        _deviceId = deviceId;
        _onRevocation = onRevocation;
        _onPreparation = onPreparation;
    }

    public void Start(int port = ProtocolConstants.LanPeerCheckPort)
    {
        if (_listener is not null) return;
        _cts = new CancellationTokenSource();
        var listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        _listener = listener;
        ListeningPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(listener, _cts.Token));
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _listener?.Stop(); } catch { }
        _listener = null;
        ListeningPort = 0;
        _cts?.Dispose();
        _cts = null;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if (ct.IsCancellationRequested) break; continue; }

            if (Interlocked.Increment(ref _activeConnections) > MaxConcurrentConnections)
            {
                Interlocked.Decrement(ref _activeConnections);
                client.Dispose();
                continue;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await HandleClientAsync(client, ct).ConfigureAwait(false);
                }
                catch
                {
                }
                finally
                {
                    Interlocked.Decrement(ref _activeConnections);
                }
            }, ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(ExchangeTimeout);

        var options = new SslServerAuthenticationOptions
        {
            ServerCertificateContext = _tlsIdentity.ServerCertificateContext,
            ClientCertificateRequired = true,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            ApplicationProtocols = [new SslApplicationProtocol(LanPeerCheck.ApplicationProtocol)],
            RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            {
                if (certificate is null) return false;
                using var remote = new X509Certificate2(certificate);
                return _enrollmentStore.Allows(Fingerprint.Sha256(remote.RawData));
            }
        };

        using var conn = await FramedTlsConnection.AcceptServerAsync(client, options, ExchangeTimeout, timeoutCts.Token)
            .ConfigureAwait(false);
        if (conn.NegotiatedApplicationProtocol != LanPeerCheck.ApplicationProtocol) return;

        var challenge = RandomNumberGenerator.GetBytes(LanPeerCheck.ChallengeLength);
        await conn.SendAsync(LanPeerCheck.Hello(_deviceId, challenge), timeoutCts.Token).ConfigureAwait(false);

        var frame = await conn.ReceiveAsync(maxFrameSize: 129, timeoutCts.Token).ConfigureAwait(false);
        if (frame is null || frame.Length == 0) return;

        switch (frame[0])
        {
            case 2:
                LanPeerCheck.VerifyProof(frame, challenge);
                bool enrolled = _enrollmentStore.PinnedFingerprint is { } pinned &&
                                pinned.AsSpan().SequenceEqual(conn.PeerCertificateFingerprint);
                await conn.SendAsync(LanPeerCheck.Result(enrolled, challenge), timeoutCts.Token).ConfigureAwait(false);
                break;

            case 9:
                var nonce = LanPeerCheck.ParseRevocationNonce(frame, challenge);
                bool revoked = await _onRevocation(conn.PeerCertificateFingerprint, nonce, nonce is not null)
                    .ConfigureAwait(false);
                await conn.SendAsync(LanPeerCheck.RevocationResult(revoked, challenge), timeoutCts.Token).ConfigureAwait(false);
                break;

            default:
                var command = LanPeerCheck.ParsePreparationCommand(frame, challenge);
                var state = _onPreparation(conn.PeerCertificateFingerprint, command);
                await conn.SendAsync(LanPeerCheck.PreparationResult(state, challenge), timeoutCts.Token).ConfigureAwait(false);
                break;
        }
    }

    public void Dispose() => Stop();
}
