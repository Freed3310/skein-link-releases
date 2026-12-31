using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;
using SkeinLink.Core.Mirror;
using SkeinLink.Core.Protocol;

namespace SkeinLink.Transports;

public sealed partial class SkeinLinkHost
{
    public string ScreenshotFolder => Settings.ScreenshotFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures", "Skein Link");
    private readonly object _mirrorGate = new();
    private TcpListener? _mirrorListener;
    private CancellationTokenSource? _mirrorLifetime;
    private TcpClient? _publisher, _viewer;
    private Channel<MirrorFrame>? _output;
    private bool _requiresKey;
    private MirrorHeader? _broadcast;
    private long _broadcastStart;
    public MirrorQuality? BroadcastQuality { get; private set; }
    public int MirrorPort => (_mirrorListener?.LocalEndpoint as IPEndPoint)?.Port ?? 0;
    public event Action<Message>? MirrorCommand;
    public event Func<MirrorHeader, Stream, CancellationToken, Task>? AndroidStream;
    public event Action? MirrorDisconnected;
    public event Action? KeyframeRequested;
    public event Action<string>? MirrorFault;

    public Task SendMirrorAsync(Message message) => SendBulkControlBestEffortAsync(message);

    private void StartMirrorListener(int port)
    {
        _mirrorLifetime = new CancellationTokenSource();
        _mirrorListener = new TcpListener(IPAddress.Any, port);
        _mirrorListener.Start();
        _ = ListenForMirrorAsync(_mirrorListener, _mirrorLifetime.Token);
    }

    private async Task ListenForMirrorAsync(TcpListener listener, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var socket = await listener.AcceptTcpClientAsync(stop).ConfigureAwait(false);
                _ = HandleMirrorAsync(socket, stop);
            }
        }
        catch (Exception ex) when (stop.IsCancellationRequested || ex is SocketException)
        {
            if (!stop.IsCancellationRequested) MirrorFault?.Invoke(ex.GetType().Name);
        }
    }

    private async Task HandleMirrorAsync(TcpClient socket, CancellationToken stop)
    {
        using var client = socket;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop);
        using var tls = new SslStream(socket.GetStream(), false);
        bool active = false;
        try
        {
            client.NoDelay = true;
            try
            {
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 2);
                client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 1);
                client.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 2);
            }
            catch (SocketException) { }
            lifetime.CancelAfter(TimeSpan.FromSeconds(12));
            byte[]? peer = null;
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificateContext = _tlsIdentity!.ServerCertificateContext,
                ClientCertificateRequired = true,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                {
                    if (cert == null) return false;
                    peer = Fingerprint.Sha256(cert.GetRawCertData());
                    return _enrollmentStore!.AllowsFeature(peer);
                }
            }, lifetime.Token).ConfigureAwait(false);
            byte[] hello = new byte[20];
            await tls.ReadExactlyAsync(hello, lifetime.Token).ConfigureAwait(false);
            var header = MirrorHeader.Parse(hello);
            lifetime.CancelAfter(Timeout.Infinite);
            Channel<MirrorFrame>? queue = null;
            MirrorHeader? source;
            lock (_mirrorGate)
            {
                if (peer == null || !_enrollmentStore!.AllowsFeature(peer) || stop.IsCancellationRequested) return;
                source = _broadcast;
                if (header.Viewer)
                {
                    if (source == null) return;
                    DetachViewer();
                    _viewer = socket;
                    _requiresKey = true;
                    queue = _output = Channel.CreateBounded<MirrorFrame>(3);
                }
                else
                {
                    if (source != null) return;
                    _publisher?.Dispose();
                    _publisher = socket;
                }
                active = true;
            }
            if (queue == null)
            {
                if (AndroidStream is { } run) await run(header, tls, lifetime.Token).ConfigureAwait(false);
                return;
            }
            await tls.WriteAsync(source!.Value.Encode(), lifetime.Token).ConfigureAwait(false);
            KeyframeRequested?.Invoke();
            using var viewerWatch = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            var eofWatcher = Task.Run(async () =>
            {
                byte[] probe = new byte[1];
                try
                {
                    _ = await tls.ReadAsync(probe, viewerWatch.Token).ConfigureAwait(false);
                }
                catch { }
                finally
                {
                    try { lifetime.Cancel(); } catch (ObjectDisposedException) { }
                }
            }, CancellationToken.None);
            try
            {
                await foreach (var frame in queue.Reader.ReadAllAsync(lifetime.Token).ConfigureAwait(false))
                {
                    long start = Environment.TickCount64;
                    BroadcastQuality?.Sent(frame.Pts, start);
                    await frame.WriteAsync(tls, lifetime.Token).ConfigureAwait(false);
                    if (Environment.TickCount64 - start > 250) BroadcastQuality?.Reduce(Environment.TickCount64);
                }
            }
            finally
            {
                viewerWatch.Cancel();
                try { await eofWatcher.ConfigureAwait(false); } catch { }
            }
        }
        catch (Exception ex)
        {
            if (active && ex is not (IOException or ObjectDisposedException or OperationCanceledException))
                MirrorFault?.Invoke(ex.GetType().Name + " " + ex.HResult.ToString("X"));
        }
        finally
        {
            lock (_mirrorGate)
            {
                if (_publisher == socket) _publisher = null;
                if (_viewer == socket) DetachViewer();
            }
        }
    }

    public void StartBroadcast(MirrorHeader header, MirrorQuality quality)
    {
        lock (_mirrorGate)
        {
            if (_publisher != null || !HasBulkConnection) throw new InvalidOperationException("Mirror unavailable");
            _broadcast = header;
            _broadcastStart = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            BroadcastQuality = quality;
        }
        AnnounceBroadcast();
    }

    private void AnnounceBroadcast()
    {
        lock (_mirrorGate)
            if (_broadcast != null) _ = SendMirrorAsync(new Message.MirrorState("mac_to_android", "streaming", _broadcastStart, Environment.MachineName));
    }

    public void PublishFrame(MirrorFrame frame)
    {
        lock (_mirrorGate)
        {
            if (_output == null) return;
            if (_requiresKey && (frame.Flags & 1) == 0) return;
            _requiresKey = false;
            if (_output.Writer.TryWrite(frame)) return;
            while (_output.Reader.TryRead(out _)) { }
            _requiresKey = true;
            BroadcastQuality?.Reduce(Environment.TickCount64);
            KeyframeRequested?.Invoke();
        }
    }

    private void DetachViewer()
    {
        _output?.Writer.TryComplete();
        _output = null;
        _viewer?.Dispose();
        _viewer = null;
    }

    public void EndBroadcast()
    {
        lock (_mirrorGate)
        {
            _broadcast = null;
            BroadcastQuality = null;
            DetachViewer();
        }
    }

    public void StopAndroidMirror()
    {
        lock (_mirrorGate)
        {
            _publisher?.Dispose();
            _publisher = null;
        }
    }

    private void DisconnectMirror()
    {
        StopAndroidMirror();
        EndBroadcast();
        MirrorDisconnected?.Invoke();
    }

    private void StopMirrorListener()
    {
        _mirrorLifetime?.Cancel();
        _mirrorListener?.Stop();
        _mirrorListener = null;
        DisconnectMirror();
        _mirrorLifetime?.Dispose();
        _mirrorLifetime = null;
    }
}
