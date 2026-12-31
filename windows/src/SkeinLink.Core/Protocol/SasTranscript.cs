using System.Security.Cryptography;
using System.Text;

namespace SkeinLink.Core.Protocol;

public static class SasTranscript
{
    private static readonly byte[] DomainSeparator = Encoding.UTF8.GetBytes("SkeinLink-SAS-v1");
    private const int ShortCodeLength = 6;

    public static byte[] Compute(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> desktopIdentityBytes, ReadOnlySpan<byte> androidIdentityBytes)
    {
        if (nonce.Length != Fingerprint.PairingNonceSizeBytes)
            throw new ArgumentException($"nonce must be {Fingerprint.PairingNonceSizeBytes} bytes, got {nonce.Length}", nameof(nonce));
        if (desktopIdentityBytes.Length != Fingerprint.FingerprintSizeBytes)
            throw new ArgumentException($"desktopIdentityBytes must be {Fingerprint.FingerprintSizeBytes} bytes, got {desktopIdentityBytes.Length}", nameof(desktopIdentityBytes));
        if (androidIdentityBytes.Length != Fingerprint.FingerprintSizeBytes)
            throw new ArgumentException($"androidIdentityBytes must be {Fingerprint.FingerprintSizeBytes} bytes, got {androidIdentityBytes.Length}", nameof(androidIdentityBytes));

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(DomainSeparator);
        hash.AppendData(nonce);
        hash.AppendData(desktopIdentityBytes);
        hash.AppendData(androidIdentityBytes);
        return hash.GetHashAndReset();
    }

    public static string DeriveShortCode(ReadOnlySpan<byte> transcript)
    {
        if (transcript.Length < 4)
            throw new ArgumentException("Transcript too short to derive a short code", nameof(transcript));

        ulong bits = 0;
        for (int i = 0; i < 4; i++)
        {
            bits = (bits << 8) | transcript[i];
        }
        bits <<= 8;

        var alphabet = ProtocolConstants.SasAlphabet;
        Span<char> result = stackalloc char[ShortCodeLength];
        for (int i = 0; i < ShortCodeLength; i++)
        {
            int shift = 40 - 5 * (i + 1);
            int index = (int)((bits >> shift) & 0x1F);
            result[i] = alphabet[index];
        }
        return new string(result);
    }
}
