using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace SkeinLink.Core.Crypto;

public sealed class NoiseHandshakeException : Exception
{
    public NoiseHandshakeException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

public enum NoiseRole
{
    Initiator,
    Responder
}

public sealed class NoiseXXHandshake
{
    public const string ProtocolName = "Noise_XX_25519_ChaChaPoly_SHA256";

    private enum Action
    {
        WriteOne,
        ReadOne,
        WriteTwo,
        ReadTwo,
        WriteThree,
        ReadThree,
        Complete
    }

    private readonly NoiseRole _role;
    private readonly BleX25519KeyPair _localStatic;
    private readonly BleX25519KeyPair _localEphemeral;
    private byte[]? _remoteEphemeralRaw;
    private byte[]? _remoteStaticRaw;
    private NoiseSymmetricState _symmetric;
    private Action _action;

    private NoiseXXHandshake(
        NoiseRole role,
        BleX25519KeyPair localStatic,
        BleX25519KeyPair localEphemeral,
        ReadOnlySpan<byte> prologue)
    {
        _role = role;
        _localStatic = localStatic;
        _localEphemeral = localEphemeral;
        _symmetric = new NoiseSymmetricState(ProtocolName, prologue);
        _action = role == NoiseRole.Initiator ? Action.WriteOne : Action.ReadOne;
    }

    public static NoiseXXHandshake CreateInitiator(
        BleX25519KeyPair localStatic,
        ReadOnlySpan<byte> prologue,
        BleX25519KeyPair? localEphemeral = null) =>
        new(NoiseRole.Initiator, localStatic, localEphemeral ?? BleX25519KeyPair.Generate(), prologue);

    public static NoiseXXHandshake CreateResponder(
        BleX25519KeyPair localStatic,
        ReadOnlySpan<byte> prologue,
        BleX25519KeyPair? localEphemeral = null) =>
        new(NoiseRole.Responder, localStatic, localEphemeral ?? BleX25519KeyPair.Generate(), prologue);

    public bool IsComplete => _action == Action.Complete;
    public byte[]? RemoteStaticPublicKey => _remoteStaticRaw is null ? null : (byte[])_remoteStaticRaw.Clone();

    public byte[] WriteMessage(ReadOnlySpan<byte> payload = default) => _action switch
    {
        Action.WriteOne => WriteMessageOne(payload),
        Action.WriteTwo => WriteMessageTwo(payload),
        Action.WriteThree => WriteMessageThree(payload),
        _ => throw new NoiseHandshakeException($"Noise XX invalid state: not ready to write at {_action}")
    };

    public byte[] ReadMessage(ReadOnlySpan<byte> message) => _action switch
    {
        Action.ReadOne => ReadMessageOne(message),
        Action.ReadTwo => ReadMessageTwo(message),
        Action.ReadThree => ReadMessageThree(message),
        _ => throw new NoiseHandshakeException($"Noise XX invalid state: not ready to read at {_action}")
    };

    public byte[] GetHandshakeHash()
    {
        if (!IsComplete)
            throw new NoiseHandshakeException("Noise XX invalid state: handshake is not complete.");
        return (byte[])_symmetric.HandshakeHash.Clone();
    }

    public BleSessionKeys SplitKeys()
    {
        if (!IsComplete)
            throw new NoiseHandshakeException("Noise XX invalid state: handshake is not complete.");
        var (initiatorToResponder, responderToInitiator) = _symmetric.Split();
        return _role == NoiseRole.Initiator
            ? new BleSessionKeys(initiatorToResponder, responderToInitiator)
            : new BleSessionKeys(responderToInitiator, initiatorToResponder);
    }

    private byte[] WriteMessageOne(ReadOnlySpan<byte> payload)
    {
        var ePub = _localEphemeral.PublicKeyRaw;
        _symmetric.MixHash(ePub);
        var encPayload = _symmetric.EncryptAndHash(payload);
        _action = Action.ReadTwo;
        return Concat(ePub, encPayload);
    }

    private byte[] ReadMessageOne(ReadOnlySpan<byte> message)
    {
        RequireSize(message, 32, "message 1");
        var ePub = message.Slice(0, 32).ToArray();
        ValidateRemotePublicKey(ePub);
        _remoteEphemeralRaw = ePub;
        _symmetric.MixHash(ePub);
        var payload = _symmetric.DecryptAndHash(message.Slice(32));
        _action = Action.WriteTwo;
        return payload;
    }

    private byte[] WriteMessageTwo(ReadOnlySpan<byte> payload)
    {
        var remoteE = RequireRemoteEphemeral();
        var ePub = _localEphemeral.PublicKeyRaw;
        _symmetric.MixHash(ePub);
        _symmetric.MixKey(Agreement(_localEphemeral, remoteE));
        var encStatic = _symmetric.EncryptAndHash(_localStatic.PublicKeyRaw);
        _symmetric.MixKey(Agreement(_localStatic, remoteE));
        var encPayload = _symmetric.EncryptAndHash(payload);
        _action = Action.ReadThree;
        return Concat(ePub, encStatic, encPayload);
    }

    private byte[] ReadMessageTwo(ReadOnlySpan<byte> message)
    {
        RequireSize(message, 96, "message 2");
        var ePub = message.Slice(0, 32).ToArray();
        ValidateRemotePublicKey(ePub);
        _remoteEphemeralRaw = ePub;
        _symmetric.MixHash(ePub);
        _symmetric.MixKey(Agreement(_localEphemeral, ePub));

        var remoteS = _symmetric.DecryptAndHash(message.Slice(32, 48));
        if (remoteS.Length != 32)
            throw new NoiseHandshakeException($"Noise XX decrypted static key has {remoteS.Length} bytes.");
        ValidateRemotePublicKey(remoteS);
        _remoteStaticRaw = remoteS;
        _symmetric.MixKey(Agreement(_localEphemeral, remoteS));

        var payload = _symmetric.DecryptAndHash(message.Slice(80));
        _action = Action.WriteThree;
        return payload;
    }

    private byte[] WriteMessageThree(ReadOnlySpan<byte> payload)
    {
        var remoteE = RequireRemoteEphemeral();
        var encStatic = _symmetric.EncryptAndHash(_localStatic.PublicKeyRaw);
        _symmetric.MixKey(Agreement(_localStatic, remoteE));
        var encPayload = _symmetric.EncryptAndHash(payload);
        _action = Action.Complete;
        return Concat(encStatic, encPayload);
    }

    private byte[] ReadMessageThree(ReadOnlySpan<byte> message)
    {
        RequireSize(message, 64, "message 3");
        var remoteS = _symmetric.DecryptAndHash(message.Slice(0, 48));
        if (remoteS.Length != 32)
            throw new NoiseHandshakeException($"Noise XX decrypted static key has {remoteS.Length} bytes.");
        ValidateRemotePublicKey(remoteS);
        _remoteStaticRaw = remoteS;
        _symmetric.MixKey(Agreement(_localEphemeral, remoteS));

        var payload = _symmetric.DecryptAndHash(message.Slice(48));
        _action = Action.Complete;
        return payload;
    }

    private byte[] RequireRemoteEphemeral() =>
        _remoteEphemeralRaw ?? throw new NoiseHandshakeException("Noise XX remote ephemeral key is missing.");

    private static void RequireSize(ReadOnlySpan<byte> message, int minimum, string label)
    {
        if (message.Length < minimum)
        {
            throw new NoiseHandshakeException(
                $"Noise XX {label} is too short: {message.Length}, expected at least {minimum}");
        }
    }

    private static void ValidateRemotePublicKey(ReadOnlySpan<byte> raw)
    {
        if (raw.Length != 32)
            throw new NoiseHandshakeException($"Noise XX X25519 key has {raw.Length} bytes.");
        try
        {
            _ = new X25519PublicKeyParameters(raw.ToArray(), 0);
        }
        catch (Exception ex)
        {
            throw new NoiseHandshakeException("Noise XX invalid X25519 public key.", ex);
        }
    }

    private static byte[] Agreement(BleX25519KeyPair privateKey, ReadOnlySpan<byte> publicKey)
    {
        try
        {
            return privateKey.ComputeSharedSecret(publicKey);
        }
        catch (BleCryptoException ex)
        {
            throw new NoiseHandshakeException($"Noise XX agreement failed: {ex.Message}", ex);
        }
    }

    private static byte[] Concat(byte[] a, byte[] b)
    {
        var result = new byte[a.Length + b.Length];
        a.CopyTo(result, 0);
        b.CopyTo(result, a.Length);
        return result;
    }

    private static byte[] Concat(byte[] a, byte[] b, byte[] c)
    {
        var result = new byte[a.Length + b.Length + c.Length];
        a.CopyTo(result, 0);
        b.CopyTo(result, a.Length);
        c.CopyTo(result, a.Length + b.Length);
        return result;
    }

    private struct NoiseSymmetricState
    {
        private byte[] _chainingKey;
        private byte[] _hash;
        private byte[]? _cipherKey;
        private ulong _nonce;

        public NoiseSymmetricState(string protocolName, ReadOnlySpan<byte> prologue)
        {
            var protocolBytes = Encoding.UTF8.GetBytes(protocolName);
            if (protocolBytes.Length <= 32)
            {
                _hash = new byte[32];
                protocolBytes.CopyTo(_hash, 0);
            }
            else
            {
                _hash = SHA256.HashData(protocolBytes);
            }

            _chainingKey = (byte[])_hash.Clone();
            _cipherKey = null;
            _nonce = 0;
            MixHash(prologue);
        }

        public readonly byte[] HandshakeHash => _hash;

        public void MixHash(ReadOnlySpan<byte> data)
        {
            var combined = new byte[_hash.Length + data.Length];
            _hash.CopyTo(combined, 0);
            data.CopyTo(combined.AsSpan(_hash.Length));
            _hash = SHA256.HashData(combined);
        }

        public void MixKey(ReadOnlySpan<byte> inputKeyMaterial)
        {
            var (ck, k) = NoiseHkdf(_chainingKey, inputKeyMaterial);
            _chainingKey = ck;
            _cipherKey = k;
            _nonce = 0;
        }

        public byte[] EncryptAndHash(ReadOnlySpan<byte> plaintext)
        {
            byte[] ciphertext;
            if (_cipherKey is not null)
            {
                ciphertext = NoiseEncrypt(_cipherKey, _nonce, _hash, plaintext);
                _nonce = Increment(_nonce);
            }
            else
            {
                ciphertext = plaintext.ToArray();
            }

            MixHash(ciphertext);
            return ciphertext;
        }

        public byte[] DecryptAndHash(ReadOnlySpan<byte> ciphertext)
        {
            byte[] plaintext;
            if (_cipherKey is not null)
            {
                plaintext = NoiseDecrypt(_cipherKey, _nonce, _hash, ciphertext);
                _nonce = Increment(_nonce);
            }
            else
            {
                plaintext = ciphertext.ToArray();
            }

            MixHash(ciphertext);
            return plaintext;
        }

        public readonly (byte[] First, byte[] Second) Split() =>
            NoiseHkdf(_chainingKey, ReadOnlySpan<byte>.Empty);

        private static byte[] NoiseEncrypt(byte[] key, ulong counter, byte[] associatedData, ReadOnlySpan<byte> plaintext)
        {
            Span<byte> nonce = stackalloc byte[12];
            nonce.Clear();
            BinaryPrimitives.WriteUInt64LittleEndian(nonce.Slice(4, 8), counter);

            try
            {
                var cipher = new Org.BouncyCastle.Crypto.Modes.ChaCha20Poly1305();
                cipher.Init(true, new AeadParameters(new KeyParameter(key), 128, nonce.ToArray(), associatedData));
                var input = plaintext.ToArray();
                var output = new byte[cipher.GetOutputSize(input.Length)];
                int offset = cipher.ProcessBytes(input, 0, input.Length, output, 0);
                cipher.DoFinal(output, offset);
                return output;
            }
            catch (Exception ex)
            {
                throw new NoiseHandshakeException("Noise XX handshake authentication failed.", ex);
            }
        }

        private static byte[] NoiseDecrypt(byte[] key, ulong counter, byte[] associatedData, ReadOnlySpan<byte> ciphertext)
        {
            if (ciphertext.Length < 16)
                throw new NoiseHandshakeException("Noise XX handshake authentication failed.");

            Span<byte> nonce = stackalloc byte[12];
            nonce.Clear();
            BinaryPrimitives.WriteUInt64LittleEndian(nonce.Slice(4, 8), counter);

            try
            {
                var cipher = new Org.BouncyCastle.Crypto.Modes.ChaCha20Poly1305();
                cipher.Init(false, new AeadParameters(new KeyParameter(key), 128, nonce.ToArray(), associatedData));
                var input = ciphertext.ToArray();
                var output = new byte[cipher.GetOutputSize(input.Length)];
                int offset = cipher.ProcessBytes(input, 0, input.Length, output, 0);
                int finalLen = cipher.DoFinal(output, offset);
                int totalLen = offset + finalLen;
                if (totalLen != output.Length)
                    Array.Resize(ref output, totalLen);
                return output;
            }
            catch (InvalidCipherTextException ex)
            {
                throw new NoiseHandshakeException("Noise XX handshake authentication failed.", ex);
            }
        }

        private static ulong Increment(ulong value)
        {
            if (value == ulong.MaxValue)
                throw new NoiseHandshakeException("Noise XX nonce exhausted.");
            return value + 1;
        }

        private static (byte[] First, byte[] Second) NoiseHkdf(ReadOnlySpan<byte> chainingKey, ReadOnlySpan<byte> ikm)
        {
            var tempKey = HMACSHA256.HashData(chainingKey, ikm);
            byte[] one = [0x01];
            var out1 = HMACSHA256.HashData(tempKey, one);

            var secondInput = new byte[out1.Length + 1];
            out1.CopyTo(secondInput, 0);
            secondInput[out1.Length] = 0x02;
            var out2 = HMACSHA256.HashData(tempKey, secondInput);
            return (out1, out2);
        }
    }
}
