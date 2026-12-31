using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using SkeinLink.Core.Pairing;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows;
using SkeinLink.Platform.Windows.Security;

namespace SkeinLink.Transports.Lan;

public sealed class LanServer : IDisposable
{
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ActivationTimeout = TimeSpan.FromSeconds(5);
    private const long MaxLogBytes = 64 * 1024;

    private readonly WindowsTlsIdentity _tlsIdentity;
    private readonly EnrollmentStore _enrollmentStore;
    private readonly string _deviceId;
    private readonly string _logPath;
    private readonly TimeSpan _heartbeatInterval;
    private readonly Func<byte[]> _getLocalBlePublicKey;
    private readonly Func<Message.SyncSettings> _buildCurrentSettings;
    private readonly Func<byte[], bool> _hasPendingPreparation;
    private readonly Action<byte[]> _onPendingLegacyEnrollment;
    private readonly Action<FramedTlsConnection> _onActiveConnected;
    private readonly Action<FramedTlsConnection> _onActiveDisconnected;
    private readonly Func<Message, Task> _onMessageReceived;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private FramedTlsConnection? _activeConnection;
    private CancellationTokenSource? _heartbeatCts;
    private long _lastPayloadUtcTicks;
    private readonly object _activeLock = new();
    private readonly object _logLock = new();

    public int ListeningPort { get; private set; }

    public bool IsConnected
    {
        get
        {
            lock (_activeLock) return _activeConnection is not null;
        }
    }

    public DateTimeOffset? LastPayloadUtc
    {
        get
        {
            long ticks = Interlocked.Read(ref _lastPayloadUtcTicks);
            return ticks > 0 ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
        }
    }

    public LanServer(
        WindowsTlsIdentity tlsIdentity,
        EnrollmentStore enrollmentStore,
        string deviceId,
        Func<byte[]> getLocalBlePublicKey,
        Func<Message.SyncSettings> buildCurrentSettings,
        Func<byte[], bool> hasPendingPreparation,
        Action<byte[]> onPendingLegacyEnrollment,
        Action<FramedTlsConnection> onActiveConnected,
        Action<FramedTlsConnection> onActiveDisconnected,
        Func<Message, Task> onMessageReceived,
        string? logDirectory = null,
        TimeSpan? heartbeatInterval = null)
    {
        _tlsIdentity = tlsIdentity;
        _enrollmentStore = enrollmentStore;
        _deviceId = deviceId;
        _logPath = Path.Combine(logDirectory ?? WindowsAppPaths.DefaultDataDirectory, "lan.log");
        _heartbeatInterval = heartbeatInterval ?? TimeSpan.FromSeconds(5);
        _getLocalBlePublicKey = getLocalBlePublicKey;
        _buildCurrentSettings = buildCurrentSettings;
        _hasPendingPreparation = hasPendingPreparation;
        _onPendingLegacyEnrollment = onPendingLegacyEnrollment;
        _onActiveConnected = onActiveConnected;
        _onActiveDisconnected = onActiveDisconnected;
        _onMessageReceived = onMessageReceived;
    }

    public void Start(int port = ProtocolConstants.LanPort)
    {
        if (_listener is not null) return;
        _cts = new CancellationTokenSource();
        var listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        _listener = listener;
        ListeningPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        Log($"LanServer listening on 0.0.0.0:{ListeningPort} (heartbeat={_heartbeatInterval.TotalSeconds:0.##}s)");
        _ = Task.Run(() => AcceptLoopAsync(listener, _cts.Token));
    }

    public void Stop()
    {
        StopHeartbeat();
        _cts?.Cancel();
        try { _listener?.Stop(); } catch { }
        _listener = null;
        ListeningPort = 0;

        FramedTlsConnection? active;
        lock (_activeLock)
        {
            active = _activeConnection;
            _activeConnection = null;
        }
        active?.Cancel();
        active?.Dispose();
        _cts?.Dispose();
        _cts = null;
        Log($"LanServer stopped");
    }

    public void DisconnectActive(string reason)
    {
        FramedTlsConnection? active;
        CancellationTokenSource? hb;
        lock (_activeLock)
        {
            active = _activeConnection;
            hb = _heartbeatCts;
            _activeConnection = null;
            _heartbeatCts = null;
            Interlocked.Exchange(ref _lastPayloadUtcTicks, 0);
        }
        if (active is null) return;
        Log($"Disconnecting active LAN: {reason}");
        SafeCancelAndDispose(hb);
        active.Cancel();
        active.Dispose();
        _onActiveDisconnected(active);
    }

    public async Task SendToActiveAsync(Message message, CancellationToken ct = default)
    {
        FramedTlsConnection? active;
        lock (_activeLock)
        {
            active = _activeConnection;
        }
        if (active is null) return;
        var encoded = MessageCodec.Encode(message);
        await active.SendAsync(encoded, ct).ConfigureAwait(false);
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
            catch (SocketException ex)
            {
                Log($"Accept SocketException: {ex.SocketErrorCode}");
                if (ct.IsCancellationRequested) break;
                continue;
            }

            ConfigureKeepAlive(client);
            _ = Task.Run(() => HandleIncomingAsync(client, ct), ct);
        }
    }

    private void ConfigureKeepAlive(TcpClient client)
    {
        try
        {
            client.NoDelay = true;
            var sock = client.Client;
            sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            sock.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 60);
            sock.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 10);
            sock.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 6);
        }
        catch (Exception ex)
        {
            Log($"KeepAlive config warning: {ex.Message}");
        }
    }

    private async Task HandleIncomingAsync(TcpClient client, CancellationToken ct)
    {
        var remoteEndpoint = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
        var options = new SslServerAuthenticationOptions
        {
            ServerCertificateContext = _tlsIdentity.ServerCertificateContext,
            ClientCertificateRequired = true,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            ApplicationProtocols = [new SslApplicationProtocol(LanPeerCheck.ActivationProtocol)],
            RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            {
                if (certificate is null) return false;
                using var remote = new X509Certificate2(certificate);
                return _enrollmentStore.Allows(Fingerprint.Sha256(remote.RawData));
            }
        };

        FramedTlsConnection conn;
        try
        {
            conn = await FramedTlsConnection.AcceptServerAsync(client, options, HandshakeTimeout, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log($"TLS handshake failed from {remoteEndpoint}: {ex.GetType().Name}: {ex.Message}");
            return;
        }

        Log($"TLS accepted from {remoteEndpoint} alpn='{conn.NegotiatedApplicationProtocol}'");
        bool becameActive = false;
        CancellationTokenSource? localHeartbeatCts = null;
        try
        {
            var peerFp = conn.PeerCertificateFingerprint;

            if (_enrollmentStore.Prepared is { } prepared)
            {
                if (conn.NegotiatedApplicationProtocol != LanPeerCheck.ActivationProtocol ||
                    !prepared.FingerprintBytes.AsSpan().SequenceEqual(peerFp))
                {
                    Log($"Rejected prepared peer mismatch from {remoteEndpoint}");
                    return;
                }
                if (!await AcceptLanActivationAsync(conn, prepared, ct).ConfigureAwait(false))
                {
                    Log($"LAN activation failed from {remoteEndpoint}");
                    return;
                }
            }
            else if (_hasPendingPreparation(peerFp))
            {
                Log($"Deferred incoming connection while SAS pending from {remoteEndpoint}");
                return;
            }

            if (_enrollmentStore.PinnedFingerprint is null)
            {
                Log($"Legacy TOFU bootstrap probe from {remoteEndpoint}");
                _onPendingLegacyEnrollment(peerFp);
                return;
            }

            if (!_enrollmentStore.PinnedFingerprint.AsSpan().SequenceEqual(peerFp))
            {
                Log($"Rejected unpinned peer fingerprint from {remoteEndpoint}");
                return;
            }

            FramedTlsConnection? previous;
            CancellationTokenSource? previousHb;
            localHeartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lock (_activeLock)
            {
                previous = _activeConnection;
                previousHb = _heartbeatCts;
                _activeConnection = conn;
                _heartbeatCts = localHeartbeatCts;
            }
            SafeCancelAndDispose(previousHb);
            previous?.Cancel();

            becameActive = true;
            Interlocked.Exchange(ref _lastPayloadUtcTicks, DateTimeOffset.UtcNow.UtcTicks);
            Log($"Active LAN connected from {remoteEndpoint}");
            _onActiveConnected(conn);

            await conn.SendAsync(MessageCodec.Encode(new Message.BleIdentity(_getLocalBlePublicKey())), ct)
                .ConfigureAwait(false);
            await conn.SendAsync(MessageCodec.Encode(_buildCurrentSettings()), ct)
                .ConfigureAwait(false);

            _ = RunHeartbeatLoopAsync(conn, localHeartbeatCts.Token);

            while (!ct.IsCancellationRequested)
            {
                var frame = await conn.ReceiveAsync(cancellationToken: ct).ConfigureAwait(false);
                if (frame is null)
                {
                    Log($"EOF from {remoteEndpoint}");
                    break;
                }

                lock (_activeLock)
                {
                    if (!ReferenceEquals(_activeConnection, conn))
                    {
                        Log($"Superseded connection exiting ({remoteEndpoint})");
                        break;
                    }
                }

                Message decoded;
                try
                {
                    decoded = MessageCodec.Decode(frame);
                }
                catch (Exception ex)
                {
                    Log($"Frame decode error ({frame.Length}B) from {remoteEndpoint}: {ex.Message}");
                    continue;
                }

                Interlocked.Exchange(ref _lastPayloadUtcTicks, DateTimeOffset.UtcNow.UtcTicks);
                await _onMessageReceived(decoded).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Log($"Session ended ({remoteEndpoint}): {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            conn.Dispose();
            if (becameActive)
            {
                bool cleared = false;
                CancellationTokenSource? hbToDispose = null;
                lock (_activeLock)
                {
                    if (ReferenceEquals(_activeConnection, conn))
                    {
                        _activeConnection = null;
                        hbToDispose = _heartbeatCts;
                        _heartbeatCts = null;
                        Interlocked.Exchange(ref _lastPayloadUtcTicks, 0);
                        cleared = true;
                    }
                }
                SafeCancelAndDispose(hbToDispose);
                if (!cleared)
                {
                    SafeCancel(localHeartbeatCts);
                }
                if (cleared)
                {
                    Log($"Active LAN disconnected ({remoteEndpoint})");
                    _onActiveDisconnected(conn);
                }
            }
        }
    }

    private async Task RunHeartbeatLoopAsync(FramedTlsConnection conn, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(_heartbeatInterval, ct).ConfigureAwait(false);
                lock (_activeLock)
                {
                    if (!ReferenceEquals(_activeConnection, conn)) return;
                }

                var (battery, charging) = WindowsPlatformInfo.GetBatteryStatus();
                var heartbeat = new Message.PeerStatus(
                    BatteryLevel: battery,
                    Timestamp: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    IsCharging: charging,
                    PeerPlatform: "windows");
                try
                {
                    await conn.SendAsync(MessageCodec.Encode(heartbeat), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    Log($"Heartbeat send warning: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void StopHeartbeat()
    {
        CancellationTokenSource? hb;
        lock (_activeLock)
        {
            hb = _heartbeatCts;
            _heartbeatCts = null;
        }
        SafeCancelAndDispose(hb);
    }

    private static void SafeCancel(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    private static void SafeCancelAndDispose(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        try { cts.Dispose(); } catch (ObjectDisposedException) { }
    }

    private async Task<bool> AcceptLanActivationAsync(
        FramedTlsConnection conn,
        PreparedAndroidEnrollment prepared,
        CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(ActivationTimeout);

        var challenge = RandomNumberGenerator.GetBytes(LanPeerCheck.ChallengeLength);
        await conn.SendAsync(LanPeerCheck.Hello(_deviceId, challenge), timeoutCts.Token).ConfigureAwait(false);

        var request = await conn.ReceiveAsync(maxFrameSize: 73, timeoutCts.Token).ConfigureAwait(false);
        if (request is null) return false;
        var (revision, readyFrame) = LanPeerCheck.ParseActivation(request, challenge, prepared.Nonce);

        var profileFrame = await conn.ReceiveAsync(maxFrameSize: 1_048_576, timeoutCts.Token).ConfigureAwait(false);
        if (profileFrame is null) return false;
        var profile = MessageCodec.Decode(profileFrame);
        if (profile is not Message.SyncSettings) return false;

        if (!_enrollmentStore.Activate(prepared, revision)) return false;

        await conn.SendAsync(readyFrame, timeoutCts.Token).ConfigureAwait(false);
        await _onMessageReceived(profile).ConfigureAwait(false);
        return true;
    }

    private void Log(string message)
    {
        try
        {
            lock (_logLock)
            {
                if (File.Exists(_logPath) && new FileInfo(_logPath).Length > MaxLogBytes)
                {
                    File.WriteAllText(_logPath, string.Empty);
                }
                File.AppendAllText(_logPath, $"{DateTimeOffset.UtcNow:O} {message}{Environment.NewLine}");
            }
        }
        catch
        {
        }
    }

    public void Dispose() => Stop();
}
