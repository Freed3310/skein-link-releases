using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using SkeinLink.Core.Protocol;
using SkeinLink.Core.Settings;
using SkeinLink.Platform.Windows;

namespace SkeinLink.Transports;

public enum MicState { Idle, Waiting, Streaming, Stopped, RouteLost, InvalidFormat, TimedOut, Disconnected, CableUnavailable, Permission, Background, Failed }
public sealed record MicStatus(MicState State, long Frames = 0, long Bytes = 0, int Peak = 0)
{
    public bool Active => State is MicState.Waiting or MicState.Streaming;
}

public sealed partial class SkeinLinkHost
{
    private readonly object _micGate = new();
    private CancellationTokenSource? _micLifetime;
    private int _micPort;
    private TcpListener? _micListener;
    private volatile MicStatus _mic = new(MicState.Idle);
    public MicStatus Microphone => _mic;
    public bool CanCheckMicrophone => !_disposed && IsPaired && LanConnected && ActiveTransportId == TransportPriorityDefaults.Lan;

    private long _micVersion;
    private bool _acceptAndroid;

    private void UpdateMicrophoneRoute(bool available)
    {
        lock (_micGate)
        {
            _acceptAndroid = available;
            if (!available) EndMicrophone(MicState.RouteLost);
            else if (_micLifetime == null) StartMicrophoneCheck(ProtocolConstants.MicrophoneStreamPort, true);
        }
    }

    public void ClearMicrophonePermissionPrompt()
    {
        lock (_micGate)
            if (_mic.State == MicState.Permission) _mic = new(MicState.Idle);
    }

    public async Task StartMicrophoneAsync()
    {
        CancellationTokenSource owner;
        Message.SyncSettings request;
        lock (_micGate)
        {
            if (_mic.Active || !CanCheckMicrophone || _router == null) return;
            if (_micLifetime == null && StartMicrophoneCheck(ProtocolConstants.MicrophoneStreamPort, true) == 0) return;
            owner = _micLifetime!;
            _mic = new(MicState.Waiting);
            _micVersion = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Math.Max(_micVersion, Settings.SyncSettingsUpdatedAt) + 1);
            request = BuildSyncSettingsMessage() with { UpdatedAt = _micVersion, AndroidMicrophoneEnabled = true };
        }
        try
        {
            var token = owner.Token;
            await _router.SendOnAsync(TransportPriorityDefaults.Lan, request, token).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
            lock (_micGate)
                if (owner == _micLifetime && _mic.State == MicState.Waiting) _mic = new(MicState.Background);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException)
        {
            EndMicrophone(MicState.Failed, owner);
        }
    }

    private void OnMicrophoneError(Message.SyncSettings settings)
    {
        lock (_micGate)
        {
            if (_mic.State != MicState.Waiting || settings.UpdatedAt < _micVersion) return;
            if (settings.AndroidMicrophoneError is "permission_required") _mic = new(MicState.Permission);
            if (settings.AndroidMicrophoneError is "background_start_not_allowed") _mic = new(MicState.Background);
        }
    }

    public int StartMicrophoneCheck(int port, bool useCable = false)
    {
        lock (_micGate)
        {
            if (_micListener != null) return _micPort;
            if (!CanCheckMicrophone)
            {
                _mic = new(MicState.RouteLost);
                return 0;
            }
            var listener = new TcpListener(port == 0 ? IPAddress.Loopback : IPAddress.Any, port);
            try { listener.Start(1); }
            catch (SocketException)
            {
                listener.Stop();
                _mic = new(MicState.Failed);
                return 0;
            }
            _micPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            _micListener = listener;
            if (!useCable) _mic = new(MicState.Waiting);
            var lifetime = _micLifetime = new CancellationTokenSource();
            var pinned = _enrollmentStore!.PinnedFingerprint!;
            _ = Task.Run(() => ReceiveMicrophoneAsync(listener, lifetime, pinned, useCable));
            return _micPort;
        }
    }

    public void StopMicrophoneCheck() => EndMicrophone(MicState.Stopped);

    private void EndMicrophone(MicState state, CancellationTokenSource? owner = null)
    {
        lock (_micGate)
        {
            if (_micLifetime == null || (owner != null && owner != _micLifetime)) return;
            var lifetime = _micLifetime;
            _micLifetime = null;
            _micListener!.Stop();
            _micListener = null;
            if (_mic.Active || state == MicState.CableUnavailable || !_acceptAndroid)
                _mic = _mic with { State = state, Peak = 0 };
            lifetime.Cancel();
            if (_acceptAndroid && CanCheckMicrophone)
                StartMicrophoneCheck(ProtocolConstants.MicrophoneStreamPort, true);
        }
    }

    private async Task ReceiveMicrophoneAsync(TcpListener listener, CancellationTokenSource lifetime, byte[] pinned, bool useCable)
    {
        MicrophoneCable? cable = null;
        var result = MicState.Disconnected;
        try
        {
            lifetime.Token.ThrowIfCancellationRequested();
            using var opening = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            if (!useCable) opening.CancelAfter(TimeSpan.FromSeconds(10));
            using var client = await listener.AcceptTcpClientAsync(opening.Token).ConfigureAwait(false);
            listener.Stop();
            using var tls = new SslStream(client.GetStream(), false);
            opening.CancelAfter(5000);
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificateContext = _tlsIdentity!.ServerCertificateContext,
                ClientCertificateRequired = true,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                    cert != null && Fingerprint.Sha256(cert.GetRawCertData()).AsSpan().SequenceEqual(pinned)
                    && _enrollmentStore!.AllowsFeature(pinned)
            }, opening.Token).ConfigureAwait(false);
            if (useCable && (cable = MicrophoneCable.Open()) == null)
            {
                result = MicState.CableUnavailable;
                return;
            }
            lock (_micGate)
                if (_micLifetime == lifetime) _mic = new(MicState.Waiting);
            await MicrophonePcm.ReadAsync(tls, frame =>
            {
                if (!CanCheckMicrophone || !_enrollmentStore!.AllowsFeature(pinned))
                {
                    EndMicrophone(MicState.RouteLost, lifetime);
                    return;
                }
                int peak = MicrophonePcm.Peak(frame.Span);
                lock (_micGate)
                {
                    if (_micLifetime != lifetime) return;
                    if (cable != null && !cable.Write(frame))
                    {
                        EndMicrophone(MicState.CableUnavailable, lifetime);
                        return;
                    }
                    _mic = new(MicState.Streaming, _mic.Frames + 1, _mic.Bytes + frame.Length, peak);
                }
            }, lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { result = MicState.TimedOut; }
        catch (InvalidDataException) { result = MicState.InvalidFormat; }
        catch (IOException) { result = MicState.Disconnected; }
        catch (Exception ex) when (ex is SocketException or AuthenticationException or ObjectDisposedException)
        {
            result = MicState.Failed;
        }
        finally
        {
            EndMicrophone(result, lifetime);
            lifetime.Dispose();
            cable?.Dispose();
        }
    }
}
