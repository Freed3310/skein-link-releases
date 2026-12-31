using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using SkeinLink.Core.Protocol;

namespace SkeinLink.Platform.Windows.Security;

public sealed class WindowsTlsIdentity : IDisposable
{
    private const string SubjectName = "CN=SkeinLinkWin";
    private const string FileName = "tls-identity.dpapi";
    private static readonly byte[] Entropy = "SkeinLinkWin.TLS.v1"u8.ToArray();

    public X509Certificate2 Certificate { get; }
    public byte[] FingerprintBytes { get; }
    public string FingerprintHex => HexColon.Encode(FingerprintBytes);
    public SslStreamCertificateContext ServerCertificateContext { get; }

    private WindowsTlsIdentity(X509Certificate2 certificate)
    {
        Certificate = certificate;
        FingerprintBytes = Fingerprint.Sha256(certificate.RawData);

        var emptyTrust = SslCertificateTrust.CreateForX509Collection(
            new X509Certificate2Collection(),
            sendTrustInHandshake: false);
        ServerCertificateContext = SslStreamCertificateContext.Create(
            certificate,
            additionalCertificates: null,
            offline: true,
            trust: emptyTrust);
    }

    public static WindowsTlsIdentity LoadOrCreate(string? directory = null)
    {
        var dir = directory ?? WindowsAppPaths.DefaultDataDirectory;
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, FileName);

        if (File.Exists(path))
        {
            var encrypted = File.ReadAllBytes(path);
            var pfxBytes = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            var cert = LoadForSChannel(pfxBytes);
            return new WindowsTlsIdentity(cert);
        }

        return CreateAndSave(path);
    }

    public static WindowsTlsIdentity CreateEphemeralForTest(string subjectName = "CN=SkeinLinkTest")
    {
        var pfxBytes = GenerateSelfSignedPfx(subjectName);
        return new WindowsTlsIdentity(LoadForSChannel(pfxBytes));
    }

    private static WindowsTlsIdentity CreateAndSave(string path)
    {
        var pfxBytes = GenerateSelfSignedPfx(SubjectName);
        var encrypted = ProtectedData.Protect(pfxBytes, Entropy, DataProtectionScope.CurrentUser);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, encrypted);
        File.Move(tmp, path, overwrite: true);
        return new WindowsTlsIdentity(LoadForSChannel(pfxBytes));
    }

    private static byte[] GenerateSelfSignedPfx(string subjectName)
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subjectName, ecdsa, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
            critical: false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [
                new Oid("1.3.6.1.5.5.7.3.1"), // Server Authentication
                new Oid("1.3.6.1.5.5.7.3.2"), // Client Authentication
            ],
            critical: false));

        var notBefore = DateTimeOffset.UtcNow.AddDays(-1);
        var notAfter = DateTimeOffset.UtcNow.AddYears(10);
        using var cert = request.CreateSelfSigned(notBefore, notAfter);
        return cert.Export(X509ContentType.Pfx);
    }

    private static X509Certificate2 LoadForSChannel(byte[] pfxBytes)
    {
        return new X509Certificate2(
            pfxBytes,
            password: (string?)null,
            X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
    }

    public void Dispose()
    {
        Certificate.Dispose();
    }
}
