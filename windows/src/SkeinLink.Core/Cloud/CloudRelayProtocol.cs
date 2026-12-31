using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using SkeinLink.Core.Crypto;
using SkeinLink.Core.Protocol;

namespace SkeinLink.Core.Cloud;

public sealed record CloudRelayEndpoint(string Host, ushort Port);

public sealed record CloudRelayCredential(byte[] ChannelId, byte[] Proof)
{
    public bool Equals(CloudRelayCredential? other) =>
        other is not null &&
        ChannelId.AsSpan().SequenceEqual(other.ChannelId) &&
        Proof.AsSpan().SequenceEqual(other.Proof);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.AddBytes(ChannelId);
        hash.AddBytes(Proof);
        return hash.ToHashCode();
    }
}

public sealed record RelaySetting(string Address, long UpdatedAt)
{
    public static RelaySetting? Receive(string? address, long? updatedAt, RelaySetting? current)
    {
        if (address is null || !updatedAt.HasValue || updatedAt.Value <= 0 || updatedAt.Value == long.MaxValue)
            return null;

        var normalized = CloudRelayConfiguration.NormalizedAddress(address);
        if (normalized is null) return null;

        if (current is not null)
        {
            if (updatedAt.Value < current.UpdatedAt) return null;
            if (updatedAt.Value == current.UpdatedAt &&
                string.CompareOrdinal(normalized, current.Address) <= 0)
            {
                return null;
            }
        }

        return new RelaySetting(normalized, updatedAt.Value);
    }
}

public static partial class CloudRelayConfiguration
{
    [GeneratedRegex("^[A-Za-z0-9]+(?:[-.][A-Za-z0-9]+)*$")]
    private static partial Regex HostPattern();

    public static string? NormalizedAddress(string? value)
    {
        if (value is null) return null;
        var address = value.Trim();
        if (address.Length == 0) return string.Empty;

        var parts = address.Split(':');
        if (parts.Length is < 1 or > 2) return null;

        var host = parts[0];
        if (host.Length == 0 || host.Length > 253 || !HostPattern().IsMatch(host))
            return null;

        ushort port;
        if (parts.Length == 2)
        {
            var portText = parts[1];
            if (portText.Length == 0) return null;
            for (int i = 0; i < portText.Length; i++)
            {
                if (portText[i] < '0' || portText[i] > '9') return null;
            }
            if (!ushort.TryParse(portText, out port) || port == 0) return null;
        }
        else
        {
            port = ProtocolConstants.DefaultCloudRelayPort;
        }

        return $"{host.ToLowerInvariant()}:{port}";
    }

    public static CloudRelayEndpoint? TryParseEndpoint(string? address)
    {
        if (string.IsNullOrEmpty(address)) return null;
        int colon = address.LastIndexOf(':');
        if (colon <= 0 || colon >= address.Length - 1) return null;
        if (!ushort.TryParse(address.AsSpan(colon + 1), out ushort port) || port == 0) return null;
        var host = address[..colon];
        return new CloudRelayEndpoint(host, port);
    }
}

public sealed class CloudRelayProtocolException : Exception
{
    public CloudRelayProtocolException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

public static class CloudRendezvous
{
    private static readonly byte[] PairDomain = "SkeinLink-Cloud-Relay-Pair-v2"u8.ToArray();
    private static readonly byte[] ChannelDomain = "SkeinLink-Cloud-Relay-Channel-v2"u8.ToArray();

    public static byte[] ChannelId(
        string pairId,
        BleX25519KeyPair localStatic,
        ReadOnlySpan<byte> remoteStaticPublicKey,
        string? service = null,
        long epoch = 0,
        string? requestId = null) =>
        Credential(pairId, localStatic, remoteStaticPublicKey, service, epoch, requestId).ChannelId;

    public static CloudRelayCredential Credential(
        string pairId,
        BleX25519KeyPair localStatic,
        ReadOnlySpan<byte> remoteStaticPublicKey,
        string? service = null,
        long epoch = 0,
        string? requestId = null)
    {
        if (string.IsNullOrEmpty(pairId) || epoch < 0)
            throw new CloudRelayProtocolException("Cloud pair id is empty or epoch is negative.");
        if (requestId is not null && (requestId.Length == 0 || service is null))
            throw new CloudRelayProtocolException("Cloud requestId requires a non-empty value and service.");

        var (serviceByte, derivationName) = ResolveService(service);
        var secret = localStatic.ComputeSharedSecret(remoteStaticPublicKey);
        var pairIdPrefixed = LengthPrefixedUtf8(pairId);
        var epochBytes = Int64BigEndian(epoch);

        var pairInput = Concat(PairDomain, pairIdPrefixed, epochBytes);
        var pairEpochHmac = HMACSHA256.HashData(secret, pairInput);
        var pairEpochId = pairEpochHmac.AsSpan(0, 12);

        var servicePrefixed = LengthPrefixedUtf8(derivationName);
        byte[] capabilityInput = requestId is null
            ? Concat(ChannelDomain, pairIdPrefixed, servicePrefixed, epochBytes)
            : Concat(ChannelDomain, pairIdPrefixed, servicePrefixed, epochBytes, LengthPrefixedUtf8(requestId));

        var capabilityHmac = HMACSHA256.HashData(secret, capabilityInput);
        var capability = capabilityHmac.AsSpan(0, 11);

        var proof = new byte[8 + 12 + 1 + 11];
        epochBytes.CopyTo(proof, 0);
        pairEpochId.CopyTo(proof.AsSpan(8, 12));
        proof[20] = serviceByte;
        capability.CopyTo(proof.AsSpan(21, 11));

        var channelId = SHA256.HashData(proof);
        return new CloudRelayCredential(channelId, proof);
    }

    private static (byte Id, string Name) ResolveService(string? service) => service switch
    {
        null => (0, "control"),
        "files" => (1, "files"),
        "mirror" => (2, "mirror"),
        "microphone" => (3, "microphone"),
        "camera" => (4, "camera"),
        _ => throw new CloudRelayProtocolException($"Unsupported cloud relay service: {service}")
    };

    private static byte[] LengthPrefixedUtf8(string value)
    {
        var utf8 = Encoding.UTF8.GetBytes(value);
        var result = new byte[4 + utf8.Length];
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(0, 4), (uint)utf8.Length);
        utf8.CopyTo(result, 4);
        return result;
    }

    private static byte[] Int64BigEndian(long value)
    {
        var result = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(result, unchecked((ulong)value));
        return result;
    }

    private static byte[] Concat(params byte[][] arrays)
    {
        int total = 0;
        for (int i = 0; i < arrays.Length; i++) total += arrays[i].Length;
        var output = new byte[total];
        int offset = 0;
        for (int i = 0; i < arrays.Length; i++)
        {
            arrays[i].CopyTo(output, offset);
            offset += arrays[i].Length;
        }
        return output;
    }
}

public static class CloudRelayProtocol
{
    public static readonly byte[] HelloMagic = "SKLNK-E2"u8.ToArray();
    public static readonly byte[] Magic = "SKLNK-R2"u8.ToArray();
    public const byte RoleDesktop = 1;
    public const byte Ready = 1;
    public const int HelloSize = 16; // 8 magic + 8 BE epoch
    public const int RegistrationFrameSize = 73; // 8 magic + 1 role + 32 channelId + 32 proof

    public static byte[] RegistrationFrame(CloudRelayCredential credential)
    {
        if (credential.ChannelId.Length != 32 || credential.Proof.Length != 32)
            throw new CloudRelayProtocolException("Cloud relay credential must have 32-byte channelId and proof.");

        var frame = new byte[RegistrationFrameSize];
        Magic.CopyTo(frame, 0);
        frame[Magic.Length] = RoleDesktop;
        credential.ChannelId.CopyTo(frame, Magic.Length + 1);
        credential.Proof.CopyTo(frame, Magic.Length + 1 + 32);
        return frame;
    }

    public static long ParseEpochFromHello(ReadOnlySpan<byte> hello)
    {
        if (hello.Length != HelloSize || !hello.Slice(0, HelloMagic.Length).SequenceEqual(HelloMagic))
            throw new CloudRelayProtocolException("Cloud relay rejected: invalid hello magic or size.");

        ulong rawEpoch = BinaryPrimitives.ReadUInt64BigEndian(hello.Slice(HelloMagic.Length, 8));
        if (rawEpoch > long.MaxValue)
            throw new CloudRelayProtocolException("Cloud relay rejected: epoch overflow.");

        return (long)rawEpoch;
    }

    public static long ReadEpoch(IByteStream stream)
    {
        var hello = stream.ReadExactly(HelloSize)
            ?? throw new CloudRelayProtocolException("Cloud relay rejected: connection closed before hello.");
        return ParseEpochFromHello(hello);
    }

    public static void Register(
        IByteStream stream,
        Func<long, CloudRelayCredential> credentialForEpoch,
        Action? onRegistered = null)
    {
        var credential = credentialForEpoch(ReadEpoch(stream));
        stream.Write(RegistrationFrame(credential));
        onRegistered?.Invoke();
        var ack = stream.ReadExactly(1);
        if (ack is null || ack[0] != Ready)
            throw new CloudRelayProtocolException("Cloud relay rejected the channel.");
    }
}
