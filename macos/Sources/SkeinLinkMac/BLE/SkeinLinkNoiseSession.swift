import Foundation

struct SkeinLinkNoiseSession {
    let sendCipher: BleSessionCipher
    let receiveCipher: BleSessionCipher
    let remoteStaticPublicKey: Data
    let handshakeHash: Data
}

struct SkeinLinkNoiseResponderFinished {
    let message: Data
    let session: SkeinLinkNoiseSession
}

final class SkeinLinkNoiseInitiator {
    private let domain: Data
    private let expectedRemoteStaticPublicKey: Data?
    private let handshake: NoiseXXHandshake
    private var pendingSession: SkeinLinkNoiseSession?

    var remoteStaticPublicKey: Data? { handshake.remoteStaticPublicKey }

    init(
        localStatic: BleX25519KeyPair,
        domain: Data,
        expectedRemoteStaticPublicKey: Data?,
        localEphemeral: BleX25519KeyPair = BleX25519KeyPair()
    ) throws {
        self.domain = domain
        self.expectedRemoteStaticPublicKey = expectedRemoteStaticPublicKey
        handshake = NoiseXXHandshake.initiator(
            localStatic: localStatic,
            prologue: try skeinLinkNoisePrologue(domain),
            localEphemeral: localEphemeral
        )
    }

    func messageOne() throws -> Data {
        try encodeNoiseEnvelope(.one, body: handshake.writeMessage())
    }

    func receiveMessageTwo(_ message: Data) throws -> Data {
        _ = try handshake.readMessage(decodeNoiseEnvelope(message, expectedType: .two))
        try verifyRemoteIdentity(handshake.remoteStaticPublicKey, expected: expectedRemoteStaticPublicKey)
        let messageThree = try handshake.writeMessage()
        pendingSession = try completedSession(handshake, domain: domain)
        return try encodeNoiseEnvelope(.three, body: messageThree)
    }

    func receiveFinished(_ message: Data) throws -> SkeinLinkNoiseSession {
        guard let session = pendingSession else {
            throw NoiseHandshakeError.invalidState("message 3 has not been sent")
        }
        let plaintext = try session.receiveCipher.decrypt(decodeNoiseEnvelope(message, expectedType: .finished))
        guard constantTimeEqual(plaintext, skeinLinkNoiseFinished(session.handshakeHash)) else {
            throw NoiseHandshakeError.authenticationFailed
        }
        pendingSession = nil
        return session
    }
}

final class SkeinLinkNoiseResponder {
    private let domain: Data
    private let expectedRemoteStaticPublicKey: Data?
    private let handshake: NoiseXXHandshake

    init(
        localStatic: BleX25519KeyPair,
        domain: Data,
        expectedRemoteStaticPublicKey: Data?,
        localEphemeral: BleX25519KeyPair = BleX25519KeyPair()
    ) throws {
        self.domain = domain
        self.expectedRemoteStaticPublicKey = expectedRemoteStaticPublicKey
        handshake = NoiseXXHandshake.responder(
            localStatic: localStatic,
            prologue: try skeinLinkNoisePrologue(domain),
            localEphemeral: localEphemeral
        )
    }

    func receiveMessageOne(_ message: Data) throws -> Data {
        _ = try handshake.readMessage(decodeNoiseEnvelope(message, expectedType: .one))
        return try encodeNoiseEnvelope(.two, body: handshake.writeMessage())
    }

    func receiveMessageThree(_ message: Data) throws -> SkeinLinkNoiseResponderFinished {
        _ = try handshake.readMessage(decodeNoiseEnvelope(message, expectedType: .three))
        try verifyRemoteIdentity(handshake.remoteStaticPublicKey, expected: expectedRemoteStaticPublicKey)
        let session = try completedSession(handshake, domain: domain)
        let finished = try session.sendCipher.encrypt(skeinLinkNoiseFinished(session.handshakeHash))
        return SkeinLinkNoiseResponderFinished(
            message: try encodeNoiseEnvelope(.finished, body: finished),
            session: session
        )
    }
}

private enum NoiseEnvelopeType: UInt8 {
    case one = 1
    case two = 2
    case three = 3
    case finished = 4

    var bodySize: Int {
        switch self {
        case .one: return 32
        case .two: return 96
        case .three: return 64
        case .finished: return 85
        }
    }
}

private func encodeNoiseEnvelope(_ type: NoiseEnvelopeType, body: Data) throws -> Data {
    guard body.count == type.bodySize else {
        throw NoiseHandshakeError.invalidMessage(
            "envelope type \(type.rawValue) body has \(body.count) bytes, expected \(type.bodySize)"
        )
    }
    return noiseEnvelopeMagic + Data([type.rawValue]) + body
}

private func decodeNoiseEnvelope(_ message: Data, expectedType: NoiseEnvelopeType) throws -> Data {
    let expectedSize = noiseEnvelopeMagic.count + 1 + expectedType.bodySize
    guard message.count == expectedSize, message.prefix(noiseEnvelopeMagic.count) == noiseEnvelopeMagic else {
        throw NoiseHandshakeError.invalidMessage("envelope has invalid magic or size")
    }
    guard message[noiseEnvelopeMagic.count] == expectedType.rawValue else {
        throw NoiseHandshakeError.invalidMessage("envelope is out of order")
    }
    return Data(message.dropFirst(noiseEnvelopeMagic.count + 1))
}

private func completedSession(_ handshake: NoiseXXHandshake, domain: Data) throws -> SkeinLinkNoiseSession {
    let keys = try handshake.splitKeys()
    let hash = try handshake.handshakeHash()
    let associatedData = try skeinLinkNoiseAssociatedData(hash, domain: domain)
    guard let remoteStaticPublicKey = handshake.remoteStaticPublicKey else {
        throw NoiseHandshakeError.missingRemoteKey("static")
    }
    return SkeinLinkNoiseSession(
        sendCipher: try BleSessionCipher(key: keys.sendKey, associatedData: associatedData),
        receiveCipher: try BleSessionCipher(key: keys.receiveKey, associatedData: associatedData),
        remoteStaticPublicKey: remoteStaticPublicKey,
        handshakeHash: hash
    )
}

private func verifyRemoteIdentity(_ actual: Data?, expected: Data?) throws {
    if let expected, !constantTimeEqual(actual ?? Data(), expected) {
        throw NoiseHandshakeError.authenticationFailed
    }
}

private func skeinLinkNoisePrologue(_ domain: Data) throws -> Data {
    skeinLinkNoiseProloguePrefix + (try encodedNoiseDomain(domain))
}

private func skeinLinkNoiseAssociatedData(_ handshakeHash: Data, domain: Data) throws -> Data {
    handshakeHash + (try encodedNoiseDomain(domain))
}

private func encodedNoiseDomain(_ domain: Data) throws -> Data {
    guard allowedNoiseDomains.contains(domain), domain.count <= Int(UInt16.max) else {
        throw NoiseHandshakeError.invalidMessage("unsupported Skein Link AKE v2 domain")
    }
    return Data([UInt8(domain.count >> 8), UInt8(domain.count & 0xFF)]) + domain
}

private func skeinLinkNoiseFinished(_ handshakeHash: Data) -> Data {
    skeinLinkNoiseFinishedPrefix + handshakeHash
}

private func constantTimeEqual(_ left: Data, _ right: Data) -> Bool {
    var difference = UInt64(left.count ^ right.count)
    let count = max(left.count, right.count)
    for index in 0..<count {
        let leftByte = index < left.count ? left[index] : 0
        let rightByte = index < right.count ? right[index] : 0
        difference |= UInt64(leftByte ^ rightByte)
    }
    return difference == 0
}

private let noiseEnvelopeMagic = Data("SKA2".utf8)
private let skeinLinkNoiseProloguePrefix = Data("SkeinLink-AKE-v2\0".utf8)
private let skeinLinkNoiseFinishedPrefix = Data("SkeinLink-AKE-Finished-v2".utf8)
private let allowedNoiseDomains: Set<Data> = [SessionDomain.bleV2, SessionDomain.usbV2, SessionDomain.cloudV2]
