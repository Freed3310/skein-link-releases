namespace SkeinLink.Transports.Ble;

public sealed partial class WindowsBleTransport
{
    private Guid _unlockSession;
    private byte[]? _unlockPeer;
    private TaskCompletionSource<byte[]>? _reply;

    private bool CurrentPeer() => _shouldRun && !_disposed && _state == BleConnectionState.Connected &&
        _unlockPeer is { Length: 32 } && _unlockPeer.AsSpan().SequenceEqual(_getExpectedRemoteStaticKey());

    private void CancelPhoneCheck()
    {
        _reply?.TrySetCanceled();
        _reply = null;
    }

    public async Task<bool> ConfirmPhoneAsync(AutoUnlockCycle cycle, Func<UnlockTarget?> current,
        CancellationToken cancellationToken, bool allowScreenOff = false)
    {
        var pending = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        Guid session;
        try
        {
            lock (_stateLock)
            {
                if (!CurrentPeer() || _reply != null || limit.IsCancellationRequested) return false;
                session = _unlockSession;
                var nonce = cycle.Observe(current(), session, _gate.Read(DateTimeOffset.UtcNow));
                if (nonce == null) return false;
                _reply = pending;
                byte[] request = [.. "SLUNLK1?"u8, .. Convert.FromHexString(nonce)];
                if (allowScreenOff) request[6] = (byte)'2';
                var writes = BuildEncryptedWrites(request, out _, attachCompletion: false);
                if (writes == null) return false;
                LogUnlock("request queued");
                EnqueueWrites(writes);
            }
            var frame = await pending.Task.WaitAsync(limit.Token).ConfigureAwait(false);
            lock (_stateLock)
            {
                return _reply == pending && session == _unlockSession && CurrentPeer() &&
                    !limit.IsCancellationRequested && frame[6] == (allowScreenOff ? (byte)'2' : (byte)'1') &&
                    frame[7] == (byte)'!' && current() is { } target &&
                    cycle.AcceptAuthenticatedReply(target, session, _gate.Read(DateTimeOffset.UtcNow),
                        Convert.ToHexString(frame, 8, 32));
            }
        }
        catch (OperationCanceledException) { return false; }
        finally
        {
            lock (_stateLock) if (_reply == pending) _reply = null;
        }
    }

    private bool ReceivePhoneReply(byte[] frame)
    {
        if (frame.Length != 40 || !(frame.AsSpan().StartsWith("SLUNLK1!"u8) ||
            frame.AsSpan().StartsWith("SLUNLK1-"u8) || frame.AsSpan().StartsWith("SLUNLK2!"u8) ||
            frame.AsSpan().StartsWith("SLUNLK2-"u8))) return false;
        if (_reply != null && CurrentPeer())
        {
            Log(frame[7] == (byte)'!' ? "Phone availability reply" : "Phone unavailable reply");
            _reply.TrySetResult(frame);
        }
        return true;
    }
}
