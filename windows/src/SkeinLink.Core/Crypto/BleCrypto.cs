using System.Buffers.Binary;
using System.Security.Cryptography;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Agreement;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace SkeinLink.Core.Crypto;

public enum BleCryptoErrorKind
{
    InvalidKeyLength,
    InvalidCiphertext,
    CounterExhausted,
    LowOrderPublicKey
}

public sealed class BleCryptoException : Exception
{
    public BleCryptoErrorKind Kind { get; }

    public BleCryptoException(BleCryptoErrorKind kind, string message, Exception? inner = null)
        : base(message, inner)
    {
        Kind = kind;
    }
}

public static class SessionDomain
{
    public static readonly byte[] Ble = "SkeinLink-BLE-Session-v1"u8.ToArray();
    public static readonly byte[] Usb = "SkeinLink-USB-Session-v1"u8.ToArray();
    public static readonly byte[] Cloud = "SkeinLink-Cloud-Session-v1"u8.ToArray();
    public static readonly byte[] BleV2 = "SkeinLink-BLE-Session-v2"u8.ToArray();
    public static readonly byte[] UsbV2 = "SkeinLink-USB-Session-v2"u8.ToArray();
    public static readonly byte[] CloudV2 = "SkeinLink-Cloud-Session-v2"u8.ToArray();
}

public sealed record BleSessionKeys(byte[] SendKey, byte[] ReceiveKey);

public sealed class BleX25519KeyPair
{
    public const int KeySizeBytes = 32;

    private readonly byte[] _privateKeyRaw;
    private readonly byte[] _publicKeyRaw;
    private readonly X25519PrivateKeyParameters _privateKey;

    public BleX25519KeyPair(ReadOnlySpan<byte> privateKeyRaw)
    {
        if (privateKeyRaw.Length != KeySizeBytes)
        {
            throw new BleCryptoException(
                BleCryptoErrorKind.InvalidKeyLength,
                $"X25519 key must be 32 bytes, was {privateKeyRaw.Length}");
        }

        _privateKeyRaw = privateKeyRaw.ToArray();
        _privateKey = new X25519PrivateKeyParameters(_privateKeyRaw, 0);
        _publicKeyRaw = _privateKey.GeneratePublicKey().GetEncoded();
    }

    public static BleX25519KeyPair Generate()
    {
        Span<byte> raw = stackalloc byte[KeySizeBytes];
        RandomNumberGenerator.Fill(raw);
        try
        {
            return new BleX25519KeyPair(raw);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(raw);
        }
    }

    public byte[] PrivateKeyRaw => (byte[])_privateKeyRaw.Clone();
    public byte[] PublicKeyRaw => (byte[])_publicKeyRaw.Clone();

    public byte[] ComputeSharedSecret(ReadOnlySpan<byte> remotePublicKeyRaw)
    {
        if (remotePublicKeyRaw.Length != KeySizeBytes)
        {
            throw new BleCryptoException(
                BleCryptoErrorKind.InvalidKeyLength,
                $"X25519 key must be 32 bytes, was {remotePublicKeyRaw.Length}");
        }

        X25519PublicKeyParameters remotePublic;
        try
        {
            remotePublic = new X25519PublicKeyParameters(remotePublicKeyRaw.ToArray(), 0);
        }
        catch (Exception ex)
        {
            throw new BleCryptoException(
                BleCryptoErrorKind.InvalidKeyLength,
                "Invalid X25519 public key.",
                ex);
        }

        var agreement = new X25519Agreement();
        agreement.Init(_privateKey);
        var secret = new byte[agreement.AgreementSize];
        try
        {
            agreement.CalculateAgreement(remotePublic, secret, 0);
        }
        catch (InvalidOperationException ex)
        {
            throw new BleCryptoException(
                BleCryptoErrorKind.LowOrderPublicKey,
                "Low-order X25519 public key.",
                ex);
        }

        bool allZero = true;
        for (int i = 0; i < secret.Length; i++)
        {
            if (secret[i] != 0)
            {
                allZero = false;
                break;
            }
        }
        if (allZero)
        {
            throw new BleCryptoException(
                BleCryptoErrorKind.LowOrderPublicKey,
                "Low-order X25519 public key.");
        }

        return secret;
    }
}

public sealed class BleSessionCipher
{
    public const int KeySizeBytes = 32;
    public const int NonceSizeBytes = 12;
    public const int TagSizeBytes = 16;
    public const int MinFrameSizeBytes = NonceSizeBytes + TagSizeBytes;

    private readonly KeyParameter _keyParam;
    private readonly byte[] _associatedData;
    private ulong _encryptionCounter;
    private bool _hasLastDecryptedCounter;
    private ulong _lastDecryptedCounter;

    public BleSessionCipher(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> associatedData = default,
        ulong initialEncryptionCounter = 0)
    {
        if (key.Length != KeySizeBytes)
        {
            throw new BleCryptoException(
                BleCryptoErrorKind.InvalidKeyLength,
                $"ChaCha20-Poly1305 key must be 32 bytes, was {key.Length}");
        }

        _keyParam = new KeyParameter(key.ToArray());
        _associatedData = associatedData.ToArray();
        _encryptionCounter = initialEncryptionCounter;
    }

    public byte[] Encrypt(ReadOnlySpan<byte> plaintext)
    {
        if (_encryptionCounter == ulong.MaxValue)
        {
            throw new BleCryptoException(
                BleCryptoErrorKind.CounterExhausted,
                "BLE message nonce counter exhausted.");
        }

        var nonce = BuildNonce(_encryptionCounter);
        _encryptionCounter++;

        var cipher = new Org.BouncyCastle.Crypto.Modes.ChaCha20Poly1305();
        cipher.Init(true, new AeadParameters(_keyParam, TagSizeBytes * 8, nonce, _associatedData));

        var input = plaintext.ToArray();
        var output = new byte[NonceSizeBytes + cipher.GetOutputSize(input.Length)];
        nonce.CopyTo(output, 0);

        int offset = cipher.ProcessBytes(input, 0, input.Length, output, NonceSizeBytes);
        cipher.DoFinal(output, NonceSizeBytes + offset);
        return output;
    }

    public byte[] Decrypt(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < MinFrameSizeBytes)
        {
            throw new BleCryptoException(
                BleCryptoErrorKind.InvalidCiphertext,
                "BLE ciphertext failed authentication.");
        }

        var nonceSpan = frame.Slice(0, NonceSizeBytes);
        if (!TryReadCounter(nonceSpan, out ulong receivedCounter))
        {
            throw new BleCryptoException(
                BleCryptoErrorKind.InvalidCiphertext,
                "BLE ciphertext failed authentication.");
        }

        if (_hasLastDecryptedCounter && receivedCounter <= _lastDecryptedCounter)
        {
            throw new BleCryptoException(
                BleCryptoErrorKind.InvalidCiphertext,
                "BLE ciphertext failed authentication.");
        }

        var nonce = nonceSpan.ToArray();
        var body = frame.Slice(NonceSizeBytes).ToArray();

        try
        {
            var cipher = new Org.BouncyCastle.Crypto.Modes.ChaCha20Poly1305();
            cipher.Init(false, new AeadParameters(_keyParam, TagSizeBytes * 8, nonce, _associatedData));
            var plaintext = new byte[cipher.GetOutputSize(body.Length)];
            int offset = cipher.ProcessBytes(body, 0, body.Length, plaintext, 0);
            int finalLen = cipher.DoFinal(plaintext, offset);
            int totalLen = offset + finalLen;
            if (totalLen != plaintext.Length)
            {
                Array.Resize(ref plaintext, totalLen);
            }

            _hasLastDecryptedCounter = true;
            _lastDecryptedCounter = receivedCounter;
            return plaintext;
        }
        catch (InvalidCipherTextException ex)
        {
            throw new BleCryptoException(
                BleCryptoErrorKind.InvalidCiphertext,
                "BLE ciphertext failed authentication.",
                ex);
        }
    }

    private static byte[] BuildNonce(ulong counter)
    {
        var nonce = new byte[NonceSizeBytes];
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4, 8), counter);
        return nonce;
    }

    private static bool TryReadCounter(ReadOnlySpan<byte> nonce, out ulong counter)
    {
        counter = 0;
        if (nonce.Length != NonceSizeBytes) return false;
        if (nonce[0] != 0 || nonce[1] != 0 || nonce[2] != 0 || nonce[3] != 0) return false;
        counter = BinaryPrimitives.ReadUInt64BigEndian(nonce.Slice(4, 8));
        return true;
    }
}
