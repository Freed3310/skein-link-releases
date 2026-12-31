using SkeinLink.Core.Protocol;

namespace SkeinLink.Core.Control;

public sealed record RemoteScanCard(string RequestId, string Kind, string Format, string Value)
{
    public bool IsWebLink
    {
        get
        {
            if (!Uri.TryCreate(Value, UriKind.Absolute, out var uri)) return false;
            return uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
                   uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase);
        }
    }

    public string MaskedCardNumber
    {
        get
        {
            if (Value.Length <= 4) return Value;
            return new string('•', Value.Length - 4) + Value[^4..];
        }
    }
}

public enum RemoteScanErrorKind
{
    None,
    Expired,
    CardNumberUnavailable,
    NfcReadFailed,
    ScanFailed,
    InvalidResult
}

public sealed class RemoteScanCoordinator
{
    public const long DefaultTimeoutMs = 60_000;
    public const int MaxValueLength = 16 * 1_024;

    private readonly object _lock = new();
    private string? _pendingRequestId;
    private long _pendingExpiresAt;

    public bool IsPending
    {
        get
        {
            lock (_lock) return _pendingRequestId is not null;
        }
    }

    public string? PendingRequestId
    {
        get
        {
            lock (_lock) return _pendingRequestId;
        }
    }

    public event Action<bool>? PendingChanged;
    public event Action<RemoteScanCard?>? CardChanged;
    public event Action<RemoteScanErrorKind>? ErrorOccurred;

    public Message.RemoteScanRequest CreateRequest(long nowMs, string? requestId = null)
    {
        var id = string.IsNullOrEmpty(requestId) ? Guid.NewGuid().ToString() : requestId;
        var expiresAt = nowMs + DefaultTimeoutMs;
        lock (_lock)
        {
            _pendingRequestId = id;
            _pendingExpiresAt = expiresAt;
        }
        CardChanged?.Invoke(null);
        PendingChanged?.Invoke(true);
        return new Message.RemoteScanRequest(id, expiresAt, Mode: "code");
    }

    public bool ExpireIfMatch(string requestId)
    {
        bool expired = false;
        lock (_lock)
        {
            if (_pendingRequestId == requestId)
            {
                _pendingRequestId = null;
                _pendingExpiresAt = 0;
                expired = true;
            }
        }
        if (expired)
        {
            PendingChanged?.Invoke(false);
            ErrorOccurred?.Invoke(RemoteScanErrorKind.Expired);
        }
        return expired;
    }

    public void Cancel()
    {
        bool wasPending;
        lock (_lock)
        {
            wasPending = _pendingRequestId is not null;
            _pendingRequestId = null;
            _pendingExpiresAt = 0;
        }
        if (wasPending)
        {
            PendingChanged?.Invoke(false);
        }
    }

    public void Reset()
    {
        bool wasPending;
        lock (_lock)
        {
            wasPending = _pendingRequestId is not null;
            _pendingRequestId = null;
            _pendingExpiresAt = 0;
        }
        CardChanged?.Invoke(null);
        if (wasPending)
        {
            PendingChanged?.Invoke(false);
        }
    }

    public (bool Handled, RemoteScanCard? Card, RemoteScanErrorKind Error) AcceptResult(
        string requestId,
        string kind,
        string format,
        string value,
        string? error,
        long nowMs)
    {
        lock (_lock)
        {
            if (_pendingRequestId is null || requestId != _pendingRequestId || nowMs > _pendingExpiresAt)
            {
                return (false, null, RemoteScanErrorKind.None);
            }
            _pendingRequestId = null;
            _pendingExpiresAt = 0;
        }

        PendingChanged?.Invoke(false);

        if (!string.IsNullOrEmpty(error))
        {
            var errKind = error switch
            {
                "card_number_unavailable" => RemoteScanErrorKind.CardNumberUnavailable,
                "nfc_read_failed" => RemoteScanErrorKind.NfcReadFailed,
                _ => RemoteScanErrorKind.ScanFailed
            };
            ErrorOccurred?.Invoke(errKind);
            return (true, null, errKind);
        }

        if (kind == "card_pan" && (value.Length is < 12 or > 19 || !IsAllAsciiDigits(value)))
        {
            ErrorOccurred?.Invoke(RemoteScanErrorKind.InvalidResult);
            return (true, null, RemoteScanErrorKind.InvalidResult);
        }

        if (string.IsNullOrEmpty(value) || value.Length > MaxValueLength)
        {
            ErrorOccurred?.Invoke(RemoteScanErrorKind.InvalidResult);
            return (true, null, RemoteScanErrorKind.InvalidResult);
        }

        var card = new RemoteScanCard(requestId, kind, format, value);
        CardChanged?.Invoke(card);
        return (true, card, RemoteScanErrorKind.None);
    }

    private static bool IsAllAsciiDigits(string value)
    {
        foreach (char c in value)
        {
            if (c is < '0' or > '9') return false;
        }
        return true;
    }
}
