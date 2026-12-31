using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using SkeinLink.Core.Cloud;
using SkeinLink.Core.Crypto;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows;
using SkeinLink.Platform.Windows.Security;

namespace SkeinLink.Transports.Cloud;

public enum CloudConnectionState
{
    Stopped,
    Connecting,
    Connected
}

public interface ICloudLink : IDisposable
{
    CloudConnectionState State { get; }
    bool IsConnected { get; }
    CloudRelayEndpoint Endpoint { get; }

    event Action<CloudConnectionState>? StateChanged;
    event Action<byte[]>? PayloadReceived;

    void Start();
    void Stop();
    Task SendAsync(byte[] payload, CancellationToken ct = default);
    void OpenDataTunnel(string service, string requestId);
    void RequestReconnect();
}

public sealed class CloudByteStream : IByteStream, IDisposable
{
    private readonly TcpClient _client;
    private readonly Stream _stream;
    private readonly object _lock = new();
    private bool _disposed;

    public CloudByteStream(TcpClient client, Stream stream)
    {
        _client = client;
        _stream = stream;
    }

    public void SetReadTimeout(TimeSpan? timeout)
    {
        lock (_lock)
        {
            if (_disposed) return;
            int ms = timeout.HasValue ? Math.Max(1, (int)timeout.Value.TotalMilliseconds) : Timeout.Infinite;
            _stream.ReadTimeout = ms;
            _client.ReceiveTimeout = ms == Timeout.Infinite ? 0 : ms;
        }
    }

    public byte[]? ReadExactly(int count)
    {
        var buffer = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int read;
            try
            {
                read = _stream.Read(buffer, offset, count - offset);
            }
            catch (IOException ex) when (offset == 0 && ex.InnerException is SocketException se &&
                                         se.SocketErrorCode == SocketError.ConnectionReset)
            {
                return null;
            }
            if (read == 0)
            {
                if (offset == 0) return null;
                throw new SecureStreamException("Stream closed mid-frame.");
            }
            offset += read;
        }
        return buffer;
    }

    public int ReadSome(byte[] buffer) => _stream.Read(buffer, 0, buffer.Length);

    public void Write(ReadOnlySpan<byte> data)
    {
        _stream.Write(data);
        _stream.Flush();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        try { _stream.Dispose(); } catch { }
        try { _client.Dispose(); } catch { }
    }
}

public static class CloudRelayTlsPolicy
{
    public static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(5);

    public static async Task<CloudByteStream> ConnectRelayAsync(
        CloudRelayEndpoint endpoint,
        TimeSpan? connectTimeout = null,
        X509Certificate2[]? fixtureTrustAnchors = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(endpoint.Host) || endpoint.Port == 0)
            throw new ArgumentException($"Invalid cloud relay endpoint: {endpoint.Host}:{endpoint.Port}");

        var client = new TcpClient();
        ConfigureTcp(client);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(connectTimeout ?? DefaultConnectTimeout);

        try
        {
            await client.ConnectAsync(endpoint.Host, endpoint.Port, timeoutCts.Token).ConfigureAwait(false);
            var ssl = new SslStream(
                client.GetStream(),
                leaveInnerStreamOpen: false,
                userCertificateValidationCallback: (_, cert, chain, errors) =>
                    ValidateServerCertificate(endpoint.Host, cert, chain, errors, fixtureTrustAnchors));

            var options = new SslClientAuthenticationOptions
            {
                TargetHost = endpoint.Host,
                EnabledSslProtocols = SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            };
            await ssl.AuthenticateAsClientAsync(options, timeoutCts.Token).ConfigureAwait(false);
            if (ssl.SslProtocol != SslProtocols.Tls13)
            {
                ssl.Dispose();
                throw new AuthenticationException($"Cloud relay negotiated {ssl.SslProtocol}; TLS 1.3 is required.");
            }
            return new CloudByteStream(client, ssl);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public static async Task CheckReachabilityAsync(
        CloudRelayEndpoint endpoint,
        X509Certificate2[]? fixtureTrustAnchors = null,
        CancellationToken ct = default)
    {
        using var stream = await ConnectRelayAsync(endpoint, CheckTimeout, fixtureTrustAnchors, ct).ConfigureAwait(false);
        stream.SetReadTimeout(CheckTimeout);
        await Task.Run(() => _ = CloudRelayProtocol.ReadEpoch(stream), ct).ConfigureAwait(false);
    }

    public static async Task<CloudByteStream> ConnectLoopbackAsync(int localPort, CancellationToken ct = default)
    {
        var client = new TcpClient();
        client.NoDelay = true;
        try
        {
            await client.ConnectAsync("127.0.0.1", localPort, ct).ConfigureAwait(false);
            return new CloudByteStream(client, client.GetStream());
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static bool ValidateServerCertificate(
        string hostname,
        X509Certificate? cert,
        X509Chain? chain,
        SslPolicyErrors errors,
        X509Certificate2[]? fixtureTrustAnchors)
    {
        if (cert is null) return false;

        if (fixtureTrustAnchors is null || fixtureTrustAnchors.Length == 0)
        {
            return errors == SslPolicyErrors.None;
        }

        if ((errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0)
            return false;

        using var customChain = new X509Chain();
        customChain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        customChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        foreach (var anchor in fixtureTrustAnchors)
            customChain.ChainPolicy.CustomTrustStore.Add(anchor);

        var cert2 = cert as X509Certificate2 ?? new X509Certificate2(cert);
        try
        {
            if (!customChain.Build(cert2)) return false;
            return cert2.MatchesHostname(hostname);
        }
        finally
        {
            if (!ReferenceEquals(cert2, cert)) cert2.Dispose();
        }
    }

    private static void ConfigureTcp(TcpClient client)
    {
        client.NoDelay = true;
        try
        {
            var sock = client.Client;
            sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            sock.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 60);
            sock.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 10);
            sock.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 6);
        }
        catch { }
    }
}

public sealed class CloudTransport : ICloudLink
{
    private const long MaxLogBytes = 64 * 1024;
    private static readonly TimeSpan RelayHandshakeTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RelayPeerWaitTimeout = TimeSpan.FromSeconds(35);
    private static readonly TimeSpan InitialBackoff = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(60);

    public CloudRelayEndpoint Endpoint { get; }
    private readonly string _pairId;
    private readonly BleX25519KeyPair _localStatic;
    private readonly byte[] _expectedRemoteStatic;
    private readonly X509Certificate2[]? _fixtureTrustAnchors;
    private readonly string _logPath;
    private readonly CloudPortForwarder[] _dataForwarders;

    private readonly object _stateLock = new();
    private readonly object _logLock = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _wakeSignal = new(0);

    private CancellationTokenSource? _runCts;
    private CloudByteStream? _activeStream;
    private SecureStreamSession? _activeSession;
    private CloudConnectionState _state = CloudConnectionState.Stopped;
    private bool _running;
    private bool _disposed;

    public CloudConnectionState State
    {
        get { lock (_stateLock) return _state; }
    }

    public bool IsConnected => State == CloudConnectionState.Connected;

    public event Action<CloudConnectionState>? StateChanged;
    public event Action<byte[]>? PayloadReceived;

    public CloudTransport(
        CloudRelayEndpoint endpoint,
        string pairId,
        BleX25519KeyPair localStatic,
        byte[] expectedRemoteStaticPublicKey,
        int filesLocalPort = ProtocolConstants.FileServerPort,
        int mirrorLocalPort = ProtocolConstants.MirrorStreamPort,
        int microphoneLocalPort = ProtocolConstants.MicrophoneStreamPort,
        X509Certificate2[]? fixtureTrustAnchors = null,
        string? logDirectory = null)
    {
        Endpoint = endpoint;
        _pairId = pairId;
        _localStatic = localStatic;
        _expectedRemoteStatic = (byte[])expectedRemoteStaticPublicKey.Clone();
        _fixtureTrustAnchors = fixtureTrustAnchors;
        _logPath = Path.Combine(logDirectory ?? WindowsAppPaths.DefaultDataDirectory, "cloud.log");

        _dataForwarders =
        [
            new CloudPortForwarder(endpoint, pairId, localStatic, _expectedRemoteStatic, filesLocalPort, "files", fixtureTrustAnchors, Log),
            new CloudPortForwarder(endpoint, pairId, localStatic, _expectedRemoteStatic, mirrorLocalPort, "mirror", fixtureTrustAnchors, Log),
            new CloudPortForwarder(endpoint, pairId, localStatic, _expectedRemoteStatic, microphoneLocalPort, "microphone", fixtureTrustAnchors, Log)
        ];
    }

    public void Start()
    {
        CancellationToken ct;
        lock (_stateLock)
        {
            if (_disposed || _running) return;
            _running = true;
            _runCts = new CancellationTokenSource();
            ct = _runCts.Token;
        }

        foreach (var f in _dataForwarders) f.Enable();
        SetState(CloudConnectionState.Connecting);
        _ = Task.Run(() => PumpAsync(ct), ct);
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        CloudByteStream? stream;
        lock (_stateLock)
        {
            if (!_running) return;
            _running = false;
            cts = _runCts;
            _runCts = null;
            stream = _activeStream;
            _activeStream = null;
            _activeSession = null;
        }

        cts?.Cancel();
        stream?.Dispose();
        foreach (var f in _dataForwarders) f.Stop();
        SetState(CloudConnectionState.Stopped);
        cts?.Dispose();
        Log("Cloud transport stopped");
    }

    public async Task SendAsync(byte[] payload, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            SecureStreamSession? session;
            CloudByteStream? stream;
            lock (_stateLock)
            {
                session = _activeSession;
                stream = _activeStream;
            }
            if (session is null || stream is null)
                throw new InvalidOperationException("Cloud relay is disconnected.");

            try
            {
                session.WriteFrame(payload);
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public void OpenDataTunnel(string service, string requestId)
    {
        if (string.IsNullOrEmpty(requestId)) return;
        foreach (var f in _dataForwarders)
        {
            if (f.Service == service)
            {
                f.Request(requestId);
                return;
            }
        }
    }

    public void RequestReconnect()
    {
        try { _wakeSignal.Release(); } catch (SemaphoreFullException) { }
    }

    private async Task PumpAsync(CancellationToken ct)
    {
        var backoff = InitialBackoff;
        while (!ct.IsCancellationRequested)
        {
            bool waitingForPeer = false;
            DateTimeOffset? registeredAt = null;
            bool wasConnected = false;
            CloudByteStream? stream = null;

            try
            {
                SetState(CloudConnectionState.Connecting);
                stream = await CloudRelayTlsPolicy.ConnectRelayAsync(
                        Endpoint, RelayHandshakeTimeout, _fixtureTrustAnchors, ct)
                    .ConfigureAwait(false);

                lock (_stateLock)
                {
                    if (!_running || ct.IsCancellationRequested)
                    {
                        stream.Dispose();
                        return;
                    }
                    _activeStream = stream;
                }

                stream.SetReadTimeout(RelayHandshakeTimeout);
                CloudRelayProtocol.Register(
                    stream,
                    epoch => CloudRendezvous.Credential(
                        _pairId, _localStatic, _expectedRemoteStatic, epoch: epoch),
                    onRegistered: () =>
                    {
                        waitingForPeer = true;
                        registeredAt = DateTimeOffset.UtcNow;
                        Log("Cloud registration sent; waiting for peer");
                        stream.SetReadTimeout(RelayPeerWaitTimeout);
                    });

                waitingForPeer = false;
                stream.SetReadTimeout(RelayHandshakeTimeout);
                var session = SecureStreamSession.Handshake(
                    stream,
                    _localStatic,
                    isInitiator: true,
                    domainSeparator: SessionDomain.CloudV2,
                    expectedRemoteStaticPublicKey: _expectedRemoteStatic);
                stream.SetReadTimeout(null);

                lock (_stateLock)
                {
                    if (!_running || !ReferenceEquals(_activeStream, stream))
                    {
                        stream.Dispose();
                        return;
                    }
                    _activeSession = session;
                }

                wasConnected = true;
                backoff = InitialBackoff;
                Log($"Cloud control channel connected to {Endpoint.Host}:{Endpoint.Port}");
                SetState(CloudConnectionState.Connected);

                while (!ct.IsCancellationRequested)
                {
                    var payload = session.ReadFrame();
                    if (payload is null) break;
                    PayloadReceived?.Invoke(payload);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    Log($"Cloud relay unavailable: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                CloudByteStream? toClose;
                lock (_stateLock)
                {
                    toClose = _activeStream;
                    if (stream is not null && ReferenceEquals(_activeStream, stream))
                    {
                        _activeStream = null;
                        _activeSession = null;
                    }
                }
                toClose?.Dispose();
                stream?.Dispose();
            }

            if (ct.IsCancellationRequested || !_running) break;
            SetState(CloudConnectionState.Connecting);

            bool peerWasAbsent = waitingForPeer && registeredAt.HasValue &&
                                 (DateTimeOffset.UtcNow - registeredAt.Value) >= TimeSpan.FromSeconds(25);
            TimeSpan delay;
            if (peerWasAbsent || wasConnected)
            {
                backoff = InitialBackoff;
                delay = TimeSpan.FromSeconds(1);
            }
            else
            {
                delay = backoff;
                backoff = TimeSpan.FromTicks(Math.Min(MaxBackoff.Ticks, backoff.Ticks * 2));
            }

            try
            {
                bool woken = await _wakeSignal.WaitAsync(delay, ct).ConfigureAwait(false);
                if (woken) backoff = InitialBackoff;
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void SetState(CloudConnectionState next)
    {
        bool changed;
        lock (_stateLock)
        {
            changed = _state != next;
            _state = next;
        }
        if (changed) StateChanged?.Invoke(next);
    }

    private void Log(string message)
    {
        try
        {
            lock (_logLock)
            {
                if (File.Exists(_logPath) && new FileInfo(_logPath).Length > MaxLogBytes)
                    File.WriteAllText(_logPath, string.Empty);
                File.AppendAllText(_logPath, $"{DateTimeOffset.UtcNow:O} {message}{Environment.NewLine}");
            }
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _writeLock.Dispose();
        _wakeSignal.Dispose();
    }
}

public sealed class CloudPortForwarder
{
    private const int MaxPendingRequests = 8;
    private const int MaxRememberedRequests = 64;
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);

    public string Service { get; }
    private readonly CloudRelayEndpoint _endpoint;
    private readonly string _pairId;
    private readonly BleX25519KeyPair _localStatic;
    private readonly byte[] _remoteStatic;
    private readonly int _localPort;
    private readonly X509Certificate2[]? _fixtureTrustAnchors;
    private readonly Action<string> _log;

    private readonly object _lock = new();
    private readonly Queue<string> _pending = new();
    private readonly Queue<string> _recentOrder = new();
    private readonly HashSet<string> _recentSet = new(StringComparer.Ordinal);
    private bool _running;
    private bool _workerActive;
    private CloudByteStream? _relayStream;
    private CloudByteStream? _localStream;

    public CloudPortForwarder(
        CloudRelayEndpoint endpoint,
        string pairId,
        BleX25519KeyPair localStatic,
        byte[] remoteStaticPublicKey,
        int localPort,
        string service,
        X509Certificate2[]? fixtureTrustAnchors = null,
        Action<string>? log = null)
    {
        _endpoint = endpoint;
        _pairId = pairId;
        _localStatic = localStatic;
        _remoteStatic = remoteStaticPublicKey;
        _localPort = localPort;
        Service = service;
        _fixtureTrustAnchors = fixtureTrustAnchors;
        _log = log ?? (_ => { });
    }

    public void Enable()
    {
        lock (_lock) _running = true;
    }

    public void Request(string requestId)
    {
        lock (_lock)
        {
            if (!_running || _recentSet.Contains(requestId) || _pending.Count >= MaxPendingRequests)
                return;
            _recentOrder.Enqueue(requestId);
            _recentSet.Add(requestId);
            while (_recentOrder.Count > MaxRememberedRequests)
                _recentSet.Remove(_recentOrder.Dequeue());
            _pending.Enqueue(requestId);
            if (_workerActive) return;
            _workerActive = true;
        }
        _ = Task.Run(PumpRequestsAsync);
    }

    public void Stop()
    {
        CloudByteStream? relay, local;
        lock (_lock)
        {
            _running = false;
            _pending.Clear();
            relay = _relayStream; _relayStream = null;
            local = _localStream; _localStream = null;
        }
        relay?.Dispose();
        local?.Dispose();
    }

    private async Task PumpRequestsAsync()
    {
        while (true)
        {
            string requestId;
            lock (_lock)
            {
                if (!_running || _pending.Count == 0)
                {
                    _workerActive = false;
                    return;
                }
                requestId = _pending.Dequeue();
            }

            CloudByteStream? relay = null;
            CloudByteStream? local = null;
            try
            {
                relay = await CloudRelayTlsPolicy.ConnectRelayAsync(
                        _endpoint, HandshakeTimeout, _fixtureTrustAnchors)
                    .ConfigureAwait(false);
                lock (_lock)
                {
                    if (!_running) { relay.Dispose(); return; }
                    _relayStream = relay;
                }

                relay.SetReadTimeout(HandshakeTimeout);
                CloudRelayProtocol.Register(relay, epoch => CloudRendezvous.Credential(
                    _pairId, _localStatic, _remoteStatic, Service, epoch, requestId));
                relay.SetReadTimeout(null);

                local = await CloudRelayTlsPolicy.ConnectLoopbackAsync(_localPort).ConfigureAwait(false);
                lock (_lock)
                {
                    if (!_running || !ReferenceEquals(_relayStream, relay))
                    {
                        local.Dispose();
                        relay.Dispose();
                        return;
                    }
                    _localStream = local;
                }

                _log($"Cloud {Service} tunnel connected (requestId={requestId})");
                BridgeBidirectional(relay, local);
            }
            catch (Exception ex)
            {
                lock (_lock)
                {
                    if (_running) _log($"Cloud {Service} tunnel unavailable: {ex.GetType().Name}: {ex.Message}");
                }
            }
            finally
            {
                lock (_lock)
                {
                    if (ReferenceEquals(_relayStream, relay)) _relayStream = null;
                    if (ReferenceEquals(_localStream, local)) _localStream = null;
                }
                relay?.Dispose();
                local?.Dispose();
            }
        }
    }

    private static void BridgeBidirectional(CloudByteStream first, CloudByteStream second)
    {
        var t1 = Task.Run(() => Pump(first, second));
        var t2 = Task.Run(() => Pump(second, first));
        Task.WaitAny(t1, t2);
        first.Dispose();
        second.Dispose();
        try { Task.WaitAll([t1, t2], TimeSpan.FromSeconds(2)); } catch { }
    }

    private static void Pump(CloudByteStream source, CloudByteStream destination)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (true)
            {
                int read = source.ReadSome(buffer);
                if (read <= 0) break;
                destination.Write(buffer.AsSpan(0, read));
            }
        }
        catch { }
    }
}
