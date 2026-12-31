using System.Runtime.InteropServices.WindowsRuntime;
using SkeinLink.Core.Crypto;
using SkeinLink.Core.Framing;
using SkeinLink.Core.Protocol;
using SkeinLink.Platform.Windows;
using SkeinLink.Platform.Windows.Security;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Radios;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace SkeinLink.Transports.Ble;

public enum BleConnectionState
{
    Unavailable,
    Stopped,
    Scanning,
    Connecting,
    Handshaking,
    Connected,
    Disconnecting
}

public interface IBleLink : IDisposable
{
    BleConnectionState State { get; }
    bool IsConnected { get; }
    ProximityStatus Proximity { get; }
    CalibrationStatus ProximityCalibration { get; }
    void StartProximityCalibration();
    void CancelProximityCalibration();
    void ConfigureProximity(ProximityOptions options);
    int? RssiDbm { get; }
    void SetRssiRequested(bool requested);
    bool? BluetoothRadioAvailable { get; }
    bool? BluetoothRadioOn { get; }

    event Action<BleConnectionState>? StateChanged;
    event Action? ActivityObserved;
    event Action<byte[]>? PayloadReceived;
    event Action? Ready;
    event Action<string>? ErrorOccurred;

    void Start();
    void Stop();
    Task SendAsync(byte[] payload, CancellationToken ct = default);
    void SendLatestClipboard(byte[] payload);
    Task SendHeartbeatAsync(byte[] payload, CancellationToken ct = default);
    void RequestReconnect(string reason);
}

public sealed partial class WindowsBleTransport : IBleLink
{
    private const long MaxLogBytes = 64 * 1024;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan HandshakeAckTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RediscoveryDelay = TimeSpan.FromMilliseconds(750);
    private static readonly TimeSpan ReconnectScanDelay = TimeSpan.FromMilliseconds(500);
    private const int MaxMissingServiceRetries = 3;

    private readonly BleX25519KeyPair _localStatic;
    private readonly Func<byte[]?> _getExpectedRemoteStaticKey;
    private readonly Func<Guid> _getDiscoveryServiceUuid;
    private readonly string _logPath;
    private readonly object _stateLock = new();
    private readonly object _logLock = new();
    private readonly SemaphoreSlim _writeSignal = new(0);
    private readonly Queue<PendingWrite> _writeQueue = new();

    private readonly BleFrameReassembler _clipboardReassembler = new();
    private readonly BleFrameReassembler _notifyPushReassembler = new();

    private CancellationTokenSource? _runCts;
    private Task? _writeLoopTask;
    private Radio? _radio;
    private BluetoothLEAdvertisementWatcher? _watcher;
    private BluetoothLEAdvertisementWatcher? _signalWatcher;
    private BleProximitySignal? _signal;
    private long? _lastRssiRequest;
    private BleProximityGate _gate = new();
    private readonly BleProximityCalibrator _calibrator = new();
    private ProximityOptions _options;
    private bool _preview;
    private System.Threading.Timer? _proximityTimer;
    internal Func<bool> RequestLock { get; set; } = () => false;

    internal event Action? ReturnDetected;
    private bool _waitingForSignal;
    private bool _burstActive;

    internal void RequireFreshReturn(bool resume = false)
    {
        lock (_stateLock)
        {
            CancelPhoneCheck();
            _gate.RequireFreshReturn(DateTimeOffset.UtcNow);
            _waitingForSignal = true;
            if (resume)
            {
                _lastRssiRequest = null;
            }
        }
        if (resume) RefreshSignal(null, burst: true);
    }

    internal bool MeasuredDeparture(DateTimeOffset since)
    {
        lock (_stateLock) return _gate.MeasuredDeparture(since);
    }

    public ProximityStatus Proximity
    {
        get { lock (_stateLock) return _gate.Read(DateTimeOffset.UtcNow); }
    }

    public CalibrationStatus ProximityCalibration
    {
        get { lock (_stateLock) return _calibrator.Read(DateTimeOffset.UtcNow); }
    }

    public void StartProximityCalibration()
    {
        lock (_stateLock)
        {
            if (_disposed || !_shouldRun || _state != BleConnectionState.Connected || _signal is null) return;
            _calibrator.Start(DateTimeOffset.UtcNow);
            UpdateProximityTimerLocked();
        }
        RefreshSignal(null);
    }

    public void CancelProximityCalibration()
    {
        lock (_stateLock)
        {
            _calibrator.Reset();
            UpdateProximityTimerLocked();
        }
        RefreshSignal(null);
    }

    public void ConfigureProximity(ProximityOptions options)
    {
        lock (_stateLock)
        {
            if (_disposed || _options == options) return;
            _options = options;
            bool armed = options.Watching && _state == BleConnectionState.Connected && _signal is not null;
            _gate = new BleProximityGate(armed, DateTimeOffset.UtcNow);
            UpdateProximityTimerLocked();
        }
        RefreshSignal(null);
    }

    private void UpdateProximityTimerLocked()
    {
        bool shouldTick = (_preview || _options.Watching || _calibrator.IsSampling) && !_disposed && _shouldRun;
        if (shouldTick)
        {
            _proximityTimer ??= new System.Threading.Timer(_ => OnProximityTick(), null, 1000, 1000);
        }
        else
        {
            _proximityTimer?.Dispose();
            _proximityTimer = null;
        }
    }

    private void OnProximityTick()
    {
        bool needsRefresh = false;
        lock (_stateLock)
        {
            if (_disposed || !_shouldRun) return;
            bool gateActive = _preview || _options.Watching;
            bool sampling = _calibrator.Read(DateTimeOffset.UtcNow).Phase == CalibrationPhase.Sampling;
            if (gateActive)
            {
                bool watching = _state == BleConnectionState.Connected && _signalWatcher is not null;
                _gate.Tick(DateTimeOffset.UtcNow, _options, InvokeRequestLock, watching);
            }
            UpdateProximityTimerLocked();
            needsRefresh = gateActive || sampling || _lastRssiRequest.HasValue;
        }
        if (needsRefresh) RefreshSignal(null);
    }

    private bool InvokeRequestLock()
    {
        bool ok = RequestLock();
        Log($"Proximity auto-lock requested: ok={ok}");
        return ok;
    }
    private BluetoothLEDevice? _device;
    private GattSession? _gattSession;
    private GattDeviceService? _service;
    private GattCharacteristic? _controlChar;
    private GattCharacteristic? _clipboardChar;
    private GattCharacteristic? _notifyPushChar;
    private TypedEventHandler<BluetoothLEDevice, object>? _connectionStatusHandler;
    private TypedEventHandler<GattSession, object>? _maxPduSizeChangedHandler;

    private SkeinLinkNoiseInitiator? _noiseInitiator;
    private bool _handshakeAwaitingFinished;
    private CancellationTokenSource? _handshakeTimeoutCts;
    private BleSessionCipher? _sendCipher;
    private BleSessionCipher? _receiveCipher;
    private ushort _nextMessageId;
    private int _maxPduSize = BleGattProfile.DefaultAttMtu;

    private PendingWrite[]? _pendingClipboardWrites;
    private int _isWriting;
    private ulong _sessionToken;
    private bool _shouldRun;
    private bool _disposed;
    private Guid _currentDiscoveryUuid;
    private BleConnectionState _state = BleConnectionState.Stopped;

    public BleConnectionState State
    {
        get { lock (_stateLock) return _state; }
    }

    public bool IsConnected => State == BleConnectionState.Connected;
    public int? RssiDbm
    {
        get
        {
            lock (_stateLock)
                return _shouldRun && _state == BleConnectionState.Connected ? _signal?.Read(DateTimeOffset.UtcNow) : null;
        }
    }
    public bool? BluetoothRadioAvailable { get; private set; }
    public bool? BluetoothRadioOn { get; private set; }

    public event Action<BleConnectionState>? StateChanged;
    public event Action? ActivityObserved;
    public event Action<byte[]>? PayloadReceived;
    public event Action? Ready;
    public event Action<string>? ErrorOccurred;

    private sealed class PendingWrite
    {
        public required byte[] Data { get; init; }
        public required GattCharacteristic Characteristic { get; init; }
        public required GattWriteOption WriteOption { get; init; }
        public required ulong SessionToken { get; init; }
        public TaskCompletionSource<bool>? Completion { get; init; }
    }

    public WindowsBleTransport(
        BleX25519KeyPair localStatic,
        Func<byte[]?> getExpectedRemoteStaticKey,
        Func<Guid> getDiscoveryServiceUuid,
        string? logDirectory = null)
    {
        _localStatic = localStatic;
        _getExpectedRemoteStaticKey = getExpectedRemoteStaticKey;
        _getDiscoveryServiceUuid = getDiscoveryServiceUuid;
        _logPath = Path.Combine(logDirectory ?? WindowsAppPaths.DefaultDataDirectory, "ble.log");
    }

    public void Start()
    {
        lock (_stateLock)
        {
            if (_disposed || _shouldRun) return;
            _shouldRun = true;
            UpdateProximityTimerLocked();
            _runCts = new CancellationTokenSource();
        }

        Log("BLE transport starting");
        _writeLoopTask = Task.Run(() => WriteLoopAsync(_runCts!.Token));
        _ = Task.Run(() => InitializeRadioAndScanAsync(_runCts!.Token));
    }

    public void Stop()
    {
        CancellationTokenSource? runCts;
        Radio? radio;
        lock (_stateLock)
        {
            if (!_shouldRun) return;
            _shouldRun = false;
            runCts = _runCts;
            _runCts = null;
            radio = _radio;
            _radio = null;
            _sessionToken++;
            _proximityTimer?.Dispose();
            _proximityTimer = null;
        }

        if (radio is not null)
        {
            try { radio.StateChanged -= OnRadioStateChanged; } catch { }
        }

        runCts?.Cancel();
        StopWatcher();
        CleanupSessionResources();
        FailPendingWrites(new OperationCanceledException("BLE transport stopped."));
        SetState(BleConnectionState.Stopped);
        runCts?.Dispose();
        Log("BLE transport stopped");
    }

    public async Task SendAsync(byte[] payload, CancellationToken ct = default)
    {
        var writes = BuildEncryptedWrites(payload, out var tcs, attachCompletion: true);
        if (writes is null || writes.Length == 0 || tcs is null)
            throw new InvalidOperationException("BLE peer is not connected.");

        EnqueueWrites(writes);
        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
        await tcs.Task.ConfigureAwait(false);
    }

    public void SendLatestClipboard(byte[] payload)
    {
        PendingWrite[]? writes;
        try
        {
            writes = BuildEncryptedWrites(payload, out _, attachCompletion: false);
        }
        catch (Exception ex)
        {
            Log($"Clipboard encrypt error: {ex.Message}");
            ErrorOccurred?.Invoke($"Failed to encrypt BLE clipboard: {ex.Message}");
            return;
        }
        if (writes is null || writes.Length == 0) return;

        lock (_stateLock)
        {
            if (_writeQueue.Count == 0 && _isWriting == 0)
            {
                foreach (var w in writes) _writeQueue.Enqueue(w);
                _writeSignal.Release();
            }
            else
            {
                _pendingClipboardWrites = writes;
            }
        }
    }

    public async Task SendHeartbeatAsync(byte[] payload, CancellationToken ct = default)
    {
        PendingWrite? single = null;
        lock (_stateLock)
        {
            if (_state != BleConnectionState.Connected || _clipboardChar is null || _sendCipher is null)
                return;
            if (_writeQueue.Count > 0 || _isWriting != 0 || _pendingClipboardWrites is not null)
                return;

            try
            {
                var ciphertext = _sendCipher.Encrypt(payload);
                int maxChunk = BleGattProfile.MaximumChunkDataSize(_maxPduSize);
                var frames = BleFrameCodec.Chunk(_nextMessageId++, ciphertext, maxChunk);
                if (frames.Count != 1) return;

                single = new PendingWrite
                {
                    Data = BleFrameCodec.Encode(frames[0]),
                    Characteristic = _clipboardChar,
                    WriteOption = GattWriteOption.WriteWithoutResponse,
                    SessionToken = _sessionToken
                };
            }
            catch (Exception ex)
            {
                Log($"Heartbeat encrypt error: {ex.Message}");
                return;
            }
        }

        if (single is not null)
        {
            await WriteSingleFrameAsync(single, ct).ConfigureAwait(false);
        }
    }

    public void RequestReconnect(string reason)
    {
        ulong token;
        lock (_stateLock)
        {
            if (!_shouldRun || _state is BleConnectionState.Stopped or BleConnectionState.Disconnecting)
                return;
            token = _sessionToken;
        }
        Log($"Reconnect requested: {reason}");
        FailAndRestartScan(token, reason, retryPeer: true);
    }

    private PendingWrite[]? BuildEncryptedWrites(byte[] payload, out TaskCompletionSource<bool>? completion, bool attachCompletion)
    {
        completion = attachCompletion ? new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously) : null;
        lock (_stateLock)
        {
            if (_state != BleConnectionState.Connected || _clipboardChar is null || _sendCipher is null)
                return null;

            var ciphertext = _sendCipher.Encrypt(payload);
            int maxChunk = BleGattProfile.MaximumChunkDataSize(_maxPduSize);
            var frames = BleFrameCodec.Chunk(_nextMessageId++, ciphertext, maxChunk);
            var writes = new PendingWrite[frames.Count];
            for (int i = 0; i < frames.Count; i++)
            {
                writes[i] = new PendingWrite
                {
                    Data = BleFrameCodec.Encode(frames[i]),
                    Characteristic = _clipboardChar,
                    WriteOption = GattWriteOption.WriteWithoutResponse,
                    SessionToken = _sessionToken,
                    Completion = i == frames.Count - 1 ? completion : null
                };
            }
            return writes;
        }
    }

    private void EnqueueWrites(PendingWrite[] writes)
    {
        lock (_stateLock)
        {
            foreach (var w in writes) _writeQueue.Enqueue(w);
        }
        _writeSignal.Release();
    }

    private async Task WriteLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await _writeSignal.WaitAsync(ct).ConfigureAwait(false);
                while (!ct.IsCancellationRequested)
                {
                    PendingWrite? next = null;
                    lock (_stateLock)
                    {
                        if (_writeQueue.Count == 0 && _pendingClipboardWrites is { } pending)
                        {
                            foreach (var w in pending) _writeQueue.Enqueue(w);
                            _pendingClipboardWrites = null;
                        }
                        if (_writeQueue.Count == 0) break;
                        next = _writeQueue.Dequeue();
                        _isWriting = 1;
                    }

                    try
                    {
                        await WriteSingleFrameAsync(next, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        lock (_stateLock) _isWriting = 0;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task WriteSingleFrameAsync(PendingWrite write, CancellationToken ct)
    {
        lock (_stateLock)
        {
            if (!_shouldRun || write.SessionToken != _sessionToken)
            {
                write.Completion?.TrySetException(new InvalidOperationException("BLE session changed."));
                return;
            }
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(HandshakeAckTimeout);

            var buffer = write.Data.AsBuffer();
            var status = await write.Characteristic.WriteValueAsync(buffer, write.WriteOption)
                .AsTask(timeoutCts.Token)
                .ConfigureAwait(false);

            if (status != GattCommunicationStatus.Success)
            {
                var ex = new IOException($"BLE GATT write failed: {status}");
                write.Completion?.TrySetException(ex);
                if (ShouldFailSessionOnWriteError(write))
                {
                    FailAndRestartScan(write.SessionToken, $"BLE control write failed: {status}");
                }
                return;
            }

            write.Completion?.TrySetResult(true);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var ex = new TimeoutException("BLE write timed out.");
            write.Completion?.TrySetException(ex);
            if (ShouldFailSessionOnWriteError(write))
            {
                FailAndRestartScan(write.SessionToken, "BLE control write acknowledgement timed out.");
            }
        }
        catch (Exception ex)
        {
            write.Completion?.TrySetException(ex);
            if (ShouldFailSessionOnWriteError(write))
            {
                FailAndRestartScan(write.SessionToken, $"BLE control write error: {ex.Message}");
            }
        }
    }

    private async Task RecoverSilentPeerAsync(CancellationToken ct)
    {
        ulong scan;
        lock (_stateLock)
        {
            if (_state != BleConnectionState.Scanning || _watcher == null) return;
            scan = _sessionToken;
        }
        await Task.Delay(TimeSpan.FromSeconds(12), ct).ConfigureAwait(false);
        if (!IsTokenActive(scan) || _getExpectedRemoteStaticKey() is not { Length: 32 }) return;
        ulong? address;
        try { address = KnownBlePeer.UniqueAddress(WindowsDevices.PresentIds("BTHLEDEVICE")); }
        catch (IOException ex)
        {
            Log($"BLE service enumeration failed: {ex.Message}");
            return;
        }
        if (address is not ulong peer) return;
        using (var probe = await BluetoothLEDevice.FromBluetoothAddressAsync(peer).AsTask(ct).ConfigureAwait(false))
        {
            if (probe?.ConnectionStatus != BluetoothConnectionStatus.Connected) return;
        }
        ulong token;
        BluetoothLEAdvertisementWatcher watcher;
        lock (_stateLock)
        {
            if (!_shouldRun || ct.IsCancellationRequested || scan != _sessionToken ||
                _state != BleConnectionState.Scanning || _watcher == null || _device != null) return;
            watcher = _watcher;
            _watcher = null;
            token = ++_sessionToken;
            SetStateLocked(BleConnectionState.Connecting);
        }
        watcher.Stop();
        Log("Cold start: opening existing Skein Link GATT service");
        await ConnectAndSetupGattAsync(token, peer, null, ct, coldStart: true).ConfigureAwait(false);
    }

    private async Task InitializeRadioAndScanAsync(CancellationToken ct)
    {
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync().AsTask(ct).ConfigureAwait(false);
            if (adapter is null || !adapter.IsLowEnergySupported)
            {
                BluetoothRadioAvailable = false;
                BluetoothRadioOn = false;
                Log("No Bluetooth LE adapter available.");
                SetState(BleConnectionState.Unavailable);
                return;
            }

            BluetoothRadioAvailable = true;
            var radio = await adapter.GetRadioAsync().AsTask(ct).ConfigureAwait(false);
            if (radio is not null)
            {
                lock (_stateLock)
                {
                    if (!_shouldRun) return;
                    _radio = radio;
                }
                BluetoothRadioOn = radio.State == RadioState.On;
                radio.StateChanged += OnRadioStateChanged;
                if (radio.State != RadioState.On)
                {
                    Log($"Bluetooth radio is {radio.State}; waiting.");
                    SetState(BleConnectionState.Unavailable);
                    return;
                }
            }
            else
            {
                BluetoothRadioOn = true;
            }

            BeginScanningIfPossible();
            try { await RecoverSilentPeerAsync(ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log($"BLE cold start probe failed: {ex.Message}");
                BeginScanningIfPossible();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log($"BLE radio init error: {ex.GetType().Name}: {ex.Message}");
            BluetoothRadioAvailable = false;
            BluetoothRadioOn = false;
            SetState(BleConnectionState.Unavailable);
        }
    }

    private void OnRadioStateChanged(Radio sender, object args)
    {
        bool isOn = sender.State == RadioState.On;
        BluetoothRadioOn = isOn;
        Log($"Bluetooth radio state changed: {sender.State}");
        ulong token;
        lock (_stateLock)
        {
            if (!_shouldRun) return;
            token = _sessionToken;
        }

        if (isOn)
        {
            BeginScanningIfPossible();
        }
        else
        {
            StopWatcher();
            lock (_stateLock) _sessionToken++;
            CleanupSessionResources();
            FailPendingWrites(new InvalidOperationException("Bluetooth turned off."));
            SetState(BleConnectionState.Unavailable);
        }
    }

    private void BeginScanningIfPossible()
    {
        ulong token;
        Guid discoveryUuid;
        lock (_stateLock)
        {
            if (!_shouldRun || _device is not null || _watcher is not null) return;
            if (BluetoothRadioAvailable == false || BluetoothRadioOn == false)
            {
                SetStateLocked(BleConnectionState.Unavailable);
                return;
            }
            discoveryUuid = _getDiscoveryServiceUuid();
            _currentDiscoveryUuid = discoveryUuid;
            token = ++_sessionToken;
            SetStateLocked(BleConnectionState.Scanning);
        }

        try
        {
            var watcher = new BluetoothLEAdvertisementWatcher
            {
                ScanningMode = BluetoothLEScanningMode.Active
            };
            watcher.Received += (sender, args) => OnAdvertisementReceived(token, discoveryUuid, args);
            watcher.Stopped += (_, args) =>
            {
                if (args.Error != BluetoothError.Success)
                {
                    Log($"Advertisement watcher stopped: {args.Error}");
                }
            };
            lock (_stateLock)
            {
                if (!_shouldRun || token != _sessionToken) return;
                _watcher = watcher;
            }
            watcher.Start();
            Log($"BLE scanning for discovery UUID {discoveryUuid}");
        }
        catch (Exception ex)
        {
            Log($"Failed to start BLE watcher: {ex.Message}");
            SetState(BleConnectionState.Unavailable);
            ErrorOccurred?.Invoke($"Could not start BLE scanner: {ex.Message}");
        }
    }

    private void StopWatcher()
    {
        BluetoothLEAdvertisementWatcher? watcher;
        lock (_stateLock)
        {
            watcher = _watcher;
            _watcher = null;
        }
        if (watcher is not null)
        {
            try { watcher.Stop(); } catch { }
        }
    }

    private void OnAdvertisementReceived(ulong token, Guid discoveryUuid, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        bool matched = false;
        foreach (var uuid in args.Advertisement.ServiceUuids)
        {
            if (uuid == discoveryUuid)
            {
                matched = true;
                break;
            }
        }
        if (!matched) return;

        ulong address = args.BluetoothAddress;
        BluetoothAddressType? addressType = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)
            ? args.BluetoothAddressType
            : null;
        CancellationToken ct;
        lock (_stateLock)
        {
            if (!_shouldRun || token != _sessionToken || _state != BleConnectionState.Scanning ||
                _watcher is null || _device is not null || _runCts is null) return;
            _watcher?.Stop();
            _watcher = null;
            ct = _runCts.Token;
            SetStateLocked(BleConnectionState.Connecting);
        }

        Log($"Discovered matching Android peripheral addr={address:X12} addrType={(addressType?.ToString() ?? "default")} rssi={args.RawSignalStrengthInDBm}");
        _ = Task.Run(() => ConnectAndSetupGattAsync(token, address, addressType, ct));
    }

    private async Task ConnectAndSetupGattAsync(ulong token, ulong bluetoothAddress, BluetoothAddressType? addressType, CancellationToken ct, bool coldStart = false)
    {
        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(ConnectTimeout);

            var device = addressType.HasValue
                ? await BluetoothLEDevice.FromBluetoothAddressAsync(bluetoothAddress, addressType.Value)
                    .AsTask(connectCts.Token)
                    .ConfigureAwait(false)
                : await BluetoothLEDevice.FromBluetoothAddressAsync(bluetoothAddress)
                    .AsTask(connectCts.Token)
                    .ConfigureAwait(false);
            if (device is null)
            {
                FailAndRestartScan(token, "BLE device could not be opened.");
                return;
            }
            Log($"BLE device opened: status={device.ConnectionStatus} paired={device.DeviceInformation?.Pairing?.IsPaired}");

            lock (_stateLock)
            {
                if (!_shouldRun || token != _sessionToken)
                {
                    device.Dispose();
                    return;
                }
                _device = device;
            }
            var mode = coldStart
                ? BluetoothCacheMode.Cached : BluetoothCacheMode.Uncached;
            GattDeviceService? service = null;
            for (int attempt = 1; attempt <= MaxMissingServiceRetries + 1; attempt++)
            {
                if (!IsTokenActive(token)) return;
                Log($"Querying GATT service (attempt {attempt}, mode={mode})");
                var result = await device.GetGattServicesForUuidAsync(ProtocolConstants.BleServiceUuid, mode)
                    .AsTask(connectCts.Token)
                    .ConfigureAwait(false);
                Log($"GATT service query result: status={result.Status} count={result.Services.Count}");
                if (result.Status == GattCommunicationStatus.Success && result.Services.Count > 0)
                {
                    service = result.Services[0];
                    for (int i = 1; i < result.Services.Count; i++) result.Services[i].Dispose();
                    break;
                }
                if (attempt <= MaxMissingServiceRetries)
                {
                    mode = BluetoothCacheMode.Uncached;
                    Log($"BLE service missing; retrying discovery ({attempt}/{MaxMissingServiceRetries})");
                    await Task.Delay(RediscoveryDelay, connectCts.Token).ConfigureAwait(false);
                }
            }

            if (service is null)
            {
                FailAndRestartScan(token, "Android did not expose the SkeinLink BLE service");
                return;
            }

            connectCts.CancelAfter(ConnectTimeout);
            TypedEventHandler<BluetoothLEDevice, object> connHandler = (sender, _) =>
            {
                if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
                {
                    Log("BLE peripheral disconnected.");
                    FailAndRestartScan(token, "BLE disconnected.");
                }
            };
            lock (_stateLock)
            {
                if (!_shouldRun || token != _sessionToken)
                {
                    service.Dispose();
                    return;
                }
                _service = service;
                _connectionStatusHandler = connHandler;
                device.ConnectionStatusChanged += connHandler;
            }

            {
                var opened = await service.OpenAsync(GattSharingMode.SharedReadAndWrite)
                    .AsTask(connectCts.Token).ConfigureAwait(false);
                Log($"GATT open status={opened}");
                if (opened is not (GattOpenStatus.Success or GattOpenStatus.AlreadyOpened))
                {
                    FailAndRestartScan(token, $"BLE service open failed: {opened}");
                    return;
                }
            }
            Log($"Querying GATT characteristics (mode={mode})");
            var charsResult = await service.GetCharacteristicsAsync(mode)
                .AsTask(connectCts.Token)
                .ConfigureAwait(false);
            Log($"GATT characteristics result: status={charsResult.Status} count={charsResult.Characteristics.Count}");
            if (charsResult.Status != GattCommunicationStatus.Success)
            {
                FailAndRestartScan(token, $"BLE characteristic discovery failed: {charsResult.Status}");
                return;
            }

            var session = await GattSession.FromDeviceIdAsync(device.BluetoothDeviceId)
                .AsTask(connectCts.Token)
                .ConfigureAwait(false);
            if (session is not null)
            {
                lock (_stateLock)
                {
                    if (!_shouldRun || token != _sessionToken)
                    {
                        session.Dispose();
                        return;
                    }
                    _gattSession = session;
                    _maxPduSize = Math.Max(BleGattProfile.DefaultAttMtu, (int)session.MaxPduSize);
                }
                TypedEventHandler<GattSession, object> pduHandler = (s, _) =>
                {
                    lock (_stateLock)
                    {
                        if (token != _sessionToken) return;
                        _maxPduSize = Math.Max(BleGattProfile.DefaultAttMtu, (int)s.MaxPduSize);
                    }
                    Log($"BLE MaxPduSize updated: {s.MaxPduSize}");
                };
                lock (_stateLock)
                {
                    if (token == _sessionToken) _maxPduSizeChangedHandler = pduHandler;
                }
                session.MaxPduSizeChanged += pduHandler;
                session.MaintainConnection = true;
                Log($"BLE GattSession status={session.SessionStatus} maxPdu={session.MaxPduSize}");
                if (coldStart && session.SessionStatus != GattSessionStatus.Active)
                {
                    var active = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    void StatusChanged(GattSession sender, GattSessionStatusChangedEventArgs args)
                    {
                        if (args.Status == GattSessionStatus.Active) active.TrySetResult();
                    }
                    session.SessionStatusChanged += StatusChanged;
                    try
                    {
                        if (session.SessionStatus != GattSessionStatus.Active)
                            await active.Task.WaitAsync(connectCts.Token).ConfigureAwait(false);
                    }
                    finally { session.SessionStatusChanged -= StatusChanged; }
                    if (!IsTokenActive(token)) return;
                }
            }

            GattCharacteristic? control = null;
            GattCharacteristic? clipboard = null;
            GattCharacteristic? notifyPush = null;
            foreach (var ch in charsResult.Characteristics)
            {
                if (ch.Uuid == ProtocolConstants.BleControlCharacteristicUuid) control = ch;
                else if (ch.Uuid == ProtocolConstants.BleClipboardCharacteristicUuid) clipboard = ch;
                else if (ch.Uuid == ProtocolConstants.BleNotifyPushCharacteristicUuid) notifyPush = ch;
            }

            if (control is null || clipboard is null || notifyPush is null)
            {
                FailAndRestartScan(token, "Android BLE service is missing CONTROL, CLIPBOARD, or NOTIFY_PUSH");
                return;
            }

            lock (_stateLock)
            {
                if (!_shouldRun || token != _sessionToken) return;
                _controlChar = control;
                _clipboardChar = clipboard;
                _notifyPushChar = notifyPush;
            }

            control.ValueChanged += (_, a) => OnCharacteristicValueChanged(token, ProtocolConstants.BleControlCharacteristicUuid, a);
            clipboard.ValueChanged += (_, a) => OnCharacteristicValueChanged(token, ProtocolConstants.BleClipboardCharacteristicUuid, a);
            notifyPush.ValueChanged += (_, a) => OnCharacteristicValueChanged(token, ProtocolConstants.BleNotifyPushCharacteristicUuid, a);

            foreach (var ch in new[] { control, clipboard, notifyPush })
            {
                var descriptors = await ch.GetDescriptorsAsync(BluetoothCacheMode.Uncached).AsTask(connectCts.Token).ConfigureAwait(false);
                if (!IsTokenActive(token)) return;
                if (descriptors.Status != GattCommunicationStatus.Success)
                {
                    FailAndRestartScan(token, $"BLE descriptor discovery: {descriptors.Status}");
                    return;
                }
                var status = await ch.WriteClientCharacteristicConfigurationDescriptorAsync(
                        GattClientCharacteristicConfigurationDescriptorValue.Notify)
                    .AsTask(connectCts.Token)
                    .ConfigureAwait(false);
                Log($"CCCD subscribe {ch.Uuid}: {status}");
                if (status != GattCommunicationStatus.Success)
                {
                    FailAndRestartScan(token, $"BLE subscription failed for {ch.Uuid}: {status}");
                    return;
                }
            }

            await BeginNoiseHandshakeAsync(token, control).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            FailAndRestartScan(token, "BLE connection timed out; reconnecting");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            FailAndRestartScan(token, $"BLE setup error: {ex.GetType().Name} 0x{ex.HResult:X8} at {ex.TargetSite?.Name}: {ex.Message}");
        }
    }

    private Task BeginNoiseHandshakeAsync(ulong token, GattCharacteristic control)
    {
        var expectedRemote = _getExpectedRemoteStaticKey();
        if (expectedRemote is null || expectedRemote.Length != 32)
        {
            FailAndRestartScan(token, "BLE Noise handshake requires an enrolled Android identity.");
            return Task.CompletedTask;
        }

        byte[] messageOne;
        GattWriteOption writeOption;
        lock (_stateLock)
        {
            if (!_shouldRun || token != _sessionToken) return Task.CompletedTask;
            try
            {
                _noiseInitiator = new SkeinLinkNoiseInitiator(_localStatic, SessionDomain.BleV2, expectedRemote);
                _handshakeAwaitingFinished = false;
                messageOne = _noiseInitiator.MessageOne();
                writeOption = control.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse)
                    ? GattWriteOption.WriteWithoutResponse
                    : GattWriteOption.WriteWithResponse;
                SetStateLocked(BleConnectionState.Handshaking);
            }
            catch (Exception ex)
            {
                FailAndRestartScan(token, $"Could not create BLE handshake: {ex.Message}");
                return Task.CompletedTask;
            }
        }

        ArmHandshakeTimeout(token);
        Log("Sending Noise XX message 1");
        EnqueueWrites([new PendingWrite
        {
            Data = messageOne,
            Characteristic = control,
            WriteOption = writeOption,
            SessionToken = token
        }]);
        return Task.CompletedTask;
    }

    private void OnCharacteristicValueChanged(ulong token, Guid characteristicUuid, GattValueChangedEventArgs args)
    {
        if (!IsTokenActive(token)) return;
        byte[] data = args.CharacteristicValue.ToArray();
        ActivityObserved?.Invoke();

        if (characteristicUuid == ProtocolConstants.BleControlCharacteristicUuid)
        {
            HandleHandshakePacket(token, data);
        }
        else if (characteristicUuid == ProtocolConstants.BleClipboardCharacteristicUuid)
        {
            HandleDataChunk(token, _clipboardReassembler, data, "clipboard");
        }
        else if (characteristicUuid == ProtocolConstants.BleNotifyPushCharacteristicUuid)
        {
            HandleDataChunk(token, _notifyPushReassembler, data, "notification");
        }
    }

    private void HandleHandshakePacket(ulong token, byte[] data)
    {
        PendingWrite? messageThreeWrite = null;
        bool becameConnected = false;
        string? failureReason = null;

        lock (_stateLock)
        {
            if (!_shouldRun || token != _sessionToken || _state != BleConnectionState.Handshaking || _noiseInitiator is null)
                return;

            try
            {
                if (!_handshakeAwaitingFinished)
                {
                    var messageThree = _noiseInitiator.ReceiveMessageTwo(data);
                    _handshakeAwaitingFinished = true;
                    if (_controlChar is null) throw new InvalidOperationException("Control characteristic missing.");
                    var writeOption = _controlChar.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse)
                        ? GattWriteOption.WriteWithoutResponse
                        : GattWriteOption.WriteWithResponse;
                    messageThreeWrite = new PendingWrite
                    {
                        Data = messageThree,
                        Characteristic = _controlChar,
                        WriteOption = writeOption,
                        SessionToken = token
                    };
                }
                else
                {
                    var session = _noiseInitiator.ReceiveFinished(data);
                    CancelPhoneCheck();
                    _unlockSession = Guid.NewGuid();
                    _unlockPeer = session.RemoteStaticPublicKey.ToArray();
                    _sendCipher = session.SendCipher;
                    _receiveCipher = session.ReceiveCipher;
                    _noiseInitiator = null;
                    _handshakeAwaitingFinished = false;
                    SetStateLocked(BleConnectionState.Connected);
                    _signal = new BleProximitySignal(session.HandshakeHash);
                    _gate = new BleProximityGate(_options.Watching, DateTimeOffset.UtcNow);
                    _calibrator.Reset();
                    UpdateProximityTimerLocked();
                    becameConnected = true;
                }
            }
            catch (Exception ex)
            {
                failureReason = $"BLE handshake rejected: {ex.Message}";
            }
        }

        if (failureReason is not null)
        {
            FailAndRestartScan(token, failureReason);
            return;
        }

        if (messageThreeWrite is not null)
        {
            ArmHandshakeTimeout(token);
            Log("Received Noise XX message 2; sending message 3");
            EnqueueWrites([messageThreeWrite]);
        }
        else if (becameConnected)
        {
            CancelHandshakeTimeout();
            Log("BLE Noise XX handshake complete; session connected.");
            Ready?.Invoke();
            RefreshSignal(null);
        }
    }

    public void SetRssiRequested(bool requested) => RefreshSignal(requested);

    private void RefreshSignal(bool? preview, bool burst = false)
    {
        BluetoothLEAdvertisementWatcher? stop = null;
        lock (_stateLock)
        {
            if (preview.HasValue) _preview = preview.Value;
            bool requested = _preview || _options.Watching || _calibrator.IsSampling;
            UpdateProximityTimerLocked();
            if (!_shouldRun || _state != BleConnectionState.Connected || _signal is null) return;
            if (requested)
            {
                int renewal = _burstActive ? 4000 : 20_000;
                if (_lastRssiRequest is long last && Environment.TickCount64 - last < renewal) return;
                if (_signalWatcher is null && !StartSignalWatcher(_sessionToken, _signal)) return;
                _burstActive = burst;
                _lastRssiRequest = Environment.TickCount64;
            }
            else
            {
                if (!_lastRssiRequest.HasValue) return;
                _lastRssiRequest = null;
                stop = _signalWatcher;
                _signalWatcher = null;
                _signal.Clear();
                _gate = new();
                _calibrator.Reset();
            }
            try
            {
                byte[] command = !requested ? "SLRSSI1-"u8.ToArray()
                    : burst ? "SLRSSI2+"u8.ToArray() : "SLRSSI1+"u8.ToArray();
                var writes = BuildEncryptedWrites(command,
                    out _, attachCompletion: false);
                if (writes is not null) EnqueueWrites(writes);
            }
            catch (Exception ex) { Log($"RSSI request failed: {ex.Message}"); }
        }
        try { stop?.Stop(); }
        catch (Exception ex) { Log($"RSSI watcher stop failed: {ex.Message}"); }
    }

    private bool StartSignalWatcher(ulong token, BleProximitySignal signal)
    {
        try
        {
            var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Passive };
            watcher.AdvertisementFilter.Advertisement.ServiceUuids.Add(signal.Tag);
            watcher.Received += (sender, args) =>
            {
                lock (_stateLock)
                {
                    if (!_shouldRun || token != _sessionToken || _state != BleConnectionState.Connected ||
                        sender != _signalWatcher || !args.Advertisement.ServiceUuids.Contains(signal.Tag)) return;
                    if (!signal.Observe(args.Timestamp, args.RawSignalStrengthInDBm, DateTimeOffset.UtcNow)) return;
                    if (_waitingForSignal)
                    {
                        _waitingForSignal = false;
                        LogUnlock("first sample");
                    }
                    bool wasNear = _gate.Read(DateTimeOffset.UtcNow).UnlockZone;
                    _calibrator.Observe(args.Timestamp, args.RawSignalStrengthInDBm);
                    _gate.Observe(args.Timestamp, args.RawSignalStrengthInDBm, _options, InvokeRequestLock);
                    bool near = _gate.Read(DateTimeOffset.UtcNow).UnlockZone;
                    if (_reply != null && !near) CancelPhoneCheck();
                    if (!wasNear && near) ReturnDetected?.Invoke();
                }
            };
            watcher.Stopped += (_, args) =>
            {
                if (args.Error != BluetoothError.Success) Log($"RSSI watcher stopped: {args.Error}");
            };
            watcher.Start();
            _signalWatcher = watcher;
            return true;
        }
        catch (Exception ex)
        {
            Log($"RSSI unavailable: {ex.Message}");
            return false;
        }
    }

    private bool ShouldFailSessionOnWriteError(PendingWrite write)
    {
        if (write.WriteOption == GattWriteOption.WriteWithResponse) return true;
        lock (_stateLock)
        {
            return _shouldRun && write.SessionToken == _sessionToken && _state == BleConnectionState.Handshaking;
        }
    }

    private void ArmHandshakeTimeout(ulong token)
    {
        CancellationTokenSource? previous;
        CancellationTokenSource? next = null;
        lock (_stateLock)
        {
            previous = _handshakeTimeoutCts;
            _handshakeTimeoutCts = null;
            if (!_shouldRun || token != _sessionToken || _state != BleConnectionState.Handshaking || _runCts is null)
            {
                SafeCancelAndDispose(previous);
                return;
            }
            next = CancellationTokenSource.CreateLinkedTokenSource(_runCts.Token);
            _handshakeTimeoutCts = next;
        }
        SafeCancelAndDispose(previous);

        var ct = next.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(HandshakeTimeout, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            bool shouldFail;
            lock (_stateLock)
            {
                shouldFail = _shouldRun && token == _sessionToken && _state == BleConnectionState.Handshaking;
            }
            if (shouldFail)
            {
                FailAndRestartScan(token, "BLE Noise handshake timed out; reconnecting");
            }
        });
    }

    private void CancelHandshakeTimeout()
    {
        CancellationTokenSource? cts;
        lock (_stateLock)
        {
            cts = _handshakeTimeoutCts;
            _handshakeTimeoutCts = null;
        }
        SafeCancelAndDispose(cts);
    }

    private static void SafeCancelAndDispose(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        try { cts.Dispose(); } catch (ObjectDisposedException) { }
    }

    private void HandleDataChunk(ulong token, BleFrameReassembler reassembler, byte[] data, string channelName)
    {
        byte[]? plaintext = null;
        lock (_stateLock)
        {
            if (!_shouldRun || token != _sessionToken || _receiveCipher is null) return;
            try
            {
                var frame = BleFrameCodec.Decode(data);
                var ciphertext = reassembler.Accept(frame);
                if (ciphertext is null) return;
                plaintext = _receiveCipher.Decrypt(ciphertext);
                if (_state == BleConnectionState.Connected && plaintext.AsSpan().SequenceEqual("SLSWITCH"u8))
                {
                    _gate.OnPeerSwitch();
                    _ = Task.Run(() => FailAndRestartScan(token, "Authenticated peer switch", peerSwitch: true));
                    return;
                }
                if (ReceivePhoneReply(plaintext)) return;
            }
            catch (Exception ex)
            {
                Log($"Dropping invalid BLE {channelName} frame: {ex.Message}");
                ErrorOccurred?.Invoke($"Dropping invalid BLE {channelName} frame: {ex.Message}");
                return;
            }
        }

        if (plaintext is not null)
        {
            PayloadReceived?.Invoke(plaintext);
        }
    }

    private void FailAndRestartScan(ulong token, string reason, bool retryPeer = false, bool peerSwitch = false)
    {
        ulong? address = null;
        BluetoothAddressType? addressType = null;
        CancellationToken ct;
        lock (_stateLock)
        {
            if (!_shouldRun || token != _sessionToken || _state is BleConnectionState.Disconnecting or BleConnectionState.Stopped)
                return;
            if (!peerSwitch && _state == BleConnectionState.Connected && (_options.Watching || _preview))
                _gate.OnSignalLost(DateTimeOffset.UtcNow, _options);
            if (retryPeer && _state == BleConnectionState.Connected && _device != null)
            {
                address = _device.BluetoothAddress;
                if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                    addressType = _device.BluetoothAddressType;
            }
            _sessionToken++;
            SetStateLocked(BleConnectionState.Disconnecting);
            ct = _runCts?.Token ?? CancellationToken.None;
        }

        Log(peerSwitch ? "Authenticated peer switch: resuming BLE discovery" : $"BLE fail: {reason}");
        StopWatcher();
        CleanupSessionResources(preserveGate: _options.Watching || _preview);
        FailPendingWrites(new IOException(reason));

        if (!peerSwitch && !reason.Contains("Android did not expose the SkeinLink BLE service", StringComparison.Ordinal))
            ErrorOccurred?.Invoke(reason);

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(ReconnectScanDelay, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;
                if (address is not ulong peer)
                {
                    BeginScanningIfPossible();
                    return;
                }
                ulong next;
                lock (_stateLock)
                {
                    if (!_shouldRun || token + 1 != _sessionToken || _state != BleConnectionState.Disconnecting) return;
                    next = ++_sessionToken;
                    SetStateLocked(BleConnectionState.Connecting);
                }
                await ConnectAndSetupGattAsync(next, peer, addressType, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
        });
    }

    private void CleanupSessionResources(bool preserveGate = false)
    {
        CancelHandshakeTimeout();
        BluetoothLEAdvertisementWatcher? signalWatcher;
        GattCharacteristic? control, clipboard, notifyPush;
        GattDeviceService? service;
        GattSession? session;
        BluetoothLEDevice? device;
        TypedEventHandler<BluetoothLEDevice, object>? connHandler;
        TypedEventHandler<GattSession, object>? pduHandler;

        lock (_stateLock)
        {
            signalWatcher = _signalWatcher;
            _signalWatcher = null;
            if (!preserveGate) _gate = new();
            _calibrator.Reset();
            CancelPhoneCheck();
            _unlockPeer = null;
            _signal = null;
            _lastRssiRequest = null;
            control = _controlChar; _controlChar = null;
            clipboard = _clipboardChar; _clipboardChar = null;
            notifyPush = _notifyPushChar; _notifyPushChar = null;
            service = _service; _service = null;
            session = _gattSession; _gattSession = null;
            device = _device; _device = null;
            connHandler = _connectionStatusHandler; _connectionStatusHandler = null;
            pduHandler = _maxPduSizeChangedHandler; _maxPduSizeChangedHandler = null;

            _noiseInitiator = null;
            _handshakeAwaitingFinished = false;
            _sendCipher = null;
            _receiveCipher = null;
            _nextMessageId = 0;
            _maxPduSize = BleGattProfile.DefaultAttMtu;
            _clipboardReassembler.Reset();
            _notifyPushReassembler.Reset();
        }

        try { signalWatcher?.Stop(); }
        catch (Exception ex) { Log($"RSSI watcher shutdown failed: {ex.Message}"); }

        if (session is not null && pduHandler is not null)
        {
            try { session.MaxPduSizeChanged -= pduHandler; } catch { }
        }
        if (device is not null && connHandler is not null)
        {
            try { device.ConnectionStatusChanged -= connHandler; } catch { }
        }
        try { service?.Dispose(); } catch { }
        try { session?.Dispose(); } catch { }
        try { device?.Dispose(); } catch { }
        _ = control; _ = clipboard; _ = notifyPush;
    }

    private void FailPendingWrites(Exception error)
    {
        List<PendingWrite> dropped = [];
        lock (_stateLock)
        {
            while (_writeQueue.Count > 0) dropped.Add(_writeQueue.Dequeue());
            if (_pendingClipboardWrites is { } pending)
            {
                dropped.AddRange(pending);
                _pendingClipboardWrites = null;
            }
        }
        foreach (var w in dropped) w.Completion?.TrySetException(error);
    }

    private bool IsTokenActive(ulong token)
    {
        lock (_stateLock) return _shouldRun && token == _sessionToken;
    }

    private void SetState(BleConnectionState next)
    {
        bool changed;
        lock (_stateLock)
        {
            changed = _state != next;
            if (changed)
            {
                var prev = _state;
                _state = next;
                Log($"State: {prev} -> {next}");
            }
        }
        if (changed) StateChanged?.Invoke(next);
    }

    private bool SetStateLocked(BleConnectionState next)
    {
        if (_state == next) return false;
        var prev = _state;
        _state = next;
        Log($"State: {prev} -> {next}");
        _ = Task.Run(() => StateChanged?.Invoke(next));
        return true;
    }

    internal void LogUnlock(string state) => Log("Auto-unlock: " + state);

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
        lock (_stateLock)
        {
            _disposed = true;
            _proximityTimer?.Dispose();
            _proximityTimer = null;
        }
        Stop();
        _writeSignal.Dispose();
    }
}
