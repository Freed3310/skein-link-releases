namespace SkeinLink.Transports.Ble;

public sealed record UnlockTarget(string Sid, int SessionId, string PeerId, long PairGeneration);

public sealed class AutoUnlockCycle(UnlockTarget target, bool lockedAfterDeparture, TimeProvider clock)
{
    private readonly object _sync = new();
    private bool _departed = lockedAfterDeparture;
    private bool _closed;
    private string? _nonce;
    private Guid _connection;
    private long _sent;

    public string? Observe(UnlockTarget? current, Guid connection, ProximityStatus status, bool measuredDeparture = false)
    {
        lock (_sync)
        {
            if (_closed) return null;
            if (current != target || connection == Guid.Empty)
            {
                _closed = true;
                return null;
            }
            if (_nonce != null)
            {
                if (connection != _connection || !status.UnlockZone) _closed = true;
                return null;
            }
            if (measuredDeparture && status.Phase == ProximityPhase.Away) _departed = true;
            if (!_departed || status.Phase != ProximityPhase.Nearby || !status.UnlockZone)
                return null;

            _connection = connection;
            _sent = clock.GetTimestamp();
            return _nonce = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        }
    }

    public bool AcceptAuthenticatedReply(UnlockTarget current, Guid connection, ProximityStatus fresh, string nonce)
    {
        lock (_sync)
        {
            if (_closed || _nonce == null) return false;
            _closed = true;
            return current == target && connection == _connection && nonce == _nonce &&
                fresh.Phase == ProximityPhase.Nearby && fresh.UnlockZone &&
                clock.GetElapsedTime(_sent) < TimeSpan.FromSeconds(5);
        }
    }
}
