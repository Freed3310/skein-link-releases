import Foundation
import CryptoKit

enum HexColon {
    static func encode(_ bytes: [UInt8]) -> String {
        bytes.map { String(format: "%02X", $0) }.joined(separator: ":")
    }

    static func decode(_ hex: String) throws -> [UInt8] {
        let parts = hex.split(separator: ":", omittingEmptySubsequences: false)
        var bytes: [UInt8] = []
        bytes.reserveCapacity(parts.count)
        for part in parts {
            guard part.count == 2, let byte = UInt8(part, radix: 16) else {
                throw ProtocolError.invalidHex(hex)
            }
            bytes.append(byte)
        }
        return bytes
    }
}

enum ProtocolError: Error, CustomStringConvertible {
    case invalidHex(String)
    case invalidPairingPayload(String)
    case unsupportedProtocolVersion(found: Int, supported: Int)

    var description: String {
        switch self {
        case let .invalidHex(s): return "Not valid colon-separated hex: \(s)"
        case let .invalidPairingPayload(reason): return "Invalid pairing payload: \(reason)"
        case let .unsupportedProtocolVersion(found, supported):
            return "Unsupported protocol version \(found) (this build supports \(supported))"
        }
    }
}

let fingerprintSizeBytes = 32

let pairingNonceSizeBytes = 32

let bleKeySizeBytes = 32

func sha256Fingerprint(derCertificate: Data) -> [UInt8] {
    let digest = SHA256.hash(data: derCertificate)
    return Array(digest)
}
