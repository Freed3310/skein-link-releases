import CryptoKit
import Foundation

enum BleCryptoError: Error, CustomStringConvertible {
    case invalidKeyLength(Int)
    case invalidCiphertext
    case counterExhausted

    var description: String {
        switch self {
        case let .invalidKeyLength(length): return "X25519 key must be 32 bytes, was \(length)"
        case .invalidCiphertext: return "BLE ciphertext failed authentication"
        case .counterExhausted: return "BLE message nonce counter exhausted"
        }
    }
}

struct BleX25519KeyPair {
    let privateKey: Curve25519.KeyAgreement.PrivateKey

    init() {
        privateKey = Curve25519.KeyAgreement.PrivateKey()
    }

    init(privateKeyRaw: Data) throws {
        guard privateKeyRaw.count == 32 else { throw BleCryptoError.invalidKeyLength(privateKeyRaw.count) }
        privateKey = try Curve25519.KeyAgreement.PrivateKey(rawRepresentation: privateKeyRaw)
    }

    var privateKeyRaw: Data { privateKey.rawRepresentation }
    var publicKeyRaw: Data { privateKey.publicKey.rawRepresentation }
}

struct BleSessionKeys {
    let sendKey: Data
    let receiveKey: Data
}

enum SessionDomain {
    static let ble = Data("SkeinLink-BLE-Session-v1".utf8)
    static let usb = Data("SkeinLink-USB-Session-v1".utf8)
    static let cloud = Data("SkeinLink-Cloud-Session-v1".utf8)
    static let bleV2 = Data("SkeinLink-BLE-Session-v2".utf8)
    static let usbV2 = Data("SkeinLink-USB-Session-v2".utf8)
    static let cloudV2 = Data("SkeinLink-Cloud-Session-v2".utf8)
}

final class BleSessionCipher {
    private let key: SymmetricKey
    private let associatedData: Data
    private var encryptionCounter: UInt64 = 0
    private var lastDecryptedCounter: UInt64?

    init(
        key: Data,
        associatedData: Data = Data(),
        initialEncryptionCounter: UInt64 = 0
    ) throws {
        guard key.count == 32 else { throw BleCryptoError.invalidKeyLength(key.count) }
        self.key = SymmetricKey(data: key)
        self.associatedData = associatedData
        encryptionCounter = initialEncryptionCounter
    }

    func encrypt(_ plaintext: Data) throws -> Data {
        guard encryptionCounter != UInt64.max else { throw BleCryptoError.counterExhausted }
        let nonceBytes = nonce(for: encryptionCounter)
        encryptionCounter += 1
        let nonce = try ChaChaPoly.Nonce(data: nonceBytes)
        let sealed = try ChaChaPoly.seal(plaintext, using: key, nonce: nonce, authenticating: associatedData)
        return sealed.combined
    }

    func decrypt(_ frame: Data) throws -> Data {
        guard frame.count >= 28 else { throw BleCryptoError.invalidCiphertext }
        guard let receivedCounter = counter(from: frame.prefix(12)) else {
            throw BleCryptoError.invalidCiphertext
        }
        if let lastDecryptedCounter, receivedCounter <= lastDecryptedCounter {
            throw BleCryptoError.invalidCiphertext
        }
        do {
            let plaintext = try ChaChaPoly.open(
                ChaChaPoly.SealedBox(combined: frame),
                using: key,
                authenticating: associatedData
            )
            lastDecryptedCounter = receivedCounter
            return plaintext
        } catch {
            throw BleCryptoError.invalidCiphertext
        }
    }

    private func nonce(for counter: UInt64) -> Data {
        var nonceBytes = Data(repeating: 0, count: 12)
        for index in 0..<8 {
            nonceBytes[11 - index] = UInt8((counter >> UInt64(8 * index)) & 0xFF)
        }
        return nonceBytes
    }

    private func counter(from nonce: Data.SubSequence) -> UInt64? {
        let bytes = [UInt8](nonce)
        guard bytes.count == 12, bytes.prefix(4).allSatisfy({ $0 == 0 }) else { return nil }
        return bytes.suffix(8).reduce(0) { ($0 << 8) | UInt64($1) }
    }
}
