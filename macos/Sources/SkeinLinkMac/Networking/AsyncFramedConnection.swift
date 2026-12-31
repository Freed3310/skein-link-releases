import Foundation
import Network
import Security

final class AsyncFramedConnection {
    let connection: NWConnection
    private let queue = DispatchQueue(label: "SkeinLinkMac.connection")
    var onViabilityChanged: ((Bool) -> Void)?

    init(connection: NWConnection) {
        self.connection = connection
        connection.viabilityUpdateHandler = { [weak self] viable in
            self?.onViabilityChanged?(viable)
        }
    }

    func start() async throws {
        var resumed = false
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            connection.stateUpdateHandler = { [queue] state in
                queue.async {
                    guard !resumed else { return }
                    switch state {
                    case .ready:
                        resumed = true
                        continuation.resume()
                    case let .failed(error):
                        resumed = true
                        continuation.resume(throwing: error)
                    case .cancelled:
                        resumed = true
                        continuation.resume(throwing: CancellationError())
                    default:
                        break
                    }
                }
            }
            connection.start(queue: queue)
        }
    }

    func send(_ payload: Data) async throws {
        let frame = Framing.frame(payload)
        try await sendRaw(frame)
    }

    func sendRaw(_ data: Data) async throws {
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            connection.send(content: data, completion: .contentProcessed { error in
                if let error {
                    continuation.resume(throwing: error)
                } else {
                    continuation.resume()
                }
            })
        }
    }

    func peerCertificateFingerprint() throws -> [UInt8] {
        guard
            let tlsMetadata = connection.metadata(definition: NWProtocolTLS.definition) as? NWProtocolTLS.Metadata
        else {
            throw ProtocolError.invalidPairingPayload("TLS peer metadata unavailable")
        }
        var leaf: SecCertificate?
        let accessible = sec_protocol_metadata_access_peer_certificate_chain(tlsMetadata.securityProtocolMetadata) { certificate in
            if leaf == nil { leaf = sec_certificate_copy_ref(certificate).takeRetainedValue() }
        }
        guard accessible, let leaf else {
            throw ProtocolError.invalidPairingPayload("TLS peer presented no certificate")
        }
        return sha256Fingerprint(derCertificate: SecCertificateCopyData(leaf) as Data)
    }

    var negotiatedApplicationProtocol: String? {
        guard let tls = connection.metadata(definition: NWProtocolTLS.definition) as? NWProtocolTLS.Metadata else {
            return nil
        }
        let metadata = tls.securityProtocolMetadata
        if #available(macOS 15.5, *) {
            guard let value = sec_protocol_metadata_copy_negotiated_protocol(metadata) else { return nil }
            defer { free(UnsafeMutableRawPointer(mutating: value)) }
            return String(cString: value)
        } else {
            return sec_protocol_metadata_get_negotiated_protocol(metadata).map { String(cString: $0) }
        }
    }

    func receiveFrame(maxFrameSize: Int = Framing.maxFrameSize) async throws -> Data? {
        guard let header = try await receiveExactly(4) else { return nil }
        guard let length = Framing.parseLength(header), length <= maxFrameSize else {
            throw ProtocolError.invalidPairingPayload("frame length out of bounds")
        }
        guard length > 0 else { return Data() }
        guard let payload = try await receiveExactly(length) else {
            throw ProtocolError.invalidPairingPayload("connection closed mid-frame")
        }
        return payload
    }

    func receiveExactly(_ count: Int) async throws -> Data? {
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Data?, Error>) in
            var buffer = Data()
            func receiveNext() {
                let remaining = count - buffer.count
                connection.receive(minimumIncompleteLength: 1, maximumLength: remaining) { data, _, isComplete, error in
                    if let error {
                        continuation.resume(throwing: error)
                        return
                    }
                    if let data { buffer.append(data) }
                    if buffer.count == count {
                        continuation.resume(returning: buffer)
                    } else if isComplete {
                        if buffer.isEmpty {
                            continuation.resume(returning: nil)
                        } else {
                            continuation.resume(throwing: ProtocolError.invalidPairingPayload("connection closed mid-read"))
                        }
                    } else {
                        receiveNext()
                    }
                }
            }
            receiveNext()
        }
    }

    func cancel() {
        connection.cancel()
    }
}
