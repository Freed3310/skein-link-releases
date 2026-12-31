using System.Globalization;
using System.Security.Cryptography;

namespace SkeinLink.Core.Protocol;

public class ProtocolException : Exception
{
    public ProtocolException(string message) : base(message) { }
}

public sealed class UnsupportedProtocolVersionException : ProtocolException
{
    public int Found { get; }
    public int Supported { get; }

    public UnsupportedProtocolVersionException(int found, int supported)
        : base($"Unsupported protocol version {found} (this build supports {supported})")
    {
        Found = found;
        Supported = supported;
    }
}

public static class Fingerprint
{
    public const int FingerprintSizeBytes = 32;
    public const int PairingNonceSizeBytes = 32;
    public const int BleKeySizeBytes = 32;

    public static byte[] Sha256(ReadOnlySpan<byte> derCertificate)
    {
        return SHA256.HashData(derCertificate);
    }
}

public static class HexColon
{
    public static string Encode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return string.Empty;
        return string.Create(bytes.Length * 3 - 1, bytes.ToArray(), static (span, data) =>
        {
            const string hex = "0123456789ABCDEF";
            int pos = 0;
            for (int i = 0; i < data.Length; i++)
            {
                if (i > 0) span[pos++] = ':';
                span[pos++] = hex[data[i] >> 4];
                span[pos++] = hex[data[i] & 0x0F];
            }
        });
    }

    public static byte[] Decode(string hex)
    {
        var parts = hex.Split(':');
        var result = new byte[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Length != 2 || !byte.TryParse(part, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte value))
            {
                throw new ProtocolException($"Not valid colon-separated hex: {hex}");
            }
            result[i] = value;
        }
        return result;
    }

    public static bool TryDecode(string hex, out byte[] bytes)
    {
        try
        {
            bytes = Decode(hex);
            return true;
        }
        catch (ProtocolException)
        {
            bytes = [];
            return false;
        }
    }
}
