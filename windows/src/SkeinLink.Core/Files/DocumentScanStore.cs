using SkeinLink.Core.Protocol;

namespace SkeinLink.Core.Files;

public enum DocumentScanPhase
{
    Idle,
    Waiting,
    Receiving,
    Ready,
    Failed
}

public sealed class DocumentScanStore : IDisposable
{
    public const long RequestTtlMs = 600_000;

    private readonly object _lock = new();
    private readonly FileTransferStore _transfers;
    private readonly Func<string, bool> _validatePdf;
    private readonly Func<DateTimeOffset> _utcNow;
    private CancellationTokenSource? _timeoutCts;

    private DocumentScanPhase _phase = DocumentScanPhase.Idle;
    private string? _requestId;
    private long _deadlineMs;
    private string? _filePath;
    private string? _error;
    private double _progress;

    public event Action? StateChanged;

    public DocumentScanStore(
        FileTransferStore transfers,
        Func<string, bool>? validatePdf = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _transfers = transfers;
        _validatePdf = validatePdf ?? MediaFileValidator.IsValidPdfFile;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _transfers.Changed += OnTransfersChanged;
    }

    public DocumentScanPhase Phase { get { lock (_lock) return _phase; } }
    public string? RequestId { get { lock (_lock) return _requestId; } }
    public string? FilePath { get { lock (_lock) return _filePath; } }
    public string? Error { get { lock (_lock) return _error; } }
    public double Progress { get { lock (_lock) return _progress; } }
    public bool IsActive { get { lock (_lock) return _phase is DocumentScanPhase.Waiting or DocumentScanPhase.Receiving; } }

    public Message.RemoteScanRequest? Begin(long? nowMs = null)
    {
        Message.RemoteScanRequest req;
        CancellationTokenSource cts;
        string id;
        lock (_lock)
        {
            if (_phase is DocumentScanPhase.Waiting or DocumentScanPhase.Receiving) return null;
            CancelTimeoutLocked();
            id = Guid.NewGuid().ToString("D").ToLowerInvariant();
            long now = nowMs ?? _utcNow().ToUnixTimeMilliseconds();
            _requestId = id;
            _deadlineMs = now + RequestTtlMs;
            _filePath = null;
            _error = null;
            _progress = 0;
            _phase = DocumentScanPhase.Waiting;
            cts = new CancellationTokenSource();
            _timeoutCts = cts;
            req = new Message.RemoteScanRequest(id, _deadlineMs, "document");
        }

        _ = WatchTimeoutAsync(id, cts.Token);
        RaiseStateChanged();
        return req;
    }

    public bool AcceptResult(
        string requestId,
        string kind,
        string format,
        string value,
        string? error,
        long? nowMs = null)
    {
        bool shouldReceive = false;
        lock (_lock)
        {
            if (requestId != _requestId || _phase is not (DocumentScanPhase.Waiting or DocumentScanPhase.Receiving))
                return false;

            long now = nowMs ?? _utcNow().ToUnixTimeMilliseconds();
            if (now > _deadlineMs)
            {
                FailLocked("expired");
                shouldReceive = false;
            }
            else if (!string.IsNullOrEmpty(error))
            {
                switch (error)
                {
                    case "cancelled":
                        ResetLocked();
                        break;
                    case "expired":
                        FailLocked("expired");
                        break;
                    case "peer_changed":
                        FailLocked("peer_changed");
                        break;
                    default:
                        FailLocked("scan_failed");
                        break;
                }
            }
            else if (kind == "document" && format == "PDF" && value == requestId)
            {
                _phase = DocumentScanPhase.Receiving;
                shouldReceive = true;
            }
            else
            {
                FailLocked("scan_failed");
            }
        }

        if (shouldReceive) EvaluateTransfers();
        RaiseStateChanged();
        return true;
    }

    public string? Cancel()
    {
        string? id;
        lock (_lock)
        {
            if (_phase is not (DocumentScanPhase.Waiting or DocumentScanPhase.Receiving)) return null;
            id = _requestId;
            ResetLocked();
        }
        RaiseStateChanged();
        return id;
    }

    public void Reset()
    {
        lock (_lock) ResetLocked();
        RaiseStateChanged();
    }

    public void ShowConnectionRequired()
    {
        lock (_lock)
        {
            if (_phase is DocumentScanPhase.Waiting or DocumentScanPhase.Receiving) return;
            FailLocked("connection_required");
        }
        RaiseStateChanged();
    }

    public void ExpireIfDue(long? nowMs = null)
    {
        bool changed = false;
        lock (_lock)
        {
            if (_phase is not (DocumentScanPhase.Waiting or DocumentScanPhase.Receiving)) return;
            long now = nowMs ?? _utcNow().ToUnixTimeMilliseconds();
            if (now > _deadlineMs)
            {
                FailLocked("expired");
                changed = true;
            }
        }
        if (changed) RaiseStateChanged();
    }

    private void OnTransfersChanged() => EvaluateTransfers();

    private void EvaluateTransfers()
    {
        bool changed = false;
        lock (_lock)
        {
            if (_phase is not (DocumentScanPhase.Waiting or DocumentScanPhase.Receiving) || _requestId is null)
                return;

            var item = _transfers.Items.FirstOrDefault(i =>
                i.Id == _requestId && i.Direction == FileTransferDirection.Received);
            if (item is null) return;

            if (!string.Equals(item.MimeType, "application/pdf", StringComparison.OrdinalIgnoreCase))
            {
                FailLocked("invalid_pdf");
                changed = true;
            }
            else if (_phase == DocumentScanPhase.Waiting && _utcNow().ToUnixTimeMilliseconds() > _deadlineMs)
            {
                FailLocked("expired");
                changed = true;
            }
            else
            {
                _phase = DocumentScanPhase.Receiving;
                _progress = item.Progress;
                changed = true;

                switch (item.State)
                {
                    case FileTransferState.Completed:
                        if (!string.IsNullOrEmpty(item.LocalPath) && _validatePdf(item.LocalPath))
                        {
                            _filePath = item.LocalPath;
                            FinishLocked(DocumentScanPhase.Ready);
                        }
                        else
                        {
                            FailLocked("invalid_pdf");
                        }
                        break;
                    case FileTransferState.Cancelled:
                        ResetLocked();
                        break;
                    case FileTransferState.Failed:
                        FailLocked("transfer_failed");
                        break;
                }
            }
        }
        if (changed) RaiseStateChanged();
    }

    private async Task WatchTimeoutAsync(string id, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(RequestTtlMs), token);
            bool changed = false;
            lock (_lock)
            {
                if (_requestId == id && _phase is DocumentScanPhase.Waiting or DocumentScanPhase.Receiving)
                {
                    FailLocked("expired");
                    changed = true;
                }
            }
            if (changed) RaiseStateChanged();
        }
        catch (OperationCanceledException) { }
    }

    private void FailLocked(string code)
    {
        _error = code;
        FinishLocked(DocumentScanPhase.Failed);
    }

    private void FinishLocked(DocumentScanPhase phase)
    {
        CancelTimeoutLocked();
        _requestId = null;
        _phase = phase;
    }

    private void ResetLocked()
    {
        CancelTimeoutLocked();
        _requestId = null;
        _filePath = null;
        _error = null;
        _progress = 0;
        _phase = DocumentScanPhase.Idle;
    }

    private void CancelTimeoutLocked()
    {
        if (_timeoutCts is not null)
        {
            _timeoutCts.Cancel();
            _timeoutCts.Dispose();
            _timeoutCts = null;
        }
    }

    private void RaiseStateChanged() => StateChanged?.Invoke();

    public void Dispose()
    {
        _transfers.Changed -= OnTransfersChanged;
        lock (_lock) CancelTimeoutLocked();
    }
}
