using System.Buffers.Binary;
using SkeinLink.Core.Protocol;

namespace SkeinLink.Core.Pairing;

public sealed record PreparedAndroidEnrollment
{
    public byte[] Nonce { get; }
    public byte[] FingerprintBytes { get; }
    public byte[] StaticKey { get; }

    public PreparedAndroidEnrollment(byte[] nonce, byte[] fingerprintBytes, byte[] staticKey)
    {
        if (nonce.Length != 32 || fingerprintBytes.Length != 32 || staticKey.Length != 32)
            throw new ArgumentException("PreparedAndroidEnrollment fields must each be 32 bytes.");
        Nonce = (byte[])nonce.Clone();
        FingerprintBytes = (byte[])fingerprintBytes.Clone();
        StaticKey = (byte[])staticKey.Clone();
    }

    public bool Equals(PreparedAndroidEnrollment? other) =>
        other is not null &&
        Nonce.AsSpan().SequenceEqual(other.Nonce) &&
        FingerprintBytes.AsSpan().SequenceEqual(other.FingerprintBytes) &&
        StaticKey.AsSpan().SequenceEqual(other.StaticKey);

    public override int GetHashCode() =>
        HashCode.Combine(
            Nonce[0], Nonce[1],
            FingerprintBytes[0], FingerprintBytes[1],
            StaticKey[0], StaticKey[1]);

    public byte[] ToBytes()
    {
        var data = new byte[96];
        Nonce.CopyTo(data.AsSpan(0, 32));
        FingerprintBytes.CopyTo(data.AsSpan(32, 32));
        StaticKey.CopyTo(data.AsSpan(64, 32));
        return data;
    }

    public static PreparedAndroidEnrollment? TryFromBytes(ReadOnlySpan<byte> data)
    {
        if (data.Length != 96) return null;
        return new PreparedAndroidEnrollment(
            data.Slice(0, 32).ToArray(),
            data.Slice(32, 32).ToArray(),
            data.Slice(64, 32).ToArray());
    }
}

public sealed class EnrollmentStore
{
    private readonly object _lock = new();
    private readonly string _fingerprintPath;
    private readonly string _preparationPath;
    private readonly string _bleKeyPath;

    private byte[]? _storedFingerprint;
    private PreparedAndroidEnrollment? _storedPreparation;
    private ulong _selectionRevision;
    private byte[]? _storedBleKey;
    private bool _featureConnectionAvailable;

    public EnrollmentStore(string directory)
    {
        Directory.CreateDirectory(directory);
        _fingerprintPath = Path.Combine(directory, "android-tls-fingerprint.bin");
        _preparationPath = Path.Combine(directory, "android-enrollment-prepared-v1.bin");
        _bleKeyPath = Path.Combine(directory, "android-ble-key.bin");

        if (File.Exists(_fingerprintPath))
        {
            var bytes = File.ReadAllBytes(_fingerprintPath);
            if (bytes.Length != Fingerprint.FingerprintSizeBytes)
                throw new InvalidDataException("Stored enrollment fingerprint has an invalid length.");
            _storedFingerprint = bytes;
        }

        if (File.Exists(_preparationPath))
        {
            var bytes = File.ReadAllBytes(_preparationPath);
            if (bytes.Length != 104 || _storedFingerprint is not null)
                throw new InvalidDataException("Stored enrollment preparation record is corrupt.");
            var preparation = PreparedAndroidEnrollment.TryFromBytes(bytes.AsSpan(0, 96))
                ?? throw new InvalidDataException("Stored enrollment preparation payload is invalid.");
            _storedPreparation = preparation;
            _selectionRevision = BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(96, 8));
        }

        if (File.Exists(_bleKeyPath))
        {
            var bytes = File.ReadAllBytes(_bleKeyPath);
            if (bytes.Length != Fingerprint.BleKeySizeBytes)
                throw new InvalidDataException("Stored Android BLE key has an invalid length.");
            _storedBleKey = bytes;
        }
    }

    public byte[]? PinnedFingerprint
    {
        get
        {
            lock (_lock)
            {
                var fp = _storedFingerprint ?? (_selectionRevision > 0 ? _storedPreparation?.FingerprintBytes : null);
                return fp is null ? null : (byte[])fp.Clone();
            }
        }
    }

    public PreparedAndroidEnrollment? Prepared
    {
        get
        {
            lock (_lock)
            {
                return _storedPreparation;
            }
        }
    }

    public ulong SelectionRevision
    {
        get
        {
            lock (_lock)
            {
                return _selectionRevision;
            }
        }
    }

    public byte[]? AndroidBleStaticKey
    {
        get
        {
            lock (_lock)
            {
                return _storedBleKey is null ? null : (byte[])_storedBleKey.Clone();
            }
        }
    }

    public bool IsPaired
    {
        get
        {
            lock (_lock)
            {
                return _storedFingerprint is not null || (_selectionRevision > 0 && _storedPreparation is not null);
            }
        }
    }

    public bool Allows(ReadOnlySpan<byte> fingerprint)
    {
        lock (_lock)
        {
            var expected = _storedFingerprint ?? _storedPreparation?.FingerprintBytes;
            return expected is null || expected.AsSpan().SequenceEqual(fingerprint);
        }
    }

    public bool AllowsFeature(ReadOnlySpan<byte> fingerprint)
    {
        lock (_lock)
        {
            if (!_featureConnectionAvailable) return false;
            if (_storedFingerprint is not null) return _storedFingerprint.AsSpan().SequenceEqual(fingerprint);
            return _selectionRevision > 0 && _storedPreparation is not null &&
                   _storedPreparation.FingerprintBytes.AsSpan().SequenceEqual(fingerprint);
        }
    }

    public void SetFeatureConnectionAvailable(bool available)
    {
        lock (_lock)
        {
            _featureConnectionAvailable = available;
        }
    }

    public bool AuthorizesRevocation(ReadOnlySpan<byte> fingerprint, ReadOnlySpan<byte> nonce, bool hasNonce)
    {
        lock (_lock)
        {
            if (_storedPreparation is not null)
            {
                return hasNonce &&
                       _storedPreparation.FingerprintBytes.AsSpan().SequenceEqual(fingerprint) &&
                       _storedPreparation.Nonce.AsSpan().SequenceEqual(nonce);
            }

            return !hasNonce && _storedFingerprint is not null &&
                   _storedFingerprint.AsSpan().SequenceEqual(fingerprint);
        }
    }

    public void Prepare(PreparedAndroidEnrollment value)
    {
        lock (_lock)
        {
            if (_storedFingerprint is not null || _selectionRevision > 0 ||
                (_storedPreparation is not null && !_storedPreparation.Equals(value)))
            {
                throw new InvalidOperationException("Cannot overwrite an existing enrollment with a different preparation.");
            }
            PersistPreparation(value, 0);
            _storedPreparation = value;
        }
    }

    public void AbortPreparation(PreparedAndroidEnrollment value)
    {
        lock (_lock)
        {
            if (_storedFingerprint is not null || _selectionRevision > 0 ||
                _storedPreparation is null || !_storedPreparation.Equals(value))
            {
                return;
            }
            TryDelete(_preparationPath);
            _storedPreparation = null;
        }
    }

    public bool Activate(PreparedAndroidEnrollment value, ulong revision)
    {
        lock (_lock)
        {
            if (_storedPreparation is null || !_storedPreparation.Equals(value) || revision == 0 || revision < _selectionRevision)
            {
                return false;
            }
            if (_storedBleKey is not null && !_storedBleKey.AsSpan().SequenceEqual(value.StaticKey))
            {
                return false;
            }

            if (revision > _selectionRevision)
            {
                PersistPreparation(value, revision);
                _selectionRevision = revision;
            }
            if (_storedBleKey is null)
            {
                WriteAtomic(_bleKeyPath, value.StaticKey);
                _storedBleKey = (byte[])value.StaticKey.Clone();
            }
            return true;
        }
    }

    public void SaveAndroidBleKeyIfUnset(ReadOnlySpan<byte> key)
    {
        if (key.Length != Fingerprint.BleKeySizeBytes) return;
        lock (_lock)
        {
            if (_storedBleKey is not null) return;
            var copy = key.ToArray();
            WriteAtomic(_bleKeyPath, copy);
            _storedBleKey = copy;
        }
    }

    public void Enroll(ReadOnlySpan<byte> fingerprint)
    {
        if (fingerprint.Length != Fingerprint.FingerprintSizeBytes)
            throw new ArgumentException("Invalid fingerprint length.", nameof(fingerprint));
        lock (_lock)
        {
            if (_storedPreparation is not null)
                throw new InvalidOperationException("Cannot directly enroll while a staged preparation exists.");
            var copy = fingerprint.ToArray();
            WriteAtomic(_fingerprintPath, copy);
            _storedFingerprint = copy;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            TryDelete(_preparationPath);
            TryDelete(_fingerprintPath);
            TryDelete(_bleKeyPath);
            _storedFingerprint = null;
            _storedPreparation = null;
            _selectionRevision = 0;
            _storedBleKey = null;
            _featureConnectionAvailable = false;
        }
    }

    private void PersistPreparation(PreparedAndroidEnrollment value, ulong revision)
    {
        var buffer = new byte[104];
        value.ToBytes().CopyTo(buffer.AsSpan(0, 96));
        BinaryPrimitives.WriteUInt64BigEndian(buffer.AsSpan(96, 8), revision);
        WriteAtomic(_preparationPath, buffer);
    }

    private static void WriteAtomic(string path, byte[] data)
    {
        string tmp = path + ".tmp";
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, path, overwrite: true);
    }

    private static void TryDelete(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }
}
