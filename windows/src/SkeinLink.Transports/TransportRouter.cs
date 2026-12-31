using SkeinLink.Core.Protocol;
using SkeinLink.Core.Routing;
using SkeinLink.Core.Settings;

namespace SkeinLink.Transports;

public sealed class TransportRouter
{
    public static readonly TimeSpan DefaultFallbackLanSilenceThreshold = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan DefaultBleSidecarRevalidationThreshold = TimeSpan.FromSeconds(10);

    private readonly object _lock = new();
    private readonly Func<bool> _isLanConnected;
    private readonly Func<bool> _isUsbConnected;
    private readonly Func<bool> _isBleConnected;
    private readonly Func<bool> _isCloudConnected;
    private readonly Func<Message, CancellationToken, Task> _sendLanAsync;
    private readonly Func<Message, CancellationToken, Task> _sendUsbAsync;
    private readonly Func<Message, CancellationToken, Task> _sendBleAsync;
    private readonly Func<Message, CancellationToken, Task> _sendCloudAsync;
    private readonly Action<string> _disconnectStaleLan;
    private readonly Action<string> _requestBleReconnect;
    private readonly TimeSpan _fallbackLanSilenceThreshold;
    private readonly TimeSpan _bleSidecarRevalidationThreshold;

    private List<string> _priorityOrder = [.. TransportPriorityDefaults.DefaultOrder];
    private bool _cloudFallbackEnabled = true;
    private string? _activeTransportId;
    private string? _preferredBulkTransportId;
    private DateTimeOffset? _lastLanActivityUtc;
    private DateTimeOffset? _lastBleActivityUtc;

    public string? ActiveTransportId
    {
        get { lock (_lock) return _activeTransportId; }
    }

    public string? PreferredBulkTransportId
    {
        get { lock (_lock) return _preferredBulkTransportId; }
    }

    public bool HasBulkConnection => PreferredBulkTransportId is not null;

    public DateTimeOffset? LastLanActivityUtc
    {
        get { lock (_lock) return _lastLanActivityUtc; }
    }

    public DateTimeOffset? LastBleActivityUtc
    {
        get { lock (_lock) return _lastBleActivityUtc; }
    }

    public TransportRouter(
        Func<bool> isLanConnected,
        Func<bool> isUsbConnected,
        Func<bool> isBleConnected,
        Func<bool> isCloudConnected,
        Func<Message, CancellationToken, Task> sendLanAsync,
        Func<Message, CancellationToken, Task> sendUsbAsync,
        Func<Message, CancellationToken, Task> sendBleAsync,
        Func<Message, CancellationToken, Task> sendCloudAsync,
        Action<string> disconnectStaleLan,
        Action<string> requestBleReconnect,
        TimeSpan? fallbackLanSilenceThreshold = null,
        TimeSpan? bleSidecarRevalidationThreshold = null)
    {
        _isLanConnected = isLanConnected;
        _isUsbConnected = isUsbConnected;
        _isBleConnected = isBleConnected;
        _isCloudConnected = isCloudConnected;
        _sendLanAsync = sendLanAsync;
        _sendUsbAsync = sendUsbAsync;
        _sendBleAsync = sendBleAsync;
        _sendCloudAsync = sendCloudAsync;
        _disconnectStaleLan = disconnectStaleLan;
        _requestBleReconnect = requestBleReconnect;
        _fallbackLanSilenceThreshold = fallbackLanSilenceThreshold ?? DefaultFallbackLanSilenceThreshold;
        _bleSidecarRevalidationThreshold = bleSidecarRevalidationThreshold ?? DefaultBleSidecarRevalidationThreshold;
    }

    public void UpdatePolicy(IEnumerable<string>? priorityOrder, bool cloudFallbackEnabled)
    {
        lock (_lock)
        {
            _priorityOrder = TransportPriorityDefaults.Normalize(priorityOrder);
            _cloudFallbackEnabled = cloudFallbackEnabled;
        }
    }

    public void ClearActivity(string transportId)
    {
        lock (_lock)
        {
            if (transportId == TransportPriorityDefaults.Lan) _lastLanActivityUtc = null;
            else if (transportId == TransportPriorityDefaults.Ble) _lastBleActivityUtc = null;
        }
    }

    public void RecordActivity(string transportId, DateTimeOffset nowUtc)
    {
        lock (_lock)
        {
            if (transportId == TransportPriorityDefaults.Lan) _lastLanActivityUtc = nowUtc;
            else if (transportId == TransportPriorityDefaults.Ble) _lastBleActivityUtc = nowUtc;
        }
    }

    public void OnIncomingFrame(string sourceTransportId, DateTimeOffset nowUtc)
    {
        bool shouldDropLan = false;
        lock (_lock)
        {
            if (sourceTransportId == TransportPriorityDefaults.Lan)
            {
                _lastLanActivityUtc = nowUtc;
            }
            else if (sourceTransportId == TransportPriorityDefaults.Ble)
            {
                _lastBleActivityUtc = nowUtc;
            }

            if (_activeTransportId == TransportPriorityDefaults.Lan &&
                TransportRoutingPolicy.FallbackTrafficCanSupersedeLan(
                    sourceTransportId, _lastLanActivityUtc, nowUtc, _fallbackLanSilenceThreshold))
            {
                _lastLanActivityUtc = null;
                shouldDropLan = true;
            }
        }

        if (shouldDropLan)
        {
            _disconnectStaleLan($"Authenticated {sourceTransportId} traffic superseded stale LAN");
        }
    }

    public (string? PreviousActive, string? Active, bool ActiveChanged, bool BulkChanged) Refresh(DateTimeOffset? nowUtc = null)
    {
        var connected = new HashSet<string>(StringComparer.Ordinal);
        if (_isLanConnected()) connected.Add(TransportPriorityDefaults.Lan);
        if (_isUsbConnected()) connected.Add(TransportPriorityDefaults.Usb);
        if (_isBleConnected()) connected.Add(TransportPriorityDefaults.Ble);
        if (_isCloudConnected()) connected.Add(TransportPriorityDefaults.Cloud);

        string? previousActive;
        string? selected;
        string? previousBulk;
        string? selectedBulk;
        bool revalidateBle;
        var now = nowUtc ?? DateTimeOffset.UtcNow;

        lock (_lock)
        {
            previousActive = _activeTransportId;
            previousBulk = _preferredBulkTransportId;
            selected = TransportRoutingPolicy.SelectedTransportId(_priorityOrder, connected);
            selectedBulk = TransportRoutingPolicy.SelectedBulkTransportId(_priorityOrder, connected, _cloudFallbackEnabled);
            _activeTransportId = selected;
            _preferredBulkTransportId = selectedBulk;

            revalidateBle = TransportRoutingPolicy.ShouldRevalidateBleSidecar(
                previousActive, selected, _lastBleActivityUtc, now, _bleSidecarRevalidationThreshold);
            if (revalidateBle)
            {
                _lastBleActivityUtc = null;
            }
        }

        if (revalidateBle)
        {
            _requestBleReconnect("BLE became active after being silent; reconnecting");
        }

        return (previousActive, selected, previousActive != selected, (previousBulk is not null) != (selectedBulk is not null));
    }

    public Task SendLightAsync(Message message, CancellationToken ct = default)
    {
        string? target;
        lock (_lock) target = _activeTransportId;
        if (target is null)
            throw new InvalidOperationException("No connected transport is available.");

        if (target == TransportPriorityDefaults.Ble && !TransportRoutingPolicy.IsAllowedOverBle(message))
        {
            throw new InvalidOperationException(
                $"Message '{message.SerialName}' is forbidden over BLE.");
        }

        return SendOnAsync(target, message, ct);
    }

    public Task SendBulkControlAsync(Message message, CancellationToken ct = default)
    {
        string? target;
        lock (_lock) target = _preferredBulkTransportId;
        if (target is null)
            throw new InvalidOperationException("No bulk-capable transport (LAN/USB/Cloud) is connected.");

        return SendOnAsync(target, message, ct);
    }

    public Task SendOnAsync(string transportId, Message message, CancellationToken ct = default)
    {
        if (transportId == TransportPriorityDefaults.Ble && !TransportRoutingPolicy.IsAllowedOverBle(message))
            throw new InvalidOperationException($"Message '{message.SerialName}' is forbidden over BLE.");

        return transportId switch
        {
            TransportPriorityDefaults.Lan => _sendLanAsync(message, ct),
            TransportPriorityDefaults.Usb => _sendUsbAsync(message, ct),
            TransportPriorityDefaults.Ble => _sendBleAsync(message, ct),
            TransportPriorityDefaults.Cloud => _sendCloudAsync(message, ct),
            _ => throw new ArgumentException($"Unknown transport id: {transportId}", nameof(transportId))
        };
    }
}
