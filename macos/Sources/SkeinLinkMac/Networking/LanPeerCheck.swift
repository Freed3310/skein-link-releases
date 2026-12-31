import Foundation
import Network

enum LanPeerCheck {
    static let applicationProtocol = "skeinlink-peer-check/1"
    static let port: NWEndpoint.Port = 58_003
    static let activationProtocol = "skeinlink-active-peer/1"
    private static let challengeLength = 32
    private static let maxIDLength = 128

    static func handle(
        _ raw: NWConnection,
        macId: String,
        enrollmentStore: EnrollmentStore,
        onRevocation: @MainActor ([UInt8], Data?) async -> Bool = { _, _ in false },
        onPreparation: @MainActor ([UInt8], PreparationCommand) throws -> PreparationState = { _, _ in .rejected }
    ) async throws {
        let deadline = DispatchWorkItem { raw.cancel() }
        DispatchQueue.global().asyncAfter(deadline: .now() + 5, execute: deadline)
        defer {
            deadline.cancel()
            raw.cancel()
        }

        let connection = AsyncFramedConnection(connection: raw)
        try await connection.start()
        guard connection.negotiatedApplicationProtocol == applicationProtocol else { return }
        let fingerprint = try connection.peerCertificateFingerprint()
        try await serve(on: connection, macId: macId, onRevocation: { nonce in
            await onRevocation(fingerprint, nonce)
        }, onPreparation: { command in
            try await onPreparation(fingerprint, command)
        }) {
            enrollmentStore.pinnedFingerprint == fingerprint
        }
    }

    private static func serve(
        on connection: AsyncFramedConnection,
        macId: String,
        onRevocation: (Data?) async -> Bool,
        onPreparation: (PreparationCommand) async throws -> PreparationState,
        isEnrolled: () -> Bool
    ) async throws {
        let challenge = Data((0..<challengeLength).map { _ in UInt8.random(in: .min ... .max) })
        try await connection.send(hello(macId: macId, challenge: challenge))
        guard let frame = try await connection.receiveFrame(maxFrameSize: 129) else { return }
        switch frame.first {
        case 2:
            try verifyProof(frame, challenge: challenge)
            try await connection.send(result(enrolled: isEnrolled(), challenge: challenge))
        case 9:
            let nonce = try revocationNonce(frame, challenge: challenge)
            let revoked = await onRevocation(nonce)
            try await connection.send(revocationResult(revoked: revoked, challenge: challenge))
        default:
            let command = try preparationCommand(frame, challenge: challenge)
            let state = try await onPreparation(command)
            try await connection.send(preparationResult(state, challenge: challenge))
        }
    }

    static func revocationNonce(_ frame: Data, challenge: Data) throws -> Data? {
        guard challenge.count == challengeLength, frame.first == 9,
              frame.dropFirst().prefix(challengeLength) == challenge else { throw InvalidLanPeerCheck.proof }
        let body = frame.dropFirst(1 + challengeLength)
        guard body.isEmpty || body.count == 32 else { throw InvalidLanPeerCheck.proof }
        return body.isEmpty ? nil : Data(body)
    }

    static func revocationResult(revoked: Bool, challenge: Data) -> Data {
        Data([10, revoked ? 1 : 0]) + challenge
    }

    static func hello(macId: String, challenge: Data) throws -> Data {
        let id = Array(macId.utf8)
        guard (1...maxIDLength).contains(id.count), id.allSatisfy(isIDByte), challenge.count == challengeLength else {
            throw InvalidLanPeerCheck.hello
        }
        return Data([1, UInt8(id.count)] + id) + challenge
    }

    static func verifyProof(_ frame: Data, challenge: Data) throws {
        guard challenge.count == challengeLength, frame == Data([2]) + challenge else {
            throw InvalidLanPeerCheck.proof
        }
    }

    static func result(enrolled: Bool, challenge: Data) -> Data {
        Data([3, enrolled ? 1 : 0]) + challenge
    }

    enum PreparationCommand: Equatable {
        case prepare(nonce: Data, androidPublicKey: Data, expectedMacPublicKey: Data)
        case abort(nonce: Data)
    }

    enum PreparationState: UInt8 {
        case waitingForMac = 0
        case prepared = 1
        case rejected = 2
    }

    static func preparationCommand(_ frame: Data, challenge: Data) throws -> PreparationCommand {
        guard challenge.count == challengeLength,
              frame.dropFirst().prefix(challengeLength) == challenge else { throw InvalidLanPeerCheck.proof }
        let body = frame.dropFirst(1 + challengeLength)
        switch frame.first {
        case 4 where body.count == 96:
            return .prepare(
                nonce: Data(body.prefix(32)), androidPublicKey: Data(body.dropFirst(32).prefix(32)),
                expectedMacPublicKey: Data(body.suffix(32))
            )
        case 5 where body.count == 32:
            return .abort(nonce: Data(body))
        default: throw InvalidLanPeerCheck.proof
        }
    }

    static func preparationResult(_ state: PreparationState, challenge: Data) -> Data {
        Data([6, state.rawValue]) + challenge
    }

    static func receiveActivation(
        on connection: AsyncFramedConnection,
        macId: String,
        preparation: PreparedAndroidEnrollment
    ) async throws -> (revision: UInt64, ready: Data) {
        let challenge = Data((0..<challengeLength).map { _ in UInt8.random(in: .min ... .max) })
        try await connection.send(hello(macId: macId, challenge: challenge))
        guard let request = try await connection.receiveFrame(maxFrameSize: 73) else { throw InvalidLanPeerCheck.proof }
        return try activation(request, challenge: challenge, nonce: preparation.nonce)
    }

    static func activation(_ request: Data, challenge: Data, nonce: Data) throws -> (revision: UInt64, ready: Data) {
        guard request.count == 73, request.first == 7,
              request.dropFirst().prefix(32) == challenge,
              request.dropFirst(33).prefix(32) == nonce else { throw InvalidLanPeerCheck.proof }
        let revision = request.suffix(8).reduce(UInt64(0)) { ($0 << 8) | UInt64($1) }
        guard revision > 0, revision <= UInt64(Int64.max) else { throw InvalidLanPeerCheck.proof }
        return (revision, Data([8]) + request.dropFirst())
    }

    private static func isIDByte(_ byte: UInt8) -> Bool {
        switch byte {
        case 45, 48...57, 65...90, 95, 97...122: return true
        default: return false
        }
    }
}

enum InvalidLanPeerCheck: Error {
    case hello
    case proof
}
