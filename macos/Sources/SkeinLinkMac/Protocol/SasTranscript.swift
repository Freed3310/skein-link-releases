import Foundation
import CryptoKit

private let sasDomainSeparator: [UInt8] = Array("SkeinLink-SAS-v1".utf8)

enum SasTranscriptError: Error {
    case wrongSize(field: String, expected: Int, actual: Int)
}

func computeSasTranscript(nonce: [UInt8], macIdentityBytes: [UInt8], androidIdentityBytes: [UInt8]) throws -> [UInt8] {
    guard nonce.count == pairingNonceSizeBytes else {
        throw SasTranscriptError.wrongSize(field: "nonce", expected: pairingNonceSizeBytes, actual: nonce.count)
    }
    guard macIdentityBytes.count == fingerprintSizeBytes else {
        throw SasTranscriptError.wrongSize(field: "macIdentityBytes", expected: fingerprintSizeBytes, actual: macIdentityBytes.count)
    }
    guard androidIdentityBytes.count == fingerprintSizeBytes else {
        throw SasTranscriptError.wrongSize(field: "androidIdentityBytes", expected: fingerprintSizeBytes, actual: androidIdentityBytes.count)
    }

    var hasher = SHA256()
    hasher.update(data: Data(sasDomainSeparator))
    hasher.update(data: Data(nonce))
    hasher.update(data: Data(macIdentityBytes))
    hasher.update(data: Data(androidIdentityBytes))
    return Array(hasher.finalize())
}

private let shortCodeAlphabet = Array("ABCDEFGHJKLMNPQRSTUVWXYZ23456789")
private let shortCodeLength = 6

func deriveShortCode(_ fingerprint: [UInt8]) -> String {
    precondition(fingerprint.count >= 4, "Fingerprint too short to derive a short code")

    var bits: UInt64 = 0
    for i in 0..<4 {
        bits = (bits << 8) | UInt64(fingerprint[i])
    }
    bits <<= 8

    var result = ""
    result.reserveCapacity(shortCodeLength)
    for i in 0..<shortCodeLength {
        let shift = 40 - 5 * (i + 1)
        let index = Int((bits >> UInt64(shift)) & 0x1F)
        result.append(shortCodeAlphabet[index])
    }
    return result
}
