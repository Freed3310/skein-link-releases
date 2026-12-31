import CryptoKit
import Foundation
import Network
import OSLog
import Security

enum CloudRelayConfiguration {
    static func check(_ endpoint: CloudRelayEndpoint) throws {
        let stream = try SocketByteStream.connectToRelay(to: endpoint)
        defer { stream.close() }
        try stream.setReadTimeout(seconds: 5)
        _ = try CloudRelayProtocol.readEpoch(from: stream)
    }

    static func normalizedAddress(_ value: String) -> String? {
        let address = value.trimmingCharacters(in: .whitespacesAndNewlines)
        if address.isEmpty { return "" }
        let parts = address.split(separator: ":", omittingEmptySubsequences: false)
        guard (1...2).contains(parts.count),
              let host = parts.first, host.count <= 253,
              host.range(of: "^[A-Za-z0-9]+(?:[-.][A-Za-z0-9]+)*$", options: .regularExpression) != nil
        else { return nil }
        let port: UInt16
        if parts.count == 2 {
            let text = parts[1]
            guard !text.isEmpty, text.utf8.allSatisfy({ (48...57).contains($0) }),
                  let parsed = UInt16(text), parsed > 0 else { return nil }
            port = parsed
        } else {
            port = 58_000
        }
        return "\(host.lowercased()):\(port)"
    }

    static func endpoint(_ address: String?) -> CloudRelayEndpoint? {
        guard let address, let position = address.lastIndex(of: ":"),
              let port = UInt16(address[address.index(after: position)...]) else { return nil }
        return CloudRelayEndpoint(host: String(address[..<position]), port: port)
    }
}

struct RelaySetting: Codable, Equatable {
    let address: String
    let updatedAt: Int64

    static func receive(address: String?, updatedAt: Int64?, current: RelaySetting?) -> RelaySetting? {
        guard let address, let normalized = CloudRelayConfiguration.normalizedAddress(address),
              let updatedAt, updatedAt > 0, updatedAt < Int64.max else { return nil }
        // Если время совпало, выбираем адрес так же, как на Android.
        if let current, updatedAt < current.updatedAt ||
            (updatedAt == current.updatedAt && normalized <= current.address) { return nil }
        return RelaySetting(address: normalized, updatedAt: updatedAt)
    }
}

enum CloudConnectionState: Equatable {
    case stopped
    case connecting
    case connected
}

struct CloudRelayEndpoint: Equatable {
    let host: String
    let port: UInt16
}

struct CloudRelayCredential: Equatable {
    let channelId: Data
    let proof: Data
}

private enum CloudRelayService: UInt8 {
    case control = 0
    case files = 1
    case mirror = 2
    case microphone = 3
    case camera = 4

    init(name: String?) throws {
        switch name {
        case nil: self = .control
        case "files": self = .files
        case "mirror": self = .mirror
        case "microphone": self = .microphone
        case "camera": self = .camera
        default: throw CloudTransportError.invalidPairId
        }
    }

    var derivationName: String {
        switch self {
        case .control: "control"
        case .files: "files"
        case .mirror: "mirror"
        case .microphone: "microphone"
        case .camera: "camera"
        }
    }
}

enum CloudRendezvous {
    private static let pairDomain = Data("SkeinLink-Cloud-Relay-Pair-v2".utf8)
    private static let channelDomain = Data("SkeinLink-Cloud-Relay-Channel-v2".utf8)

    static func channelId(
        pairId: String,
        localStatic: BleX25519KeyPair,
        remoteStaticPublicKey: Data,
        service: String? = nil,
        epoch: Int64 = 0,
        requestId: String? = nil
    ) throws -> Data {
        try credential(
            pairId: pairId,
            localStatic: localStatic,
            remoteStaticPublicKey: remoteStaticPublicKey,
            service: service,
            epoch: epoch,
            requestId: requestId
        ).channelId
    }

    static func credential(
        pairId: String,
        localStatic: BleX25519KeyPair,
        remoteStaticPublicKey: Data,
        service: String? = nil,
        epoch: Int64 = 0,
        requestId: String? = nil
    ) throws -> CloudRelayCredential {
        guard !pairId.isEmpty, epoch >= 0 else { throw CloudTransportError.invalidPairId }
        guard requestId == nil || !(requestId?.isEmpty ?? true), requestId == nil || service != nil else {
            throw CloudTransportError.invalidPairId
        }
        let relayService = try CloudRelayService(name: service)
        let remote = try Curve25519.KeyAgreement.PublicKey(rawRepresentation: remoteStaticPublicKey)
        let secret = try localStatic.privateKey.sharedSecretFromKeyAgreement(with: remote)
        let secretData = secret.withUnsafeBytes { Data($0) }
        let pairIdData = lengthPrefixed(Data(pairId.utf8))
        let epochData = int64Data(epoch)
        let key = SymmetricKey(data: secretData)
        let pairEpochId = Data(Data(HMAC<SHA256>.authenticationCode(
            for: pairDomain + pairIdData + epochData,
            using: key
        )).prefix(12))
        var capabilityInput = channelDomain
                + pairIdData
                + lengthPrefixed(Data(relayService.derivationName.utf8))
                + epochData
        if let requestId { capabilityInput += lengthPrefixed(Data(requestId.utf8)) }
        let capability = Data(Data(HMAC<SHA256>.authenticationCode(
            for: capabilityInput,
            using: key
        )).prefix(11))
        let proof = epochData + pairEpochId + Data([relayService.rawValue]) + capability
        return CloudRelayCredential(channelId: Data(SHA256.hash(data: proof)), proof: proof)
    }

    private static func lengthPrefixed(_ value: Data) -> Data {
        var length = UInt32(value.count).bigEndian
        return withUnsafeBytes(of: &length) { Data($0) } + value
    }

    private static func int64Data(_ value: Int64) -> Data {
        var bigEndian = UInt64(value).bigEndian
        return withUnsafeBytes(of: &bigEndian) { Data($0) }
    }
}

enum CloudTransportError: Error, CustomStringConvertible {
    case invalidEndpoint(String)
    case invalidPairId
    case connectionFailed(String)
    case relayRejected
    case disconnected

    var description: String {
        switch self {
        case let .invalidEndpoint(value): return "Invalid cloud relay endpoint: \(value)"
        case .invalidPairId: return "Cloud pair id is empty"
        case let .connectionFailed(message): return "Cloud relay connection failed: \(message)"
        case .relayRejected: return "Cloud relay rejected the channel"
        case .disconnected: return "Cloud relay is disconnected"
        }
    }
}

enum CloudRelayProtocol {
    static let helloMagic = Data("SKLNK-E2".utf8)
    static let magic = Data("SKLNK-R2".utf8)
    static let roleMac: UInt8 = 1
    static let ready: UInt8 = 1

    static func registrationFrame(credential: CloudRelayCredential) throws -> Data {
        guard credential.channelId.count == 32, credential.proof.count == 32 else {
            throw CloudTransportError.invalidPairId
        }
        return magic + Data([roleMac]) + credential.channelId + credential.proof
    }

    static func register(
        stream: ByteStream,
        onRegistered: () throws -> Void = {},
        credentialForEpoch: (Int64) throws -> CloudRelayCredential
    ) throws {
        let credential = try credentialForEpoch(readEpoch(from: stream))
        try stream.write(registrationFrame(credential: credential))
        try onRegistered()
        guard try stream.read(exactly: 1)?.first == ready else {
            throw CloudTransportError.relayRejected
        }
    }

    static func readEpoch(from stream: ByteStream) throws -> Int64 {
        guard let hello = try stream.read(exactly: helloMagic.count + MemoryLayout<UInt64>.size) else {
            throw CloudTransportError.relayRejected
        }
        return try epoch(fromHello: hello)
    }

    static func epoch(fromHello hello: Data) throws -> Int64 {
        guard hello.count == helloMagic.count + MemoryLayout<UInt64>.size,
              hello.prefix(helloMagic.count) == helloMagic else {
            throw CloudTransportError.relayRejected
        }
        let rawEpoch = hello.dropFirst(helloMagic.count).reduce(UInt64(0)) { ($0 << 8) | UInt64($1) }
        guard rawEpoch <= UInt64(Int64.max) else { throw CloudTransportError.relayRejected }
        return Int64(rawEpoch)
    }
}

enum CloudRelayTLS {
    static let protocolVersion = tls_protocol_version_t.TLSv13

    static func parameters(hostname: String) throws -> NWParameters {
        try makeParameters(hostname: hostname, trustAnchors: [])
    }

    #if DEBUG
    static func fixtureParameters(hostname: String, trustAnchors: [SecCertificate]) throws -> NWParameters {
        try makeParameters(hostname: hostname, trustAnchors: trustAnchors)
    }
    #endif

    private static func makeParameters(hostname: String, trustAnchors: [SecCertificate]) throws -> NWParameters {
        guard !hostname.isEmpty else { throw CloudTransportError.invalidEndpoint(hostname) }
        let tlsOptions = NWProtocolTLS.Options()
        let securityOptions = tlsOptions.securityProtocolOptions
        sec_protocol_options_set_min_tls_protocol_version(securityOptions, protocolVersion)
        sec_protocol_options_set_max_tls_protocol_version(securityOptions, protocolVersion)
        hostname.withCString { serverName in
            sec_protocol_options_set_tls_server_name(securityOptions, serverName)
        }
        sec_protocol_options_set_verify_block(
            securityOptions,
            { _, trust, complete in
                let secTrust = sec_trust_copy_ref(trust).takeRetainedValue()
                let policy = SecPolicyCreateSSL(true, hostname as CFString)
                guard SecTrustSetPolicies(secTrust, policy) == errSecSuccess else {
                    complete(false)
                    return
                }
                if !trustAnchors.isEmpty {
                    guard SecTrustSetAnchorCertificates(secTrust, trustAnchors as CFArray) == errSecSuccess,
                          SecTrustSetAnchorCertificatesOnly(secTrust, true) == errSecSuccess else {
                        complete(false)
                        return
                    }
                }
                complete(SecTrustEvaluateWithError(secTrust, nil))
            },
            DispatchQueue.global(qos: .utility)
        )
        let tcpOptions = NWProtocolTCP.Options()
        tcpOptions.noDelay = true
        tcpOptions.enableKeepalive = true
        return NWParameters(tls: tlsOptions, tcp: tcpOptions)
    }

    static func loopbackParameters() -> NWParameters {
        let tcpOptions = NWProtocolTCP.Options()
        tcpOptions.noDelay = true
        return NWParameters(tls: nil, tcp: tcpOptions)
    }
}

final class SocketByteStream: ByteStream, @unchecked Sendable {
    private let connection: NWConnection
    private let queue: DispatchQueue
    private let stateLock = NSLock()
    private var readTimeoutSeconds: Int?
    private var closed = false

    private init(connection: NWConnection, queue: DispatchQueue) {
        self.connection = connection
        self.queue = queue
    }

    static func connectToRelay(to endpoint: CloudRelayEndpoint) throws -> SocketByteStream {
        try connect(to: endpoint, parameters: CloudRelayTLS.parameters(hostname: endpoint.host))
    }

    static func connectToLoopback(to endpoint: CloudRelayEndpoint) throws -> SocketByteStream {
        guard endpoint.host == "127.0.0.1" || endpoint.host == "::1" || endpoint.host == "localhost" else {
            throw CloudTransportError.invalidEndpoint(endpoint.host)
        }
        return try connect(to: endpoint, parameters: CloudRelayTLS.loopbackParameters())
    }

    private static func connect(to endpoint: CloudRelayEndpoint, parameters: NWParameters) throws -> SocketByteStream {
        guard let port = NWEndpoint.Port(rawValue: endpoint.port) else {
            throw CloudTransportError.invalidEndpoint("\(endpoint.host):\(endpoint.port)")
        }
        let queue = DispatchQueue(label: "com.skeinlink.mac.cloud.socket.\(UUID().uuidString)")
        let stream = SocketByteStream(
            connection: NWConnection(host: NWEndpoint.Host(endpoint.host), port: port, using: parameters),
            queue: queue
        )
        try stream.start()
        return stream
    }

    private func start() throws {
        let semaphore = DispatchSemaphore(value: 0)
        let resultLock = NSLock()
        var result: Result<Void, Error>?
        connection.stateUpdateHandler = { state in
            let resolved: Result<Void, Error>?
            switch state {
            case .ready:
                resolved = .success(())
            case let .failed(error):
                resolved = .failure(error)
            case .cancelled:
                resolved = .failure(CloudTransportError.disconnected)
            default:
                resolved = nil
            }
            guard let resolved else { return }
            resultLock.lock()
            guard result == nil else { resultLock.unlock(); return }
            result = resolved
            resultLock.unlock()
            semaphore.signal()
        }
        connection.start(queue: queue)
        guard semaphore.wait(timeout: .now() + Self.connectTimeoutSeconds) == .success else {
            close()
            throw CloudTransportError.connectionFailed("connection or TLS handshake timed out")
        }
        resultLock.lock()
        let resolved = result
        resultLock.unlock()
        connection.stateUpdateHandler = nil
        guard let resolved else {
            close()
            throw CloudTransportError.connectionFailed("connection ended without a final state")
        }
        try resolved.get()
    }

    func setReadTimeout(seconds: Int?) throws {
        stateLock.lock()
        readTimeoutSeconds = seconds
        stateLock.unlock()
    }

    func read(exactly count: Int) throws -> Data? {
        var result = Data(count: count)
        var offset = 0
        while offset < count {
            guard let chunk = try receive(maximum: count - offset) else {
                if offset == 0 { return nil }
                throw SecureStreamError.truncatedFrame
            }
            result.replaceSubrange(offset..<(offset + chunk.count), with: chunk)
            offset += chunk.count
        }
        return result
    }

    func read(maximum count: Int) throws -> Data? {
        precondition(count > 0)
        return try receive(maximum: count)
    }

    private func receive(maximum count: Int) throws -> Data? {
        let semaphore = DispatchSemaphore(value: 0)
        let resultLock = NSLock()
        var result: Result<Data?, Error>?
        connection.receive(minimumIncompleteLength: 1, maximumLength: count) { data, _, complete, error in
            let resolved: Result<Data?, Error>
            if let error {
                resolved = .failure(error)
            } else if let data, !data.isEmpty {
                resolved = .success(data)
            } else if complete {
                resolved = .success(nil)
            } else {
                resolved = .failure(CloudTransportError.disconnected)
            }
            resultLock.lock()
            result = resolved
            resultLock.unlock()
            semaphore.signal()
        }
        stateLock.lock()
        let timeoutSeconds = readTimeoutSeconds
        stateLock.unlock()
        let deadline = timeoutSeconds.map { DispatchTime.now() + .seconds($0) } ?? .distantFuture
        guard semaphore.wait(timeout: deadline) == .success else {
            close()
            throw CloudTransportError.connectionFailed("relay read timed out")
        }
        resultLock.lock()
        let resolved = result
        resultLock.unlock()
        guard let resolved else { throw CloudTransportError.disconnected }
        return try resolved.get()
    }

    func write(_ data: Data) throws {
        let semaphore = DispatchSemaphore(value: 0)
        let resultLock = NSLock()
        var failure: Error?
        connection.send(content: data, completion: .contentProcessed { error in
            resultLock.lock()
            failure = error
            resultLock.unlock()
            semaphore.signal()
        })
        semaphore.wait()
        resultLock.lock()
        let error = failure
        resultLock.unlock()
        if let error {
            throw CloudTransportError.connectionFailed(error.localizedDescription)
        }
    }

    func write(
        _ data: Data,
        completion: @escaping @Sendable (Error?) -> Void
    ) {
        connection.send(content: data, completion: .contentProcessed(completion))
    }

    func close() {
        stateLock.lock()
        guard !closed else { stateLock.unlock(); return }
        closed = true
        stateLock.unlock()
        connection.cancel()
    }

    deinit { close() }

    private static let connectTimeoutSeconds: Double = 10
}

final class CloudTransport: PeerLink, @unchecked Sendable {
    var onStateChange: ((CloudConnectionState) -> Void)?
    var onPayload: ((Data) -> Void)?

    let endpoint: CloudRelayEndpoint
    private let pairId: String
    private let localStatic: BleX25519KeyPair
    private let expectedRemoteStaticPublicKey: Data
    private let writeQueue = DispatchQueue(label: "com.skeinlink.mac.cloud.write")
    private let stateLock = NSLock()
    private let logger = Logger(subsystem: "com.skeinlink.mac", category: "CloudTransport")
    private let retryWait = ConnectionRetryWait()
    private var stream: SocketByteStream?
    private var session: SecureStreamSession?
    private var pumpThread: Thread?
    private let dataForwarders: [CloudPortForwarder]

    init(
        endpoint: CloudRelayEndpoint,
        pairId: String,
        localStatic: BleX25519KeyPair,
        expectedRemoteStaticPublicKey: Data
    ) throws {
        self.endpoint = endpoint
        self.pairId = pairId
        self.localStatic = localStatic
        self.expectedRemoteStaticPublicKey = expectedRemoteStaticPublicKey
        dataForwarders = [
            ("files", UInt16(57_997)),
            ("mirror", UInt16(57_998)),
            ("microphone", UInt16(58_002))
        ].map { service, localPort in
            CloudPortForwarder(
                endpoint: endpoint,
                pairId: pairId,
                localStatic: localStatic,
                remoteStaticPublicKey: expectedRemoteStaticPublicKey,
                localPort: localPort,
                service: service
            )
        }
    }

    func start() {
        guard let run = retryWait.start() else { return }
        let thread = Thread { [weak self] in self?.pump(run: run) }
        thread.name = "SkeinLink-Cloud"
        pumpThread = thread
        dataForwarders.forEach { $0.enable() }
        onStateChange?(.connecting)
        thread.start()
    }

    func stop() {
        retryWait.stop()
        stateLock.lock()
        let activeStream = stream
        stream = nil
        session = nil
        stateLock.unlock()
        activeStream?.close()
        dataForwarders.forEach { $0.stop() }
        pumpThread = nil
        onStateChange?(.stopped)
    }

    func send(_ payload: Data) async throws {
        try await withCheckedThrowingContinuation { continuation in
            writeQueue.async { [weak self] in
                guard let self else { continuation.resume(); return }
                self.stateLock.lock()
                guard let session = self.session, let activeStream = self.stream else {
                    self.stateLock.unlock()
                    continuation.resume(throwing: CloudTransportError.disconnected)
                    return
                }
                self.stateLock.unlock()
                do {
                    try session.writeFrame(payload)
                    continuation.resume()
                } catch {
                    activeStream.close()
                    continuation.resume(throwing: error)
                }
            }
        }
    }

    func openDataTunnel(service: String, requestId: String) {
        guard !requestId.isEmpty else { return }
        dataForwarders.first { $0.service == service }?.request(requestId: requestId)
    }

    func requestReconnect() { retryWait.wake() }

    private func pump(run: UInt64) {
        var backoff = ConnectionRetryBackoff(initial: 3, maximum: 60)
        while let attempt = retryWait.ticket(for: run) {
            var registeredAt: Date?
            var waitingForPeer = false
            var wasConnected = false
            do {
                onStateChange?(.connecting)
                let stream = try SocketByteStream.connectToRelay(to: endpoint)
                stateLock.lock()
                guard retryWait.ticket(for: run) != nil else {
                    stateLock.unlock()
                    stream.close()
                    break
                }
                self.stream = stream
                stateLock.unlock()
                try stream.setReadTimeout(seconds: Self.relayHandshakeTimeoutSeconds)
                try CloudRelayProtocol.register(stream: stream, onRegistered: {
                    waitingForPeer = true
                    registeredAt = Date()
                    self.logger.debug("Cloud registration sent; waiting for peer")
                    try stream.setReadTimeout(seconds: Self.relayPeerWaitTimeoutSeconds)
                }, credentialForEpoch: { epoch in
                    try CloudRendezvous.credential(
                        pairId: self.pairId,
                        localStatic: self.localStatic,
                        remoteStaticPublicKey: self.expectedRemoteStaticPublicKey,
                        epoch: epoch
                    )
                })
                waitingForPeer = false
                try stream.setReadTimeout(seconds: Self.relayHandshakeTimeoutSeconds)
                let session = try SecureStreamSession.handshake(
                    stream: stream,
                    localStatic: localStatic,
                    isInitiator: true,
                    domainSeparator: SessionDomain.cloudV2,
                    expectedRemoteStaticPublicKey: expectedRemoteStaticPublicKey
                )
                try stream.setReadTimeout(seconds: nil)
                stateLock.lock()
                guard retryWait.ticket(for: run) != nil, self.stream === stream else {
                    stateLock.unlock()
                    stream.close()
                    break
                }
                self.session = session
                stateLock.unlock()
                wasConnected = true
                backoff.reset()
                logger.info("Cloud control channel connected to \(self.endpoint.host, privacy: .public):\(self.endpoint.port)")
                onStateChange?(.connected)
                while retryWait.ticket(for: run) != nil, let payload = try session.readFrame() {
                    onPayload?(payload)
                }
            } catch {
                if retryWait.ticket(for: run) != nil {
                    logger.debug("Cloud relay unavailable: \(String(describing: error), privacy: .public)")
                }
            }
            stateLock.lock()
            let activeStream = stream
            stream = nil
            session = nil
            stateLock.unlock()
            activeStream?.close()
            if retryWait.ticket(for: run) != nil {
                onStateChange?(.connecting)
                let peerWasAbsent = waitingForPeer && (registeredAt.map {
                    Date().timeIntervalSince($0) >= 25
                } ?? false)
                let delay = peerWasAbsent || wasConnected ? 1 : backoff.delay()
                if peerWasAbsent { backoff.reset() }
                switch retryWait.wait(after: attempt, seconds: delay) {
                case .signalled: backoff.reset()
                case .stopped: return
                case .elapsed: break
                }
            }
        }
    }

    private static let relayHandshakeTimeoutSeconds = 10
    private static let relayPeerWaitTimeoutSeconds = 35
}

final class CloudPortForwarder: @unchecked Sendable {
    private let endpoint: CloudRelayEndpoint
    private let pairId: String
    private let localStatic: BleX25519KeyPair
    private let remoteStaticPublicKey: Data
    private let localEndpoint: CloudRelayEndpoint
    let service: String
    private let stateLock = NSLock()
    private let logger = Logger(subsystem: "com.skeinlink.mac", category: "CloudDataTunnel")
    private var running = false
    private var workerActive = false
    private var pendingRequestIds: [String] = []
    private var recentRequestIds: [String] = []
    private var recentRequestIdSet: Set<String> = []
    private var relayStream: SocketByteStream?
    private var localStream: SocketByteStream?
    private var pumpThread: Thread?

    init(
        endpoint: CloudRelayEndpoint,
        pairId: String,
        localStatic: BleX25519KeyPair,
        remoteStaticPublicKey: Data,
        localPort: UInt16,
        service: String
    ) {
        self.endpoint = endpoint
        self.pairId = pairId
        self.localStatic = localStatic
        self.remoteStaticPublicKey = remoteStaticPublicKey
        self.localEndpoint = CloudRelayEndpoint(host: "127.0.0.1", port: localPort)
        self.service = service
    }

    func enable() {
        stateLock.lock()
        running = true
        stateLock.unlock()
    }

    func request(requestId: String) {
        stateLock.lock()
        guard running, !recentRequestIdSet.contains(requestId), pendingRequestIds.count < Self.maxPendingRequests else {
            stateLock.unlock()
            return
        }
        rememberRequestIdLocked(requestId)
        pendingRequestIds.append(requestId)
        guard !workerActive else {
            stateLock.unlock()
            return
        }
        workerActive = true
        let thread = Thread { [weak self] in self?.pumpRequestedTunnels() }
        thread.name = "SkeinLink-Cloud-\(service)"
        pumpThread = thread
        stateLock.unlock()
        thread.start()
    }

    var hasActiveWorker: Bool {
        stateLock.lock()
        defer { stateLock.unlock() }
        return workerActive
    }

    func stop() {
        stateLock.lock()
        running = false
        pendingRequestIds.removeAll()
        let relay = relayStream
        let local = localStream
        relayStream = nil
        localStream = nil
        stateLock.unlock()
        relay?.close()
        local?.close()
        pumpThread = nil
    }

    private func pumpRequestedTunnels() {
        while true {
            stateLock.lock()
            guard running, !pendingRequestIds.isEmpty else {
                workerActive = false
                pumpThread = nil
                stateLock.unlock()
                return
            }
            let requestId = pendingRequestIds.removeFirst()
            stateLock.unlock()
            do {
                let relay = try SocketByteStream.connectToRelay(to: endpoint)
                stateLock.lock()
                guard running else {
                    stateLock.unlock()
                    relay.close()
                    break
                }
                relayStream = relay
                stateLock.unlock()
                try relay.setReadTimeout(seconds: Self.relayHandshakeTimeoutSeconds)
                try CloudRelayProtocol.register(stream: relay) { epoch in
                    try CloudRendezvous.credential(
                        pairId: self.pairId,
                        localStatic: self.localStatic,
                        remoteStaticPublicKey: self.remoteStaticPublicKey,
                        service: self.service,
                        epoch: epoch,
                        requestId: requestId
                    )
                }
                try relay.setReadTimeout(seconds: nil)
                guard isRunning else { relay.close(); break }
                let local = try SocketByteStream.connectToLoopback(to: localEndpoint)
                stateLock.lock()
                guard running, relayStream === relay else {
                    stateLock.unlock()
                    local.close()
                    relay.close()
                    break
                }
                localStream = local
                stateLock.unlock()
                logger.info("Cloud \(self.service, privacy: .public) tunnel connected")
                bridge(relay, local)
            } catch {
                if isRunning {
                    logger.debug(
                        "Cloud \(self.service, privacy: .public) tunnel unavailable: \(String(describing: error), privacy: .public)"
                    )
                }
            }
            closeActiveStreams()
        }
    }

    private func rememberRequestIdLocked(_ requestId: String) {
        recentRequestIds.append(requestId)
        recentRequestIdSet.insert(requestId)
        if recentRequestIds.count > Self.maxRememberedRequests {
            recentRequestIdSet.remove(recentRequestIds.removeFirst())
        }
    }

    private func bridge(_ first: SocketByteStream, _ second: SocketByteStream) {
        let group = DispatchGroup()
        let closeLock = NSLock()
        var closed = false
        let closeBoth = {
            closeLock.lock()
            defer { closeLock.unlock() }
            guard !closed else { return }
            closed = true
            first.close()
            second.close()
        }
        for (source, destination) in [(first, second), (second, first)] {
            group.enter()
            DispatchQueue.global(qos: .userInitiated).async {
                defer {
                    closeBoth()
                    group.leave()
                }
                do {
                    if self.service == "files" {
                        let pipeline = BoundedCloudWritePipeline(maxPendingWrites: Self.filePendingWrites) {
                            data, completion in
                            destination.write(data, completion: completion)
                        }
                        try pipeline.runDrainingPendingWrites {
                            while let chunk = try source.read(maximum: Self.bufferSize) {
                                try pipeline.write(chunk)
                            }
                        }
                    } else {
                        while let chunk = try source.read(maximum: Self.bufferSize) {
                            try destination.write(chunk)
                        }
                    }
                } catch {
                }
            }
        }
        group.wait()
    }

    private func closeActiveStreams() {
        stateLock.lock()
        let relay = relayStream
        let local = localStream
        relayStream = nil
        localStream = nil
        stateLock.unlock()
        relay?.close()
        local?.close()
    }

    private var isRunning: Bool {
        stateLock.lock()
        defer { stateLock.unlock() }
        return running
    }

    private static let bufferSize = 256 * 1_024
    private static let filePendingWrites = 16
    private static let relayHandshakeTimeoutSeconds = 10
    private static let maxPendingRequests = 16
    private static let maxRememberedRequests = 128
}

final class BoundedCloudWritePipeline: @unchecked Sendable {
    typealias Sender = @Sendable (Data, @escaping @Sendable (Error?) -> Void) -> Void

    private let slots: DispatchSemaphore
    private let pending = DispatchGroup()
    private let stateLock = NSLock()
    private let sender: Sender
    private var firstError: Error?

    init(maxPendingWrites: Int, sender: @escaping Sender) {
        precondition(maxPendingWrites > 0)
        slots = DispatchSemaphore(value: maxPendingWrites)
        self.sender = sender
    }

    func write(_ data: Data) throws {
        slots.wait()
        if let error = stateLock.withLock({ firstError }) {
            slots.signal()
            throw error
        }
        pending.enter()
        sender(data) { error in
            if let error {
                self.stateLock.withLock {
                    if self.firstError == nil { self.firstError = error }
                }
            }
            self.slots.signal()
            self.pending.leave()
        }
    }

    func finish() throws {
        pending.wait()
        if let error = stateLock.withLock({ firstError }) { throw error }
    }

    func runDrainingPendingWrites(_ operation: () throws -> Void) throws {
        do {
            try operation()
        } catch {
            try? finish()
            throw error
        }
        try finish()
    }
}
