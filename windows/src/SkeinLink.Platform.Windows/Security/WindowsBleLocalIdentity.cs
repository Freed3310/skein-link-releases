using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;
using SkeinLink.Core.Protocol;

namespace SkeinLink.Platform.Windows.Security;

public sealed class WindowsBleLocalIdentity
{
    private const string FileName = "ble-identity.dpapi";
    private static readonly byte[] Entropy = "SkeinLinkWin.BLE.X25519.v1"u8.ToArray();

    public byte[] PrivateKeyRaw { get; }
    public byte[] PublicKeyRaw { get; }

    private WindowsBleLocalIdentity(byte[] privateKeyRaw)
    {
        if (privateKeyRaw.Length != Fingerprint.BleKeySizeBytes)
            throw new ArgumentException("X25519 private key must be 32 bytes.", nameof(privateKeyRaw));
        PrivateKeyRaw = (byte[])privateKeyRaw.Clone();
        var privateParams = new X25519PrivateKeyParameters(privateKeyRaw, 0);
        PublicKeyRaw = privateParams.GeneratePublicKey().GetEncoded();
    }

    public static WindowsBleLocalIdentity LoadOrCreate(string? directory = null)
    {
        var dir = directory ?? WindowsAppPaths.DefaultDataDirectory;
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, FileName);

        if (File.Exists(path))
        {
            var encrypted = File.ReadAllBytes(path);
            var raw = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            if (raw.Length != Fingerprint.BleKeySizeBytes)
                throw new InvalidDataException("Stored BLE identity key has an invalid length.");
            return new WindowsBleLocalIdentity(raw);
        }

        var random = new SecureRandom();
        var generated = new X25519PrivateKeyParameters(random);
        var rawBytes = generated.GetEncoded();
        var encryptedBytes = ProtectedData.Protect(rawBytes, Entropy, DataProtectionScope.CurrentUser);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, encryptedBytes);
        File.Move(tmp, path, overwrite: true);
        return new WindowsBleLocalIdentity(rawBytes);
    }
}
