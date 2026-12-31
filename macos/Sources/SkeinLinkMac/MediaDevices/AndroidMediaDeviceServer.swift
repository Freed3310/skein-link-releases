import Foundation
import OSLog
import Network
import Security

final class AndroidMediaDeviceServer {
    var onError: ((String) -> Void)?

    private let logger = Logger(subsystem: "com.skeinlink.mac", category: "MediaDevices")

    private let queue = DispatchQueue(label: "SkeinLinkMac.androidMediaDevices")
    private var microphoneListener: NWListener?
    private var microphoneConnection: AsyncFramedConnection?
    private var microphoneFrames: SharedMicrophoneRingWriter?

    func start(
        identity: SecIdentity,
        enrollmentStore: EnrollmentStore,
        serviceName: String
    ) throws {
        guard microphoneListener == nil else { return }
        microphoneFrames = try SharedMicrophoneRingWriter()
        logger.info("Listening for microphone on port \(skeinLinkMicrophoneStreamPort, privacy: .public)")
        microphoneListener = try makeListener(
            identity: identity,
            enrollmentStore: enrollmentStore,
            port: skeinLinkMicrophoneStreamPort,
            serviceName: "\(serviceName)-microphone"
        ) { [weak self] connection in
            self?.acceptMicrophone(connection)
        }
    }

    func stop() {
        microphoneListener?.cancel()
        microphoneListener = nil
        stopActiveStreams()
    }

    func stopActiveStreams() {
        microphoneConnection?.cancel()
        microphoneConnection = nil
    }

    private func makeListener(
        identity: SecIdentity,
        enrollmentStore: EnrollmentStore,
        port: UInt16,
        serviceName: String,
        handler: @escaping (NWConnection) -> Void
    ) throws -> NWListener {
        guard let secIdentity = sec_identity_create(identity) else {
            throw MacIdentityError.noIdentityInImportResult
        }
        let tlsOptions = NWProtocolTLS.Options()
        let securityOptions = tlsOptions.securityProtocolOptions
        sec_protocol_options_set_local_identity(securityOptions, secIdentity)
        sec_protocol_options_set_peer_authentication_required(securityOptions, true)
        sec_protocol_options_set_verify_block(securityOptions, { _, trust, complete in
            guard let fingerprint = Self.peerFingerprint(from: trust) else {
                complete(false)
                return
            }
            complete(enrollmentStore.allowsFeature(fingerprint))
        }, queue)
        let tcpOptions = NWProtocolTCP.Options()
        tcpOptions.noDelay = true
        tcpOptions.enableKeepalive = true
        tcpOptions.keepaliveIdle = 2
        tcpOptions.keepaliveInterval = 1
        tcpOptions.keepaliveCount = 2
        let parameters = NWParameters(tls: tlsOptions, tcp: tcpOptions)
        parameters.includePeerToPeer = false
        guard let endpointPort = NWEndpoint.Port(rawValue: port) else {
            throw MediaDeviceStreamError.listenerUnavailable
        }
        let listener = try NWListener(using: parameters, on: endpointPort)
        listener.service = NWListener.Service(name: serviceName, type: "_skeinlink._tcp")
        listener.newConnectionHandler = handler
        listener.stateUpdateHandler = { [weak self, weak listener] state in
            if case let .failed(error) = state {
                self?.onError?("Android media listener stopped: \(error.localizedDescription)")
                listener?.cancel()
            }
        }
        listener.start(queue: queue)
        return listener
    }

    private func acceptMicrophone(_ rawConnection: NWConnection) {
        logger.info("Microphone stream connected from the phone")
        microphoneConnection?.cancel()
        let connection = AsyncFramedConnection(connection: rawConnection)
        microphoneConnection = connection
        Task { [weak self, weak connection] in
            guard let self, let connection else { return }
            await self.consumeMicrophone(connection)
        }
    }

    private func consumeMicrophone(_ connection: AsyncFramedConnection) async {
        var receivedChunks = 0
        do {
            try await connection.start()
            guard let headerData = try await connection.receiveExactly(20) else { return }
            _ = try MicrophoneStreamHeader.decode(headerData)
            while let lengthData = try await connection.receiveExactly(4) {
                let length = Int(lengthData.reduce(UInt32(0)) { ($0 << 8) | UInt32($1) })
                guard length > 0, length <= maximumAudioChunkSize,
                      let payload = try await connection.receiveExactly(length) else {
                    throw MediaDeviceStreamError.invalidPayloadLength
                }
                microphoneFrames?.append(payload)
                receivedChunks += 1
                if receivedChunks == 1 {
                    logger.info("First microphone chunk received (\(payload.count, privacy: .public) bytes)")
                }
            }
        } catch is CancellationError {
            logger.info("Microphone stream replaced by a newer connection")
        } catch {
            logger.error(
                "Microphone stream stopped: \(String(describing: error), privacy: .public)"
            )
            onError?("Android microphone stopped: \(error.localizedDescription)")
        }
        logger.info("Microphone stream closed after \(receivedChunks, privacy: .public) chunks")
        connection.cancel()
        if microphoneConnection === connection { microphoneConnection = nil }
    }

    private static func peerFingerprint(from trust: sec_trust_t) -> [UInt8]? {
        let secTrust = sec_trust_copy_ref(trust).takeRetainedValue()
        guard
            let chain = SecTrustCopyCertificateChain(secTrust) as? [SecCertificate],
            let certificate = chain.first
        else { return nil }
        return sha256Fingerprint(derCertificate: SecCertificateCopyData(certificate) as Data)
    }
}
