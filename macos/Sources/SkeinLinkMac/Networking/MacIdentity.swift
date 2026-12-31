import CryptoKit
import Foundation
import OSLog
import Security

private let macIdentityLogger = Logger(subsystem: "com.skeinlink.mac", category: "startup")

enum MacIdentityError: Error, CustomStringConvertible {
    case opensslNotFound
    case opensslFailed(String)
    case pkcs12ImportFailed(OSStatus)
    case noIdentityInImportResult
    case keychainError(OSStatus)
    case certificateDataUnavailable
    case identityReferenceCorrupt

    var description: String {
        switch self {
        case .opensslNotFound: return "openssl not found on PATH – needed once to generate the self-signed TLS identity"
        case let .opensslFailed(output): return "openssl failed: \(output)"
        case let .pkcs12ImportFailed(status): return "PKCS12 import failed: OSStatus \(status)"
        case .noIdentityInImportResult: return "PKCS12 import produced no SecIdentity"
        case let .keychainError(status): return "Keychain error: OSStatus \(status)"
        case .certificateDataUnavailable: return "Could not read DER bytes from the stored certificate"
        case .identityReferenceCorrupt: return "Stored TLS identity reference is corrupt"
        }
    }
}

enum MacIdentity {
    static let keychainLabel = "SkeinLinkMac TLS Identity"
    static let identityCertificateLabel = "SkeinLinkMac"
    private static let referenceService = "com.skeinlink.mac.identity-reference"
    private static let referenceAccount = "tls-certificate-sha256"

    static func loadOrCreate() throws -> SecIdentity {
        if let existing = try findInKeychain() {
            return existing
        }
        return try generateAndStore()
    }

    static func certificate(for identity: SecIdentity) throws -> SecCertificate {
        var cert: SecCertificate?
        let status = SecIdentityCopyCertificate(identity, &cert)
        guard status == errSecSuccess, let cert else {
            throw MacIdentityError.keychainError(status)
        }
        return cert
    }

    static func derData(of certificate: SecCertificate) throws -> Data {
        SecCertificateCopyData(certificate) as Data
    }

    static func fingerprint(of identity: SecIdentity) throws -> [UInt8] {
        let cert = try certificate(for: identity)
        let der = try derData(of: cert)
        return sha256Fingerprint(derCertificate: der)
    }


    private static func findInKeychain() throws -> SecIdentity? {
        guard let expectedFingerprint = try loadReferenceFingerprint() else { return nil }
        let query = candidateCertificateQuery()
        var result: CFTypeRef?
        let status = SecItemCopyMatching(query as CFDictionary, &result)
        if status == errSecItemNotFound {
            return nil
        }
        guard status == errSecSuccess else {
            throw MacIdentityError.keychainError(status)
        }
        guard let certificates = result as? [SecCertificate] else { return nil }
        guard let certificate = certificates.first(where: {
            sha256Fingerprint(derCertificate: SecCertificateCopyData($0) as Data) == expectedFingerprint
        }) else { return nil }

        var identity: SecIdentity?
        let identityStatus = SecIdentityCreateWithCertificate(nil, certificate, &identity)
        guard identityStatus == errSecSuccess, let identity else {
            throw MacIdentityError.identityReferenceCorrupt
        }
        return identity
    }

    static func candidateCertificateQuery() -> [String: Any] {
        [
            kSecClass as String: kSecClassCertificate,
            kSecAttrLabel as String: identityCertificateLabel,
            kSecReturnRef as String: true,
            kSecMatchLimit as String: kSecMatchLimitAll,
        ]
    }


    private static func generateAndStore() throws -> SecIdentity {
        macIdentityLogger.notice("Generating a new TLS identity")
        let tempDir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: tempDir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: tempDir) }

        let keyPath = tempDir.appendingPathComponent("key.pem").path
        let certPath = tempDir.appendingPathComponent("cert.pem").path
        let p12Path = tempDir.appendingPathComponent("identity.p12").path
        let password = UUID().uuidString

        macIdentityLogger.notice("Generating a named-curve P-256 TLS key")
        let privateKey = P256.Signing.PrivateKey()
        try Data(privateKey.pemRepresentation.utf8).write(
            to: URL(fileURLWithPath: keyPath),
            options: .atomic
        )
        macIdentityLogger.notice("Generating TLS certificate")
        try runOpenssl([
            "req", "-x509", "-new", "-key", keyPath,
            "-out", certPath, "-days", "3650",
            "-subj", "/CN=\(identityCertificateLabel)",
        ])
        macIdentityLogger.notice("Exporting TLS identity as PKCS12")
        try runOpenssl([
            "pkcs12", "-export", "-inkey", keyPath, "-in", certPath,
            "-out", p12Path, "-passout", "pass:\(password)", "-name", keychainLabel,
        ])

        let p12Data = try Data(contentsOf: URL(fileURLWithPath: p12Path))
        macIdentityLogger.notice("Importing TLS identity into Keychain")
        let identity = try importPKCS12(
            p12Data,
            password: password,
            access: try currentApplicationAccess()
        )
        macIdentityLogger.notice("TLS identity imported")
        try saveReferenceFingerprint(fingerprint(of: identity))
        macIdentityLogger.notice("TLS identity reference saved")
        return identity
    }

    private static func runOpenssl(_ arguments: [String]) throws {
        let candidates = ["/usr/local/bin/openssl", "/opt/homebrew/bin/openssl", "/usr/bin/openssl"]
        guard let opensslPath = candidates.first(where: { FileManager.default.isExecutableFile(atPath: $0) }) else {
            throw MacIdentityError.opensslNotFound
        }

        let process = Process()
        process.executableURL = URL(fileURLWithPath: opensslPath)
        process.arguments = arguments
        let stderrPipe = Pipe()
        process.standardError = stderrPipe
        process.standardOutput = Pipe()

        try process.run()
        process.waitUntilExit()

        guard process.terminationStatus == 0 else {
            let errorData = stderrPipe.fileHandleForReading.readDataToEndOfFile()
            let message = String(data: errorData, encoding: .utf8) ?? "unknown error"
            throw MacIdentityError.opensslFailed(message)
        }
    }

    private static func importPKCS12(
        _ data: Data,
        password: String,
        access: SecAccess
    ) throws -> SecIdentity {
        let options: [String: Any] = [
            kSecImportExportPassphrase as String: password,
            kSecImportExportAccess as String: access,
        ]
        var result: CFArray?
        let status = SecPKCS12Import(data as CFData, options as CFDictionary, &result)
        guard status == errSecSuccess, let items = result as? [[String: Any]], let first = items.first else {
            throw MacIdentityError.pkcs12ImportFailed(status)
        }
        guard let identity = first[kSecImportItemIdentity as String] else {
            throw MacIdentityError.noIdentityInImportResult
        }
        return (identity as! SecIdentity)
    }

    private static func currentApplicationAccess() throws -> SecAccess {
        var trustedApplication: SecTrustedApplication?
        let trustedStatus = SecTrustedApplicationCreateFromPath(nil, &trustedApplication)
        guard trustedStatus == errSecSuccess, let trustedApplication else {
            throw MacIdentityError.keychainError(trustedStatus)
        }

        var access: SecAccess?
        let accessStatus = SecAccessCreate(
            keychainLabel as NSString,
            [trustedApplication] as CFArray,
            &access
        )
        guard accessStatus == errSecSuccess, let access else {
            throw MacIdentityError.keychainError(accessStatus)
        }
        return access
    }

    private static func loadReferenceFingerprint() throws -> [UInt8]? {
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: referenceService,
            kSecAttrAccount as String: referenceAccount,
            kSecReturnData as String: true,
            kSecMatchLimit as String: kSecMatchLimitOne,
        ]
        var result: CFTypeRef?
        let status = SecItemCopyMatching(query as CFDictionary, &result)
        if status == errSecItemNotFound { return nil }
        guard status == errSecSuccess, let data = result as? Data else {
            throw MacIdentityError.keychainError(status)
        }
        guard data.count == fingerprintSizeBytes else { throw MacIdentityError.identityReferenceCorrupt }
        return Array(data)
    }

    private static func saveReferenceFingerprint(_ fingerprint: [UInt8]) throws {
        let query: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: referenceService,
            kSecAttrAccount as String: referenceAccount,
        ]
        SecItemDelete(query as CFDictionary)
        var item = query
        item[kSecValueData as String] = Data(fingerprint)
        item[kSecAttrLabel as String] = keychainLabel
        let status = SecItemAdd(item as CFDictionary, nil)
        guard status == errSecSuccess else { throw MacIdentityError.keychainError(status) }
    }
}
