namespace SkeinLink.Core.Protocol;

public sealed record PairingPayload
{
    private const int MaxStringFieldLength = 128;

    public int ProtocolVersion { get; }
    public string MacDeviceId { get; }
    public string MacName { get; }
    public string MacHost { get; }
    public int MacPort { get; }
    public string MacCertFingerprint { get; }
    public string PairingNonce { get; }
    public long ExpiresAt { get; }
    public string? MacBleStaticKey { get; }
    public string? PeerPlatform { get; }

    public PairingPayload(
        int protocolVersion,
        string macDeviceId,
        string macName,
        string macHost,
        int macPort,
        string macCertFingerprint,
        string pairingNonce,
        long expiresAt,
        string? macBleStaticKey = null,
        string? peerPlatform = null)
    {
        if (protocolVersion <= 0)
            throw new ProtocolException("protocolVersion must be positive");
        if (string.IsNullOrEmpty(macDeviceId) || macDeviceId.Length > MaxStringFieldLength)
            throw new ProtocolException($"macDeviceId must be non-blank and at most {MaxStringFieldLength} chars");
        if (string.IsNullOrEmpty(macName) || macName.Length > MaxStringFieldLength)
            throw new ProtocolException($"macName must be non-blank and at most {MaxStringFieldLength} chars");
        if (string.IsNullOrEmpty(macHost) || macHost.Length > MaxStringFieldLength)
            throw new ProtocolException($"macHost must be non-blank and at most {MaxStringFieldLength} chars");
        if (macPort is < 1 or > 65535)
            throw new ProtocolException($"macPort must be a valid TCP port (1..65535), was {macPort}");
        if (!HexColon.TryDecode(macCertFingerprint, out var fpBytes) || fpBytes.Length != Fingerprint.FingerprintSizeBytes)
            throw new ProtocolException($"macCertFingerprint must be a valid {Fingerprint.FingerprintSizeBytes}-byte hex fingerprint");
        if (!HexColon.TryDecode(pairingNonce, out var nonceBytes) || nonceBytes.Length != Fingerprint.PairingNonceSizeBytes)
            throw new ProtocolException($"pairingNonce must be a valid {Fingerprint.PairingNonceSizeBytes}-byte hex nonce");
        if (expiresAt <= 0)
            throw new ProtocolException($"expiresAt must be a positive epoch-millis timestamp, was {expiresAt}");
        if (macBleStaticKey is not null &&
            (!HexColon.TryDecode(macBleStaticKey, out var bleBytes) || bleBytes.Length != Fingerprint.BleKeySizeBytes))
            throw new ProtocolException($"macBleStaticKey must be a valid {Fingerprint.BleKeySizeBytes}-byte hex key");
        if (peerPlatform is not null && (string.IsNullOrWhiteSpace(peerPlatform) || peerPlatform.Length > MaxStringFieldLength))
            throw new ProtocolException($"peerPlatform must be non-blank and at most {MaxStringFieldLength} chars");

        ProtocolVersion = protocolVersion;
        MacDeviceId = macDeviceId;
        MacName = macName;
        MacHost = macHost;
        MacPort = macPort;
        MacCertFingerprint = macCertFingerprint;
        PairingNonce = pairingNonce;
        ExpiresAt = expiresAt;
        MacBleStaticKey = macBleStaticKey;
        PeerPlatform = peerPlatform;
    }

    public bool IsExpired(long? nowMillis = null) =>
        (nowMillis ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) >= ExpiresAt;

    public CborValue ToCbor()
    {
        var fields = new List<(string, CborValue)>
        {
            ("protocolVersion", new CborValue.Uint((ulong)ProtocolVersion)),
            ("macDeviceId", new CborValue.Text(MacDeviceId)),
            ("macName", new CborValue.Text(MacName)),
            ("macHost", new CborValue.Text(MacHost)),
            ("macPort", new CborValue.Uint((ulong)MacPort)),
            ("macCertFingerprint", new CborValue.Text(MacCertFingerprint)),
            ("pairingNonce", new CborValue.Text(PairingNonce)),
            ("expiresAt", new CborValue.Uint((ulong)ExpiresAt)),
        };
        if (MacBleStaticKey is not null)
        {
            fields.Add(("macBleStaticKey", new CborValue.Text(MacBleStaticKey)));
        }
        if (PeerPlatform is not null)
        {
            fields.Add(("peerPlatform", new CborValue.Text(PeerPlatform)));
        }
        return CborValue.MakeMap(fields);
    }

    public byte[] Encode() => Cbor.Encode(ToCbor());

    public static PairingPayload Decode(ReadOnlySpan<byte> data)
    {
        var value = Cbor.Decode(data);
        var protocolVersionRaw = value.Field("protocolVersion")?.AsUint();
        var macDeviceId = value.Field("macDeviceId")?.AsText();
        var macName = value.Field("macName")?.AsText();
        var macHost = value.Field("macHost")?.AsText();
        var macPortRaw = value.Field("macPort")?.AsUint();
        var macCertFingerprint = value.Field("macCertFingerprint")?.AsText();
        var pairingNonce = value.Field("pairingNonce")?.AsText();
        var expiresAtRaw = value.Field("expiresAt")?.AsUint();

        if (protocolVersionRaw is null || macDeviceId is null || macName is null ||
            macHost is null || macPortRaw is null || macCertFingerprint is null ||
            pairingNonce is null || expiresAtRaw is null)
        {
            throw new ProtocolException("missing or wrong-typed field in decoded PairingPayload CBOR");
        }

        if (protocolVersionRaw.Value > int.MaxValue || macPortRaw.Value > int.MaxValue || expiresAtRaw.Value > long.MaxValue)
        {
            throw new ProtocolException("integer field is out of range in PairingPayload");
        }

        var payload = new PairingPayload(
            protocolVersion: (int)protocolVersionRaw.Value,
            macDeviceId: macDeviceId,
            macName: macName,
            macHost: macHost,
            macPort: (int)macPortRaw.Value,
            macCertFingerprint: macCertFingerprint,
            pairingNonce: pairingNonce,
            expiresAt: (long)expiresAtRaw.Value,
            macBleStaticKey: value.Field("macBleStaticKey")?.AsText(),
            peerPlatform: value.Field("peerPlatform")?.AsText());

        if (payload.ProtocolVersion != ProtocolConstants.CurrentPairingProtocolVersion)
        {
            throw new UnsupportedProtocolVersionException(payload.ProtocolVersion, ProtocolConstants.CurrentPairingProtocolVersion);
        }

        return payload;
    }
}
