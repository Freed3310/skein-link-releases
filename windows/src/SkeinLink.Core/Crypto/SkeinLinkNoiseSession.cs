using System.Buffers.Binary;
using System.Security.Cryptography;

namespace SkeinLink.Core.Crypto;

public sealed record SkeinLinkNoiseSession(
    BleSessionCipher SendCipher,
    BleSessionCipher ReceiveCipher,
    byte[] RemoteStaticPublicKey,
    byte[] HandshakeHash);

public sealed record SkeinLinkNoiseResponderFinished(
    byte[] Message,
    SkeinLinkNoiseSession Session);

internal static class SkeinLinkNoiseEnvelope
{
    internal enum Type : byte
    {
        One = 1,
        Two = 2,
        Three = 3,
        Finished = 4
    }

    private static readonly byte[] Magic = "SKA2"u8.ToArray();
    private static readonly byte[] ProloguePrefix = "SkeinLink-AKE-v2\0"u8.ToArray();
    private static readonly byte[] FinishedPrefix = "SkeinLink-AKE-Finished-v2"u8.ToArray();

    internal static int BodySize(Type type) => type switch
    {
        Type.One => 32,
        Type.Two => 96,
        Type.Three => 64,
        Type.Finished => 85,
        _ => throw new NoiseHandshakeException($"Unknown envelope type {type}")
    };

    internal static byte[] Encode(Type type, ReadOnlySpan<byte> body)
    {
        int expected = BodySize(type);
        if (body.Length != expected)
        {
            throw new NoiseHandshakeException(
                $"Envelope type {(byte)type} body has {body.Length} bytes, expected {expected}");
        }

        var output = new byte[Magic.Length + 1 + body.Length];
        Magic.CopyTo(output, 0);
        output[Magic.Length] = (byte)type;
        body.CopyTo(output.AsSpan(Magic.Length + 1));
        return output;
    }

    internal static byte[] Decode(ReadOnlySpan<byte> message, Type expectedType)
    {
        int expectedSize = Magic.Length + 1 + BodySize(expectedType);
        if (message.Length != expectedSize || !message.Slice(0, Magic.Length).SequenceEqual(Magic))
            throw new NoiseHandshakeException("Noise envelope has invalid magic or size.");

        if (message[Magic.Length] != (byte)expectedType)
            throw new NoiseHandshakeException("Noise envelope is out of order.");

        return message.Slice(Magic.Length + 1).ToArray();
    }

    internal static byte[] BuildPrologue(ReadOnlySpan<byte> domain)
    {
        var encodedDomain = EncodeDomain(domain);
        var result = new byte[ProloguePrefix.Length + encodedDomain.Length];
        ProloguePrefix.CopyTo(result, 0);
        encodedDomain.CopyTo(result, ProloguePrefix.Length);
        return result;
    }

    internal static byte[] BuildAssociatedData(ReadOnlySpan<byte> handshakeHash, ReadOnlySpan<byte> domain)
    {
        var encodedDomain = EncodeDomain(domain);
        var result = new byte[handshakeHash.Length + encodedDomain.Length];
        handshakeHash.CopyTo(result);
        encodedDomain.CopyTo(result.AsSpan(handshakeHash.Length));
        return result;
    }

    internal static byte[] BuildFinishedPlaintext(ReadOnlySpan<byte> handshakeHash)
    {
        var result = new byte[FinishedPrefix.Length + handshakeHash.Length];
        FinishedPrefix.CopyTo(result, 0);
        handshakeHash.CopyTo(result.AsSpan(FinishedPrefix.Length));
        return result;
    }

    internal static byte[] EncodeDomain(ReadOnlySpan<byte> domain)
    {
        bool allowed = domain.SequenceEqual(SessionDomain.BleV2) ||
                       domain.SequenceEqual(SessionDomain.UsbV2) ||
                       domain.SequenceEqual(SessionDomain.CloudV2);
        if (!allowed || domain.Length > ushort.MaxValue)
            throw new NoiseHandshakeException("Unsupported Skein Link AKE v2 domain.");

        var output = new byte[2 + domain.Length];
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(0, 2), (ushort)domain.Length);
        domain.CopyTo(output.AsSpan(2));
        return output;
    }

    internal static void VerifyRemoteIdentity(byte[]? actual, byte[]? expected)
    {
        if (expected is null) return;
        if (actual is null || !CryptographicOperations.FixedTimeEquals(actual, expected))
            throw new NoiseHandshakeException("Noise XX remote static identity does not match expected pin.");
    }

    internal static SkeinLinkNoiseSession BuildCompletedSession(NoiseXXHandshake handshake, byte[] domain)
    {
        var keys = handshake.SplitKeys();
        var hash = handshake.GetHandshakeHash();
        var ad = BuildAssociatedData(hash, domain);
        var remoteStatic = handshake.RemoteStaticPublicKey
            ?? throw new NoiseHandshakeException("Noise XX remote static key is missing.");
        return new SkeinLinkNoiseSession(
            SendCipher: new BleSessionCipher(keys.SendKey, ad),
            ReceiveCipher: new BleSessionCipher(keys.ReceiveKey, ad),
            RemoteStaticPublicKey: remoteStatic,
            HandshakeHash: hash);
    }
}

public sealed class SkeinLinkNoiseInitiator
{
    private readonly byte[] _domain;
    private readonly byte[]? _expectedRemoteStatic;
    private readonly NoiseXXHandshake _handshake;
    private SkeinLinkNoiseSession? _pendingSession;

    public byte[]? RemoteStaticPublicKey => _handshake.RemoteStaticPublicKey;

    public SkeinLinkNoiseInitiator(
        BleX25519KeyPair localStatic,
        ReadOnlySpan<byte> domain,
        ReadOnlySpan<byte> expectedRemoteStaticPublicKey = default,
        BleX25519KeyPair? localEphemeral = null)
    {
        _domain = domain.ToArray();
        _expectedRemoteStatic = expectedRemoteStaticPublicKey.IsEmpty ? null : expectedRemoteStaticPublicKey.ToArray();
        _handshake = NoiseXXHandshake.CreateInitiator(
            localStatic,
            SkeinLinkNoiseEnvelope.BuildPrologue(_domain),
            localEphemeral);
    }

    public byte[] MessageOne() =>
        SkeinLinkNoiseEnvelope.Encode(SkeinLinkNoiseEnvelope.Type.One, _handshake.WriteMessage());

    public byte[] ReceiveMessageTwo(ReadOnlySpan<byte> message)
    {
        _ = _handshake.ReadMessage(SkeinLinkNoiseEnvelope.Decode(message, SkeinLinkNoiseEnvelope.Type.Two));
        SkeinLinkNoiseEnvelope.VerifyRemoteIdentity(_handshake.RemoteStaticPublicKey, _expectedRemoteStatic);
        var messageThree = _handshake.WriteMessage();
        _pendingSession = SkeinLinkNoiseEnvelope.BuildCompletedSession(_handshake, _domain);
        return SkeinLinkNoiseEnvelope.Encode(SkeinLinkNoiseEnvelope.Type.Three, messageThree);
    }

    public SkeinLinkNoiseSession ReceiveFinished(ReadOnlySpan<byte> message)
    {
        var session = _pendingSession
            ?? throw new NoiseHandshakeException("Noise XX invalid state: message 3 has not been sent.");
        var ciphertext = SkeinLinkNoiseEnvelope.Decode(message, SkeinLinkNoiseEnvelope.Type.Finished);
        byte[] plaintext;
        try
        {
            plaintext = session.ReceiveCipher.Decrypt(ciphertext);
        }
        catch (BleCryptoException ex)
        {
            throw new NoiseHandshakeException("Noise XX Finished authentication failed.", ex);
        }

        var expectedFinished = SkeinLinkNoiseEnvelope.BuildFinishedPlaintext(session.HandshakeHash);
        if (!CryptographicOperations.FixedTimeEquals(plaintext, expectedFinished))
            throw new NoiseHandshakeException("Noise XX Finished transcript mismatch.");

        _pendingSession = null;
        return session;
    }
}

public sealed class SkeinLinkNoiseResponder
{
    private readonly byte[] _domain;
    private readonly byte[]? _expectedRemoteStatic;
    private readonly NoiseXXHandshake _handshake;

    public SkeinLinkNoiseResponder(
        BleX25519KeyPair localStatic,
        ReadOnlySpan<byte> domain,
        ReadOnlySpan<byte> expectedRemoteStaticPublicKey = default,
        BleX25519KeyPair? localEphemeral = null)
    {
        _domain = domain.ToArray();
        _expectedRemoteStatic = expectedRemoteStaticPublicKey.IsEmpty ? null : expectedRemoteStaticPublicKey.ToArray();
        _handshake = NoiseXXHandshake.CreateResponder(
            localStatic,
            SkeinLinkNoiseEnvelope.BuildPrologue(_domain),
            localEphemeral);
    }

    public byte[] ReceiveMessageOne(ReadOnlySpan<byte> message)
    {
        _ = _handshake.ReadMessage(SkeinLinkNoiseEnvelope.Decode(message, SkeinLinkNoiseEnvelope.Type.One));
        return SkeinLinkNoiseEnvelope.Encode(SkeinLinkNoiseEnvelope.Type.Two, _handshake.WriteMessage());
    }

    public SkeinLinkNoiseResponderFinished ReceiveMessageThree(ReadOnlySpan<byte> message)
    {
        _ = _handshake.ReadMessage(SkeinLinkNoiseEnvelope.Decode(message, SkeinLinkNoiseEnvelope.Type.Three));
        SkeinLinkNoiseEnvelope.VerifyRemoteIdentity(_handshake.RemoteStaticPublicKey, _expectedRemoteStatic);
        var session = SkeinLinkNoiseEnvelope.BuildCompletedSession(_handshake, _domain);
        var finished = session.SendCipher.Encrypt(SkeinLinkNoiseEnvelope.BuildFinishedPlaintext(session.HandshakeHash));
        return new SkeinLinkNoiseResponderFinished(
            Message: SkeinLinkNoiseEnvelope.Encode(SkeinLinkNoiseEnvelope.Type.Finished, finished),
            Session: session);
    }
}
