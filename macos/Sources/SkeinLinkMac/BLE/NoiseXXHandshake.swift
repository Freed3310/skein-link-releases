import CryptoKit
import Foundation

enum NoiseHandshakeError: Error, CustomStringConvertible {
    case invalidState(String)
    case invalidMessage(String)
    case authenticationFailed
    case missingRemoteKey(String)
    case nonceExhausted

    var description: String {
        switch self {
        case let .invalidState(value): return "Noise XX invalid state: \(value)"
        case let .invalidMessage(value): return "Noise XX invalid message: \(value)"
        case .authenticationFailed: return "Noise XX handshake authentication failed"
        case let .missingRemoteKey(value): return "Noise XX remote \(value) key is missing"
        case .nonceExhausted: return "Noise XX nonce exhausted"
        }
    }
}

final class NoiseXXHandshake {
    enum Role {
        case initiator
        case responder
    }

    private enum Action: String {
        case writeOne
        case readOne
        case writeTwo
        case readTwo
        case writeThree
        case readThree
        case complete
    }

    static let protocolName = "Noise_XX_25519_ChaChaPoly_SHA256"

    private let role: Role
    private let localStatic: BleX25519KeyPair
    private let localEphemeral: BleX25519KeyPair
    private let remoteKeys = NoiseRemoteKeys()
    private var symmetric: NoiseSymmetricState
    private var action: Action

    private init(
        role: Role,
        localStatic: BleX25519KeyPair,
        localEphemeral: BleX25519KeyPair,
        prologue: Data
    ) {
        self.role = role
        self.localStatic = localStatic
        self.localEphemeral = localEphemeral
        symmetric = NoiseSymmetricState(protocolName: Self.protocolName, prologue: prologue)
        action = role == .initiator ? .writeOne : .readOne
    }

    static func initiator(
        localStatic: BleX25519KeyPair,
        prologue: Data,
        localEphemeral: BleX25519KeyPair = BleX25519KeyPair()
    ) -> NoiseXXHandshake {
        NoiseXXHandshake(
            role: .initiator,
            localStatic: localStatic,
            localEphemeral: localEphemeral,
            prologue: prologue
        )
    }

    static func responder(
        localStatic: BleX25519KeyPair,
        prologue: Data,
        localEphemeral: BleX25519KeyPair = BleX25519KeyPair()
    ) -> NoiseXXHandshake {
        NoiseXXHandshake(
            role: .responder,
            localStatic: localStatic,
            localEphemeral: localEphemeral,
            prologue: prologue
        )
    }

    var isComplete: Bool { action == .complete }
    var remoteStaticPublicKey: Data? { remoteKeys.staticRaw }

    func writeMessage(payload: Data = Data()) throws -> Data {
        switch action {
        case .writeOne: return try writeMessageOne(payload)
        case .writeTwo: return try writeMessageTwo(payload)
        case .writeThree: return try writeMessageThree(payload)
        default: throw NoiseHandshakeError.invalidState("not ready to write at \(action.rawValue)")
        }
    }

    func readMessage(_ message: Data) throws -> Data {
        switch action {
        case .readOne: return try readMessageOne(message)
        case .readTwo: return try readMessageTwo(message)
        case .readThree: return try readMessageThree(message)
        default: throw NoiseHandshakeError.invalidState("not ready to read at \(action.rawValue)")
        }
    }

    func handshakeHash() throws -> Data {
        guard isComplete else { throw NoiseHandshakeError.invalidState("handshake is not complete") }
        return symmetric.handshakeHash
    }

    func splitKeys() throws -> BleSessionKeys {
        guard isComplete else { throw NoiseHandshakeError.invalidState("handshake is not complete") }
        let (initiatorToResponder, responderToInitiator) = symmetric.split()
        return role == .initiator
            ? BleSessionKeys(sendKey: initiatorToResponder, receiveKey: responderToInitiator)
            : BleSessionKeys(sendKey: responderToInitiator, receiveKey: initiatorToResponder)
    }

    private func writeMessageOne(_ payload: Data) throws -> Data {
        symmetric.mixHash(localEphemeral.publicKeyRaw)
        action = .readTwo
        return localEphemeral.publicKeyRaw + (try symmetric.encryptAndHash(payload))
    }

    private func readMessageOne(_ message: Data) throws -> Data {
        try requireNoiseMessageSize(message, minimum: 32, label: "message 1")
        let ephemeralRaw = message.prefix(32)
        try remoteKeys.setEphemeral(Data(ephemeralRaw))
        symmetric.mixHash(Data(ephemeralRaw))
        let payload = try symmetric.decryptAndHash(Data(message.dropFirst(32)))
        action = .writeTwo
        return payload
    }

    private func writeMessageTwo(_ payload: Data) throws -> Data {
        let remoteEphemeral = try remoteKeys.requireEphemeral()
        symmetric.mixHash(localEphemeral.publicKeyRaw)
        symmetric.mixKey(try noiseAgreement(localEphemeral.privateKey, remoteEphemeral))
        let encryptedStatic = try symmetric.encryptAndHash(localStatic.publicKeyRaw)
        symmetric.mixKey(try noiseAgreement(localStatic.privateKey, remoteEphemeral))
        let encryptedPayload = try symmetric.encryptAndHash(payload)
        action = .readThree
        return localEphemeral.publicKeyRaw + encryptedStatic + encryptedPayload
    }

    private func readMessageTwo(_ message: Data) throws -> Data {
        try requireNoiseMessageSize(message, minimum: 96, label: "message 2")
        let ephemeralRaw = Data(message.prefix(32))
        try remoteKeys.setEphemeral(ephemeralRaw)
        symmetric.mixHash(ephemeralRaw)
        symmetric.mixKey(try noiseAgreement(localEphemeral.privateKey, remoteKeys.requireEphemeral()))

        try remoteKeys.setStatic(try symmetric.decryptAndHash(message.subdata(in: 32..<80)))
        symmetric.mixKey(try noiseAgreement(localEphemeral.privateKey, remoteKeys.requireStatic()))
        let payload = try symmetric.decryptAndHash(Data(message.dropFirst(80)))
        action = .writeThree
        return payload
    }

    private func writeMessageThree(_ payload: Data) throws -> Data {
        let encryptedStatic = try symmetric.encryptAndHash(localStatic.publicKeyRaw)
        symmetric.mixKey(try noiseAgreement(localStatic.privateKey, remoteKeys.requireEphemeral()))
        let encryptedPayload = try symmetric.encryptAndHash(payload)
        action = .complete
        return encryptedStatic + encryptedPayload
    }

    private func readMessageThree(_ message: Data) throws -> Data {
        try requireNoiseMessageSize(message, minimum: 64, label: "message 3")
        try remoteKeys.setStatic(try symmetric.decryptAndHash(Data(message.prefix(48))))
        symmetric.mixKey(try noiseAgreement(localEphemeral.privateKey, remoteKeys.requireStatic()))
        let payload = try symmetric.decryptAndHash(Data(message.dropFirst(48)))
        action = .complete
        return payload
    }
}

private final class NoiseRemoteKeys {
    private var ephemeral: Curve25519.KeyAgreement.PublicKey?
    private var staticKey: Curve25519.KeyAgreement.PublicKey?
    private(set) var staticRaw: Data?

    func setEphemeral(_ raw: Data) throws {
        ephemeral = try decodeNoisePublicKey(raw)
    }

    func setStatic(_ raw: Data) throws {
        guard raw.count == 32 else {
            throw NoiseHandshakeError.invalidMessage("decrypted static key has \(raw.count) bytes")
        }
        staticKey = try decodeNoisePublicKey(raw)
        staticRaw = raw
    }

    func requireEphemeral() throws -> Curve25519.KeyAgreement.PublicKey {
        guard let ephemeral else { throw NoiseHandshakeError.missingRemoteKey("ephemeral") }
        return ephemeral
    }

    func requireStatic() throws -> Curve25519.KeyAgreement.PublicKey {
        guard let staticKey else { throw NoiseHandshakeError.missingRemoteKey("static") }
        return staticKey
    }
}

private struct NoiseSymmetricState {
    private var chainingKey: Data
    private var hash: Data
    private var cipherKey: Data?
    private var nonce: UInt64 = 0

    init(protocolName: String, prologue: Data) {
        let protocolBytes = Data(protocolName.utf8)
        hash = protocolBytes.count <= 32
            ? protocolBytes + Data(repeating: 0, count: 32 - protocolBytes.count)
            : noiseSha256(protocolBytes)
        chainingKey = hash
        mixHash(prologue)
    }

    var handshakeHash: Data { hash }

    mutating func mixHash(_ data: Data) {
        hash = noiseSha256(hash + data)
    }

    mutating func mixKey(_ inputKeyMaterial: Data) {
        let outputs = noiseHkdf(chainingKey: chainingKey, inputKeyMaterial: inputKeyMaterial, outputCount: 2)
        chainingKey = outputs[0]
        cipherKey = outputs[1]
        nonce = 0
    }

    mutating func encryptAndHash(_ plaintext: Data) throws -> Data {
        let ciphertext: Data
        if let cipherKey {
            ciphertext = try noiseEncrypt(key: cipherKey, counter: nonce, associatedData: hash, plaintext: plaintext)
            nonce = try incremented(nonce)
        } else {
            ciphertext = plaintext
        }
        mixHash(ciphertext)
        return ciphertext
    }

    mutating func decryptAndHash(_ ciphertext: Data) throws -> Data {
        let plaintext: Data
        if let cipherKey {
            plaintext = try noiseDecrypt(key: cipherKey, counter: nonce, associatedData: hash, ciphertext: ciphertext)
            nonce = try incremented(nonce)
        } else {
            plaintext = ciphertext
        }
        mixHash(ciphertext)
        return plaintext
    }

    func split() -> (Data, Data) {
        let outputs = noiseHkdf(chainingKey: chainingKey, inputKeyMaterial: Data(), outputCount: 2)
        return (outputs[0], outputs[1])
    }
}

private func requireNoiseMessageSize(_ message: Data, minimum: Int, label: String) throws {
    guard message.count >= minimum else {
        throw NoiseHandshakeError.invalidMessage("\(label) is too short: \(message.count), expected at least \(minimum)")
    }
}

private func decodeNoisePublicKey(_ raw: Data) throws -> Curve25519.KeyAgreement.PublicKey {
    guard raw.count == 32 else {
        throw NoiseHandshakeError.invalidMessage("X25519 key has \(raw.count) bytes")
    }
    do {
        return try Curve25519.KeyAgreement.PublicKey(rawRepresentation: raw)
    } catch {
        throw NoiseHandshakeError.invalidMessage("invalid X25519 public key")
    }
}

private func noiseAgreement(
    _ privateKey: Curve25519.KeyAgreement.PrivateKey,
    _ publicKey: Curve25519.KeyAgreement.PublicKey
) throws -> Data {
    do {
        let secret = try privateKey.sharedSecretFromKeyAgreement(with: publicKey)
        let data = secret.withUnsafeBytes { Data($0) }
        guard data.contains(where: { $0 != 0 }) else {
            throw NoiseHandshakeError.invalidMessage("low-order X25519 public key")
        }
        return data
    } catch let error as NoiseHandshakeError {
        throw error
    } catch {
        throw NoiseHandshakeError.invalidMessage("X25519 agreement failed")
    }
}

private func noiseEncrypt(
    key: Data,
    counter: UInt64,
    associatedData: Data,
    plaintext: Data
) throws -> Data {
    do {
        let sealed = try ChaChaPoly.seal(
            plaintext,
            using: SymmetricKey(data: key),
            nonce: try ChaChaPoly.Nonce(data: noiseNonce(counter)),
            authenticating: associatedData
        )
        return sealed.ciphertext + sealed.tag
    } catch {
        throw NoiseHandshakeError.authenticationFailed
    }
}

private func noiseDecrypt(
    key: Data,
    counter: UInt64,
    associatedData: Data,
    ciphertext: Data
) throws -> Data {
    guard ciphertext.count >= 16 else { throw NoiseHandshakeError.authenticationFailed }
    do {
        let box = try ChaChaPoly.SealedBox(
            nonce: ChaChaPoly.Nonce(data: noiseNonce(counter)),
            ciphertext: ciphertext.dropLast(16),
            tag: ciphertext.suffix(16)
        )
        return try ChaChaPoly.open(box, using: SymmetricKey(data: key), authenticating: associatedData)
    } catch {
        throw NoiseHandshakeError.authenticationFailed
    }
}

private func noiseNonce(_ counter: UInt64) -> Data {
    var bytes = Data(repeating: 0, count: 12)
    for index in 0..<8 {
        bytes[4 + index] = UInt8((counter >> UInt64(8 * index)) & 0xFF)
    }
    return bytes
}

private func incremented(_ value: UInt64) throws -> UInt64 {
    guard value != UInt64.max else { throw NoiseHandshakeError.nonceExhausted }
    return value + 1
}

private func noiseHkdf(chainingKey: Data, inputKeyMaterial: Data, outputCount: Int) -> [Data] {
    let temporaryKey = noiseHmac(key: chainingKey, data: inputKeyMaterial)
    var outputs: [Data] = []
    var previous = Data()
    for index in 1...outputCount {
        previous = noiseHmac(key: temporaryKey, data: previous + Data([UInt8(index)]))
        outputs.append(previous)
    }
    return outputs
}

private func noiseHmac(key: Data, data: Data) -> Data {
    Data(HMAC<SHA256>.authenticationCode(for: data, using: SymmetricKey(data: key)))
}

private func noiseSha256(_ data: Data) -> Data {
    Data(SHA256.hash(data: data))
}
