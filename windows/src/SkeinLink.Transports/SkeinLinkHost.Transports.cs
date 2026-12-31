using SkeinLink.Core.Cloud;
using SkeinLink.Core.Crypto;
using SkeinLink.Core.Framing;
using SkeinLink.Core.Protocol;
using SkeinLink.Core.Settings;
using SkeinLink.Platform.Windows;
using SkeinLink.Transports.Ble;
using SkeinLink.Transports.Cloud;
using SkeinLink.Transports.Usb;

namespace SkeinLink.Transports;

public sealed partial class SkeinLinkHost
{
    private static readonly TimeSpan BleHeartbeatInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan BleStartupCatalogFallbackDelay = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan BlePeerSilenceTimeout = TimeSpan.FromSeconds(60);

    private TransportRouter? _router;
    private WindowsUsbTransport? _usb;
    public bool UsbConnected => _usb?.IsConnected == true;
    public bool UsbNeedsDriver => _usb?.NeedsDriver == true;
    public string? UsbPendingSetupSerial => _usb?.PendingSetupSerial;
    private IBleLink? _bleTransport;
    private ICloudLink? _cloudTransport;
    private BleStartupSyncGate _bleStartupSyncGate;
    private CancellationTokenSource? _bleHeartbeatCts;
    private CancellationTokenSource? _bleCatalogFallbackCts;
    private bool _enableSecondaryTransports = true;
    private bool _lastBulkConnected;
    private string? _lastBulkTransportId;

    public string? ActiveTransportId { get; private set; }
    public string ActiveTransportDisplayName =>
        ActiveTransportId is null ? string.Empty : TransportPriorityDefaults.DisplayName(ActiveTransportId);
    public bool HasBulkConnection => _router?.HasBulkConnection ?? (_lanServer?.IsConnected ?? false);
    public void SetBleRssiRequested(bool requested) => _bleTransport?.SetRssiRequested(requested);
    public ProximityStatus BleProximity => _bleTransport?.Proximity ?? default;
    public CalibrationStatus BleProximityCalibration => _bleTransport?.ProximityCalibration ?? default;
    public void StartBleProximityCalibration() => _bleTransport?.StartProximityCalibration();
    public void CancelBleProximityCalibration() => _bleTransport?.CancelProximityCalibration();
    public ProximityOptions ProximitySettings => new(Settings.BleLeaveDistance, Settings.BleReturnDistance,
        Settings.BleLockDelay, Settings.BleAutoLock, Settings.BleNearBaselineDbm, Settings.BleAutoUnlock);

    public void SetProximitySettings(ProximityOptions options)
    {
        Settings.BleLeaveDistance = Math.Clamp(options.Leave, 0, 3);
        Settings.BleReturnDistance = Math.Clamp(options.Return, 0, Settings.BleLeaveDistance);
        Settings.BleLockDelay = options.Seconds;
        Settings.BleAutoLock = options.Enabled && IsPaired;
        Settings.BleNearBaselineDbm = options.NearBaselineDbm is { } b ? Math.Clamp(b, -75, -25) : null;
        _unlockMonitor?.Reset();
        _bleTransport?.ConfigureProximity(ProximitySettings);
        _settingsStore.Save(Settings);
    }

    public int? BleRssiDbm => _bleTransport?.RssiDbm;
    public BleConnectionState BleState => _bleTransport?.State ?? BleConnectionState.Stopped;
    public CloudConnectionState CloudState => _cloudTransport?.State ?? CloudConnectionState.Stopped;
    public bool? BluetoothRadioAvailable => _bleTransport?.BluetoothRadioAvailable;
    public bool? BluetoothRadioOn => _bleTransport?.BluetoothRadioOn;
    public bool IsConnectingSecondary =>
        !IsConnected &&
        (BleState is BleConnectionState.Connecting or BleConnectionState.Handshaking or BleConnectionState.Scanning or BleConnectionState.Disconnecting ||
         CloudState == CloudConnectionState.Connecting);

    public string ActiveTransportDetailedName => ActiveTransportId switch
    {
        TransportPriorityDefaults.Lan => "INTERNET (LAN)",
        TransportPriorityDefaults.Cloud => "INTERNET (Relay)",
        TransportPriorityDefaults.Usb => "USB",
        TransportPriorityDefaults.Ble => "BLE",
        _ => string.Empty
    };

    private void InitializeRouter()
    {
        _router = new TransportRouter(
            isLanConnected: () => _lanServer?.IsConnected ?? false,
            isUsbConnected: () => _usb?.IsConnected == true,
            isBleConnected: () => _bleTransport?.IsConnected ?? false,
            isCloudConnected: () => _cloudTransport?.IsConnected ?? false,
            sendLanAsync: (msg, ct) => _lanServer is null
                ? throw new InvalidOperationException("LAN server is stopped.")
                : _lanServer.SendToActiveAsync(msg, ct),
            sendUsbAsync: (msg, ct) => _usb?.SendAsync(MessageCodec.Encode(msg), ct)
                ?? throw new InvalidOperationException("USB transport is not available."),
            sendBleAsync: (msg, ct) =>
            {
                if (_bleTransport is null || !_bleTransport.IsConnected)
                    throw new InvalidOperationException("BLE peer is not connected.");
                return _bleTransport.SendAsync(MessageCodec.Encode(msg), ct);
            },
            sendCloudAsync: (msg, ct) =>
            {
                if (_cloudTransport is null || !_cloudTransport.IsConnected)
                    throw new InvalidOperationException("Cloud relay is disconnected.");
                return _cloudTransport.SendAsync(MessageCodec.Encode(msg), ct);
            },
            disconnectStaleLan: reason => _lanServer?.DisconnectActive(reason),
            requestBleReconnect: reason => _bleTransport?.RequestReconnect(reason));
        _router.UpdatePolicy(Settings.TransportPriority, Settings.CloudFallbackEnabled);
    }

    private void StartSecondaryTransportsIfEligible()
    {
        if (!_enableSecondaryTransports || !IsListening || !IsPaired) return;
        if (_usb is null && _bleIdentity != null && _enrollmentStore?.AndroidBleStaticKey is { Length: 32 } key)
        {
            var usb = new WindowsUsbTransport(new BleX25519KeyPair(_bleIdentity.PrivateKeyRaw), key,
                FileServerPort, MirrorPort, RefreshActiveTransport,
                () => _router?.ActiveTransportId != TransportPriorityDefaults.Usb,
                frame => _ = HandleRawFrameAsync(frame, TransportPriorityDefaults.Usb));
            if (Interlocked.CompareExchange(ref _usb, usb, null) is null) usb.Start();
            else usb.Dispose();
        }
        StartBleIfEligible();
        StartCloudIfEligible();
    }

    private void StartBleIfEligible()
    {
        if (!_enableSecondaryTransports || !IsPaired || _bleIdentity is null || _enrollmentStore?.AndroidBleStaticKey is null)
            return;

        if (_bleTransport is null)
        {
            var localKey = new BleX25519KeyPair(_bleIdentity.PrivateKeyRaw);
            var ble = new WindowsBleTransport(
                localKey,
                getExpectedRemoteStaticKey: () => _enrollmentStore?.AndroidBleStaticKey,
                getDiscoveryServiceUuid: () =>
                {
                    var prepared = _enrollmentStore?.Prepared;
                    return prepared is not null
                        ? BleGattProfile.DiscoveryUuid(prepared.Nonce)
                        : ProtocolConstants.BleServiceUuid;
                },
                logDirectory: _dataDirectory);

            ble.StateChanged += state =>
            {
                if (state != BleConnectionState.Connected)
                {
                    CancelBleStartupSync();
                    _router?.ClearActivity(TransportPriorityDefaults.Ble);
                }
                RefreshActiveTransport();
            };
            ble.ActivityObserved += () => _router?.RecordActivity(TransportPriorityDefaults.Ble, DateTimeOffset.UtcNow);
            ble.PayloadReceived += payload =>
            {
                _router?.RecordActivity(TransportPriorityDefaults.Ble, DateTimeOffset.UtcNow);
                _ = HandleRawFrameAsync(payload, TransportPriorityDefaults.Ble);
            };
            ble.Ready += () =>
            {
                _router?.RecordActivity(TransportPriorityDefaults.Ble, DateTimeOffset.UtcNow);
                BeginBleStartupSync();
            };
            ble.ErrorOccurred += message =>
            {
                bool expected = message.Contains("Android did not expose the SkeinLink BLE service", StringComparison.Ordinal) ||
                                message.Contains("Android BLE service changed; reconnecting", StringComparison.Ordinal);
                if (expected)
                {
                    if (LastError == message) LastError = null;
                    return;
                }
                LastError = message;
            };
            _bleTransport = ble;
            ble.RequestLock = () =>
            {
                if (!ReferenceEquals(_bleTransport, ble) || !Settings.BleAutoLock || !IsPaired) return false;
                bool sent = SkeinLink.Platform.Windows.Control.Win32InputNative.LockWorkStation();
                if (sent) _unlockMonitor?.OnAutomaticLock();
                return sent;
            };
            StartUnlockMonitor(ble);
            ble.ConfigureProximity(ProximitySettings);
        }

        _bleTransport.Start();
        StartBleHeartbeatIfNeeded();
    }

    private void StartCloudIfEligible()
    {
        if (!_enableSecondaryTransports || !IsPaired || !Settings.CloudFallbackEnabled || _cloudTransport is not null)
            return;
        if (_bleIdentity is null || _enrollmentStore?.AndroidBleStaticKey is not { Length: 32 } remoteStatic)
            return;
        var endpoint = CloudRelayConfiguration.TryParseEndpoint(Settings.RelayAddress);
        if (endpoint is null) return;

        var localKey = new BleX25519KeyPair(_bleIdentity.PrivateKeyRaw);
        int filesPort = FileServerPort > 0 ? FileServerPort : ProtocolConstants.FileServerPort;
        var cloud = new CloudTransport(
            endpoint,
            DeviceId,
            localKey,
            remoteStatic,
            filesLocalPort: filesPort,
            mirrorLocalPort: ProtocolConstants.MirrorStreamPort,
            microphoneLocalPort: ProtocolConstants.MicrophoneStreamPort,
            logDirectory: _dataDirectory);

        cloud.StateChanged += _ => RefreshActiveTransport();
        cloud.PayloadReceived += payload => _ = HandleRawFrameAsync(payload, TransportPriorityDefaults.Cloud);
        _cloudTransport = cloud;
        cloud.Start();
    }

    private void RestartCloudTransport()
    {
        StopCloudTransport();
        StartCloudIfEligible();
        RefreshActiveTransport();
    }

    private void StopCloudTransport()
    {
        var cloud = _cloudTransport;
        _cloudTransport = null;
        cloud?.Dispose();
    }

    private void StopSecondaryTransports()
    {
        Interlocked.Exchange(ref _usb, null)?.Dispose();
        StopBleHeartbeat();
        CancelBleStartupSync();
        Interlocked.Exchange(ref _unlockMonitor, null)?.Dispose();
        var ble = _bleTransport;
        _bleTransport = null;
        ble?.Dispose();
        StopCloudTransport();
    }

    private void RefreshActiveTransport()
    {
        if (_router is null) return;
        _router.UpdatePolicy(Settings.TransportPriority, Settings.CloudFallbackEnabled);

        var (previousActive, active, activeChanged, _) = _router.Refresh(DateTimeOffset.UtcNow);
        bool hasBulk = _router.HasBulkConnection;
        string? bulkTransport = _router.PreferredBulkTransportId;
        bool bulkChanged = hasBulk != _lastBulkConnected;
        bool bulkTransportSwitched = hasBulk && !string.Equals(bulkTransport, _lastBulkTransportId, StringComparison.Ordinal);
        _lastBulkConnected = hasBulk;
        _lastBulkTransportId = hasBulk ? bulkTransport : null;

        ActiveTransportId = active;
        if (LanPort == ProtocolConstants.LanPort) UpdateMicrophoneRoute(CanCheckMicrophone);
        else if (!CanCheckMicrophone) EndMicrophone(MicState.RouteLost);
        ConnectionState = active is not null ? HostConnectionState.Connected : HostConnectionState.Disconnected;
        if (active is null) _hotspot.Status(false);

        _enrollmentStore?.SetFeatureConnectionAvailable(hasBulk);

        if (bulkChanged || bulkTransportSwitched)
        {
            if (hasBulk)
            {
                _activeLinkToken = Guid.NewGuid().ToString("N");
                if (bulkChanged)
                {
                    AnnounceBroadcast();
                    FileBrowser.DataConnectionChanged(true);
                    MediaImport.Refresh();
                    _fileServer?.ReplayPendingSyncPackages();
                    RestartSyncSchedulerIfNeeded();
                    _ = Task.Run(FlushPendingOutgoingOffersAsync);
                }
            }
            else
            {
                CancelPreviewTimeout();
                DisconnectMirror();
                _fileServer?.InterruptActiveTransfers();
                FileTransfers.MarkOutgoingWaiting();
                FileBrowser.DataConnectionChanged(false);
                MediaImport.Refresh();
                StopSyncScheduler();
            }
        }

        RefreshExplorer();
        if (PersonalData.CallConnectionChanged(active is not null)) CallStateChanged?.Invoke();
        OnControlConnectionChanged(active is not null);

        if (active is not null && previousActive is null)
        {
            if (AwaitingPairingActivation || !IsPaired)
            {
                AwaitingPairingActivation = false;
                _pairingSucceeded = true;
                StopQrRefreshTimer();
                CurrentPairingPayload = null;
                PairingQrCborBytes = null;
                SasCode = null;
            }
        }

        if (active is null && previousActive is not null)
        {
            ResetPeerTransientState();
        }

        if (hasBulk && activeChanged && previousActive == TransportPriorityDefaults.Lan)
        {
            AnnounceBroadcast();
        }

        if (activeChanged && active is TransportPriorityDefaults.Cloud or TransportPriorityDefaults.Usb)
        {
            _ = Task.Run(async () =>
            {
                await SendCurrentClipboardSnapshotIfAllowedAsync().ConfigureAwait(false);
                await SendLightBestEffortAsync(BuildSyncSettingsMessage()).ConfigureAwait(false);
            });
        }

        NotifyStateChanged();
    }

    private void BeginBleStartupSync()
    {
        CancelBleStartupSync();
        bool lanOwnsStartup = _bleStartupSyncGate.Begin(_lanServer?.IsConnected ?? false);
        if (lanOwnsStartup) return;

        var cts = new CancellationTokenSource();
        _bleCatalogFallbackCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(BleStartupCatalogFallbackDelay, cts.Token).ConfigureAwait(false);
                if (_bleStartupSyncGate.FallbackExpired())
                {
                    await FlushBleStartupStateAsync().ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    private void CompleteBleStartupSyncAfterCatalog()
    {
        if (!_bleStartupSyncGate.CatalogCompleted()) return;
        _bleCatalogFallbackCts?.Cancel();
        _bleCatalogFallbackCts?.Dispose();
        _bleCatalogFallbackCts = null;
        _ = Task.Run(FlushBleStartupStateAsync);
    }

    private void CancelBleStartupSync()
    {
        _bleCatalogFallbackCts?.Cancel();
        _bleCatalogFallbackCts?.Dispose();
        _bleCatalogFallbackCts = null;
        _bleStartupSyncGate.Reset();
    }

    private async Task FlushBleStartupStateAsync()
    {
        await SendCurrentClipboardSnapshotIfAllowedAsync().ConfigureAwait(false);
        await SendLightBestEffortAsync(BuildSyncSettingsMessage()).ConfigureAwait(false);
    }

    private void StartBleHeartbeatIfNeeded()
    {
        if (_bleHeartbeatCts is not null) return;
        var cts = new CancellationTokenSource();
        _bleHeartbeatCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                while (!cts.Token.IsCancellationRequested)
                {
                    await Task.Delay(BleHeartbeatInterval, cts.Token).ConfigureAwait(false);
                    var ble = _bleTransport;
                    if (ble is null || !ble.IsConnected) continue;
                    if (ActiveTransportId != TransportPriorityDefaults.Ble) continue;
                    if (_bleStartupSyncGate.IsWaitingForCatalog) continue;

                    var lastBle = _router?.LastBleActivityUtc;
                    if (!HasBulkConnection && lastBle.HasValue &&
                        (DateTimeOffset.UtcNow - lastBle.Value) >= BlePeerSilenceTimeout)
                    {
                        _router?.ClearActivity(TransportPriorityDefaults.Ble);
                        ble.RequestReconnect("BLE peer stopped sending heartbeats; reconnecting");
                        continue;
                    }

                    var (battery, charging) = WindowsPlatformInfo.GetBatteryStatus();
                    var heartbeat = new Message.PeerStatus(
                        BatteryLevel: battery,
                        Timestamp: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                        IsCharging: charging,
                        PeerPlatform: "windows");
                    try
                    {
                        await ble.SendHeartbeatAsync(MessageCodec.Encode(heartbeat), cts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        LastError = $"Could not send BLE heartbeat: {ex.Message}";
                    }
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    private void StopBleHeartbeat()
    {
        _bleHeartbeatCts?.Cancel();
        _bleHeartbeatCts?.Dispose();
        _bleHeartbeatCts = null;
    }

    private async Task HandleRawFrameAsync(byte[] frame, string sourceTransportId)
    {
        Message decoded;
        try
        {
            decoded = MessageCodec.Decode(frame);
        }
        catch
        {
            return;
        }
        await HandleIncomingMessageAsync(decoded, sourceTransportId).ConfigureAwait(false);
    }

    private async Task SendLightBestEffortAsync(Message message)
    {
        if (_router is null || ActiveTransportId is null) return;
        try
        {
            await _router.SendLightAsync(message).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    private async Task SendBulkControlBestEffortAsync(Message message)
    {
        if (_router is null || !HasBulkConnection) return;
        try
        {
            await _router.SendBulkControlAsync(message).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    public void SetCloudFallbackEnabled(bool enabled)
    {
        if (Settings.CloudFallbackEnabled == enabled) return;
        UpdateSettings(s => s.CloudFallbackEnabled = enabled);
        _router?.UpdatePolicy(Settings.TransportPriority, Settings.CloudFallbackEnabled);
        if (enabled) StartCloudIfEligible();
        else StopCloudTransport();
        RefreshActiveTransport();
    }

    public bool SetRelayAddress(string? rawAddress, bool enableFallback = true)
    {
        var normalized = CloudRelayConfiguration.NormalizedAddress(rawAddress ?? string.Empty);
        if (normalized is null) return false;
        string stored = normalized.Length == 0 ? string.Empty : normalized;
        if (string.Equals(Settings.RelayAddress ?? string.Empty, stored, StringComparison.Ordinal))
            return true;

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        UpdateSettings(s =>
        {
            s.RelayAddress = stored.Length == 0 ? null : stored;
            s.RelayUpdatedAt = Math.Max(now, s.RelayUpdatedAt + 1);
            if (enableFallback && stored.Length > 0)
            {
                s.CloudFallbackEnabled = true;
            }
        });
        RestartCloudTransport();
        return true;
    }

    public async Task<bool> CheckRelayReachabilityAsync(string rawAddress, CancellationToken ct = default)
    {
        var normalized = CloudRelayConfiguration.NormalizedAddress(rawAddress);
        var endpoint = CloudRelayConfiguration.TryParseEndpoint(normalized);
        if (endpoint is null) return false;
        try
        {
            await CloudRelayTlsPolicy.CheckReachabilityAsync(endpoint, ct: ct).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void SetTransportPriority(IReadOnlyList<string> newOrder)
    {
        UpdateSettings(s => s.TransportPriority = TransportPriorityDefaults.Normalize(newOrder));
        RefreshActiveTransport();
    }
}
