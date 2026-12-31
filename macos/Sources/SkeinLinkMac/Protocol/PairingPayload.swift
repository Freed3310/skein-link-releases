import Foundation

let currentPairingProtocolVersion = 1

let maxPairingOfferLifetimeMs: Int64 = 10 * 60 * 1000

private let maxStringFieldLength = 128

struct PairingPayload {
    let protocolVersion: Int
    let macDeviceId: String
    let macName: String
    let macHost: String
    let macPort: Int
    let macCertFingerprint: String
    let pairingNonce: String
    let expiresAt: Int64
    let macBleStaticKey: String?
    let peerPlatform: String?

    init(
        protocolVersion: Int,
        macDeviceId: String,
        macName: String,
        macHost: String,
        macPort: Int,
        macCertFingerprint: String,
        pairingNonce: String,
        expiresAt: Int64,
        macBleStaticKey: String? = nil,
        peerPlatform: String? = nil
    ) throws {
        guard protocolVersion > 0 else {
            throw ProtocolError.invalidPairingPayload("protocolVersion must be positive")
        }
        guard !macDeviceId.isEmpty, macDeviceId.count <= maxStringFieldLength else {
            throw ProtocolError.invalidPairingPayload("macDeviceId must be non-blank and at most \(maxStringFieldLength) chars")
        }
        guard !macName.isEmpty, macName.count <= maxStringFieldLength else {
            throw ProtocolError.invalidPairingPayload("macName must be non-blank and at most \(maxStringFieldLength) chars")
        }
        guard !macHost.isEmpty, macHost.count <= maxStringFieldLength else {
            throw ProtocolError.invalidPairingPayload("macHost must be non-blank and at most \(maxStringFieldLength) chars")
        }
        guard (1...65535).contains(macPort) else {
            throw ProtocolError.invalidPairingPayload("macPort must be a valid TCP port (1..65535), was \(macPort)")
        }
        guard let fingerprintBytes = try? HexColon.decode(macCertFingerprint), fingerprintBytes.count == fingerprintSizeBytes else {
            throw ProtocolError.invalidPairingPayload("macCertFingerprint must be a valid \(fingerprintSizeBytes)-byte hex fingerprint")
        }
        guard let nonceBytes = try? HexColon.decode(pairingNonce), nonceBytes.count == pairingNonceSizeBytes else {
            throw ProtocolError.invalidPairingPayload("pairingNonce must be a valid \(pairingNonceSizeBytes)-byte hex nonce")
        }
        guard expiresAt > 0 else {
            throw ProtocolError.invalidPairingPayload("expiresAt must be a positive epoch-millis timestamp, was \(expiresAt)")
        }
        if let macBleStaticKey {
            guard let bleKeyBytes = try? HexColon.decode(macBleStaticKey), bleKeyBytes.count == bleKeySizeBytes else {
                throw ProtocolError.invalidPairingPayload("macBleStaticKey must be a valid \(bleKeySizeBytes)-byte hex key")
            }
        }
        if let peerPlatform {
            let trimmed = peerPlatform.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmed.isEmpty, peerPlatform.count <= maxStringFieldLength else {
                throw ProtocolError.invalidPairingPayload("peerPlatform must be non-blank and at most \(maxStringFieldLength) chars")
            }
        }

        self.protocolVersion = protocolVersion
        self.macDeviceId = macDeviceId
        self.macName = macName
        self.macHost = macHost
        self.macPort = macPort
        self.macCertFingerprint = macCertFingerprint
        self.pairingNonce = pairingNonce
        self.expiresAt = expiresAt
        self.macBleStaticKey = macBleStaticKey
        self.peerPlatform = peerPlatform
    }

    func isExpired(nowMillis: Int64 = Int64(Date().timeIntervalSince1970 * 1000)) -> Bool {
        nowMillis >= expiresAt
    }

    var cbor: CBORValue {
        var fields: [(String, CBORValue)] = [
            ("protocolVersion", .uint(UInt64(protocolVersion))),
            ("macDeviceId", .text(macDeviceId)),
            ("macName", .text(macName)),
            ("macHost", .text(macHost)),
            ("macPort", .uint(UInt64(macPort))),
            ("macCertFingerprint", .text(macCertFingerprint)),
            ("pairingNonce", .text(pairingNonce)),
            ("expiresAt", .uint(UInt64(expiresAt))),
        ]
        if let macBleStaticKey {
            fields.append(("macBleStaticKey", .text(macBleStaticKey)))
        }
        if let peerPlatform {
            fields.append(("peerPlatform", .text(peerPlatform)))
        }
        return .map(fields)
    }

    func encoded() -> Data {
        CBOR.encode(cbor)
    }

    static func decode(_ data: Data) throws -> PairingPayload {
        let value = try CBOR.decode(data)
        guard
            let protocolVersion = value.field("protocolVersion")?.uintValue,
            let macDeviceId = value.field("macDeviceId")?.textValue,
            let macName = value.field("macName")?.textValue,
            let macHost = value.field("macHost")?.textValue,
            let macPort = value.field("macPort")?.uintValue,
            let macCertFingerprint = value.field("macCertFingerprint")?.textValue,
            let pairingNonce = value.field("pairingNonce")?.textValue,
            let expiresAt = value.field("expiresAt")?.uintValue
        else {
            throw ProtocolError.invalidPairingPayload("missing or wrong-typed field in decoded CBOR")
        }

        guard
            let exactProtocolVersion = Int(exactly: protocolVersion),
            let exactPort = Int(exactly: macPort),
            let exactExpiresAt = Int64(exactly: expiresAt)
        else {
            throw ProtocolError.invalidPairingPayload("integer field is out of range")
        }
        let payload = try PairingPayload(
            protocolVersion: exactProtocolVersion,
            macDeviceId: macDeviceId,
            macName: macName,
            macHost: macHost,
            macPort: exactPort,
            macCertFingerprint: macCertFingerprint,
            pairingNonce: pairingNonce,
            expiresAt: exactExpiresAt,
            macBleStaticKey: value.field("macBleStaticKey")?.textValue,
            peerPlatform: value.field("peerPlatform")?.textValue
        )
        guard payload.protocolVersion == currentPairingProtocolVersion else {
            throw ProtocolError.unsupportedProtocolVersion(found: payload.protocolVersion, supported: currentPairingProtocolVersion)
        }
        return payload
    }
}
