import Foundation

protocol ByteStream: AnyObject {
    func read(exactly count: Int) throws -> Data?
    func write(_ data: Data) throws
}

enum SecureStreamError: Error, CustomStringConvertible {
    case peerClosedDuringHandshake
    case frameTooLarge(Int)
    case truncatedFrame

    var description: String {
        switch self {
        case .peerClosedDuringHandshake: return "Peer closed the stream before its handshake"
        case let .frameTooLarge(length): return "Frame length \(length) out of bounds"
        case .truncatedFrame: return "Stream closed mid-frame"
        }
    }
}

final class SecureStreamSession {
    private let stream: ByteStream
    private let sendCipher: BleSessionCipher
    private let receiveCipher: BleSessionCipher

    private init(stream: ByteStream, sendCipher: BleSessionCipher, receiveCipher: BleSessionCipher) {
        self.stream = stream
        self.sendCipher = sendCipher
        self.receiveCipher = receiveCipher
    }

    func writeFrame(_ plaintext: Data) throws {
        try stream.write(Framing.frame(try sendCipher.encrypt(plaintext)))
    }

    func readFrame() throws -> Data? {
        guard let payload = try Self.readRawFrame(from: stream) else { return nil }
        return try receiveCipher.decrypt(payload)
    }

    static let sessionMagic = Data("SKLNK-U2".utf8)

    private static let maxResyncBytes = 1 << 20

    static func handshake(
        stream: ByteStream,
        localStatic: BleX25519KeyPair,
        isInitiator: Bool,
        domainSeparator: Data = SessionDomain.usbV2,
        expectedRemoteStaticPublicKey: Data? = nil
    ) throws -> SecureStreamSession {
        let session: SkeinLinkNoiseSession
        if isInitiator {
            let initiator = try SkeinLinkNoiseInitiator(
                localStatic: localStatic,
                domain: domainSeparator,
                expectedRemoteStaticPublicKey: expectedRemoteStaticPublicKey
            )
            try writeHandshake(initiator.messageOne(), to: stream)
            let messageThree = try initiator.receiveMessageTwo(readHandshake(from: stream))
            try writeHandshake(messageThree, to: stream)
            session = try initiator.receiveFinished(readHandshake(from: stream))
        } else {
            let responder = try SkeinLinkNoiseResponder(
                localStatic: localStatic,
                domain: domainSeparator,
                expectedRemoteStaticPublicKey: expectedRemoteStaticPublicKey
            )
            try writeHandshake(
                responder.receiveMessageOne(readHandshake(from: stream)),
                to: stream
            )
            let finished = try responder.receiveMessageThree(readHandshake(from: stream))
            try writeHandshake(finished.message, to: stream)
            session = finished.session
        }

        return SecureStreamSession(
            stream: stream,
            sendCipher: session.sendCipher,
            receiveCipher: session.receiveCipher
        )
    }

    private static func writeHandshake(_ payload: Data, to stream: ByteStream) throws {
        try stream.write(sessionMagic + Framing.frame(payload))
    }

    private static func readHandshake(from stream: ByteStream) throws -> Data {
        try awaitSessionMagic(from: stream)
        guard let frame = try readRawFrame(from: stream) else {
            throw SecureStreamError.peerClosedDuringHandshake
        }
        return frame
    }

    private static func awaitSessionMagic(from stream: ByteStream) throws {
        var window = Data()
        var skipped = 0
        while true {
            guard let next = try stream.read(exactly: 1) else {
                throw SecureStreamError.peerClosedDuringHandshake
            }
            window.append(next)
            if window.count > sessionMagic.count {
                window.removeFirst()
                skipped += 1
            }
            if window == sessionMagic { return }
            guard skipped <= maxResyncBytes else {
                throw SecureStreamError.peerClosedDuringHandshake
            }
        }
    }

    private static func readRawFrame(from stream: ByteStream) throws -> Data? {
        guard let header = try stream.read(exactly: 4) else { return nil }
        guard let length = Framing.parseLength(header) else {
            throw SecureStreamError.frameTooLarge(header.count)
        }
        guard length > 0 else { return Data() }
        guard let payload = try stream.read(exactly: length) else {
            throw SecureStreamError.truncatedFrame
        }
        return payload
    }
}
