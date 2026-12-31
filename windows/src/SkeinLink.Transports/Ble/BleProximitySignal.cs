using System.Security.Cryptography;

namespace SkeinLink.Transports.Ble;

public sealed class BleProximitySignal
{
    private static readonly TimeSpan Freshness = TimeSpan.FromSeconds(5);
    private DateTimeOffset? _sampleTime;
    private int _dbm;

    public Guid Tag { get; }

    public BleProximitySignal(byte[] handshakeHash)
    {
        byte[] data = [.. "SkeinLink/BLE/RSSI/v1"u8, .. handshakeHash];
        Tag = new Guid(SHA256.HashData(data).AsSpan(0, 16), bigEndian: true);
    }

    public bool Observe(DateTimeOffset sampleTime, int dbm, DateTimeOffset now)
    {
        if (sampleTime <= _sampleTime || sampleTime > now || now - sampleTime > Freshness ||
            dbm is < -127 or > 20) return false;
        _sampleTime = sampleTime;
        _dbm = dbm;
        return true;
    }

    public void Clear() => _sampleTime = null;

    public int? Read(DateTimeOffset now) =>
        _sampleTime is { } time && time <= now && now - time <= Freshness ? _dbm : null;
}
