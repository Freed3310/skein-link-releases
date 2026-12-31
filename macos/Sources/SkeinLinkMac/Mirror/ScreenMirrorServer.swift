import Foundation
import Network
import Security

@MainActor
final class ScreenMirrorServer {
    var onError: ((String) -> Void)?
    var onSessionStarted: (() -> Void)?
    var onFeedback: ((Message) -> Void)?

    let session: ScreenMirrorSession
    let macBroadcastSession: MacScreenBroadcastSession
    private let queue = DispatchQueue(label: "SkeinLinkMac.mirror")
    private var listener: NWListener?
    private var activeConnection: AsyncFramedConnection?

    init(session: ScreenMirrorSession, macBroadcastSession: MacScreenBroadcastSession) {
        self.session = session
        self.macBroadcastSession = macBroadcastSession
    }

    func start(
        identity: SecIdentity,
        enrollmentStore: EnrollmentStore,
        serviceName: String
    ) throws {
        guard listener == nil else { return }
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
        guard let port = NWEndpoint.Port(rawValue: UInt16(skeinLinkMirrorStreamPort)) else {
            throw MirrorStreamError.listenerUnavailable
        }
        let listener = try NWListener(using: parameters, on: port)
        listener.service = NWListener.Service(name: "\(serviceName)-mirror", type: "_skeinlink._tcp")
        listener.newConnectionHandler = { [weak self, weak listener] connection in
            Task { @MainActor in
                guard let self, self.listener === listener else { connection.cancel(); return }
                self.accept(connection)
            }
        }
        listener.stateUpdateHandler = { [weak self, weak listener] state in
            if case let .failed(error) = state {
                Task { @MainActor in
                    guard let self, self.listener === listener else { return }
                    self.listener = nil
                    self.onError?("Mirror listener stopped: \(error.localizedDescription)")
                }
            }
        }
        self.listener = listener
        listener.start(queue: queue)
    }

    func stop() {
        listener?.cancel()
        listener = nil
        activeConnection?.cancel()
        activeConnection = nil
        session.end()
    }

    func stopActiveStream() {
        activeConnection?.cancel()
        activeConnection = nil
        session.end()
    }

    private func accept(_ rawConnection: NWConnection) {
        activeConnection?.cancel()
        let connection = AsyncFramedConnection(connection: rawConnection)
        activeConnection = connection
        Task { [weak self, weak connection] in
            guard let self, let connection else { return }
            await self.consume(connection)
        }
    }

    private func consume(_ connection: AsyncFramedConnection) async {
        do {
            try await connection.start()
            guard let headerData = try await connection.receiveExactly(20) else {
                throw MirrorStreamError.closedMidFrame
            }
            guard activeConnection === connection else { throw CancellationError() }
            switch try MirrorConnectionHello.decode(headerData) {
            case let .androidPublisher(header):
                try await consumeAndroidPublisher(connection, header: header)
            case .androidViewer:
                await consumeAndroidViewer(connection)
            }
        } catch is CancellationError {
        } catch {
            guard activeConnection === connection else { connection.cancel(); return }
            onError?("Screen mirroring stopped: \(error.localizedDescription)")
            if session.state != .streaming {
                session.fail(error.localizedDescription)
            }
        }
        connection.cancel()
        if activeConnection === connection {
            activeConnection = nil
            session.end()
        }
    }

    private func consumeAndroidPublisher(
        _ connection: AsyncFramedConnection,
        header: MirrorStreamHeader
    ) async throws {
        session.begin(header: header)
        onSessionStarted?()
        let renderer = session.renderer
        let generation = renderer.generation
        var feedbackStarted = AdaptiveMirrorQuality.nowMillis
        var receivedFrames = 0
        var previousDropped = renderer.statistics.dropped
        while let accessHeaderData = try await connection.receiveExactly(16) {
            let accessHeader = try MirrorAccessUnitHeader.decode(accessHeaderData)
            guard let payload = try await connection.receiveExactly(accessHeader.payloadLength) else {
                throw MirrorStreamError.closedMidFrame
            }
            guard activeConnection === connection else { throw CancellationError() }
            do {
                try await renderer.consumeAsync(
                    payload,
                    presentationTimeUs: accessHeader.presentationTimeUs,
                    flags: accessHeader.flags,
                    expectedGeneration: generation
                )
                receivedFrames += 1
                let now = AdaptiveMirrorQuality.nowMillis
                if now - feedbackStarted >= 1_000 {
                    let dropped = renderer.statistics.dropped
                    onFeedback?(.mirrorFeedback(MirrorFeedback(
                        direction: "android_to_mac",
                        presentationTimeUs: renderer.lastDecodedPresentationTimeUs ?? accessHeader.presentationTimeUs,
                        receivedFrames: receivedFrames,
                        droppedFrames: min(receivedFrames, max(0, dropped - previousDropped)),
                        intervalMillis: Int(min(10_000, now - feedbackStarted))
                    )))
                    receivedFrames = 0
                    previousDropped = dropped
                    feedbackStarted = now
                }
            } catch is CancellationError {
                throw CancellationError()
            } catch {
                if activeConnection === connection { session.fail(error.localizedDescription) }
                throw error
            }
        }
    }

    private func consumeAndroidViewer(_ connection: AsyncFramedConnection) async {
        macBroadcastSession.attachViewer(connection)
        do {
            _ = try await connection.receiveExactly(1)
        } catch {
        }
        macBroadcastSession.detachViewer(connection)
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
