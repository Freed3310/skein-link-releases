import CoreBluetooth
import CryptoKit
import Foundation
import OSLog

enum BleConnectionState: String {
    case unavailable
    case stopped
    case scanning
    case connecting
    case handshaking
    case connected
    case disconnecting
}

enum BleGattProfile {
    static let service = CBUUID(string: "7e9a1000-6c65-696e-6c69-6e6b00000001")
    static let control = CBUUID(string: "7e9a1000-6c65-696e-6c69-6e6b00000002")
    static let clipboard = CBUUID(string: "7e9a1000-6c65-696e-6c69-6e6b00000003")
    static let notifyPush = CBUUID(string: "7e9a1000-6c65-696e-6c69-6e6b00000004")

    static func discovery(for nonce: Data) -> CBUUID {
        let digest = SHA256.hash(data: Data("skeinlink-ble-discovery/1".utf8) + nonce)
        let bytes = Array(digest.prefix(16))
        let uuid = UUID(uuid: (
            bytes[0], bytes[1], bytes[2], bytes[3], bytes[4], bytes[5], bytes[6], bytes[7],
            bytes[8], bytes[9], bytes[10], bytes[11], bytes[12], bytes[13], bytes[14], bytes[15]
        ))
        return CBUUID(string: uuid.uuidString)
    }
}

enum BlePeerIdentityVerificationPolicy {
    case enrolledPeer
    case deferUntilSasConfirmation
}

enum BleWriteDeliveryMode: Equatable {
    case acknowledged
    case unacknowledged

    static let encryptedPayload = BleWriteDeliveryMode.unacknowledged

    static func controlHandshake(supportsWriteWithoutResponse: Bool) -> BleWriteDeliveryMode {
        supportsWriteWithoutResponse ? .unacknowledged : .acknowledged
    }
}

private enum BleDeliveryError: LocalizedError {
    case notConnected

    var errorDescription: String? {
        "BLE peer is not connected"
    }
}

struct BlePeripheralCooldownTracker {
    enum Kind: Equatable {
        case handshakeRejected
        case timeout
        case incompatibleService
        case disconnectedDuringHandshake

        var duration: TimeInterval {
            switch self {
            case .handshakeRejected: 45
            case .timeout: 15
            case .incompatibleService: 15
            case .disconnectedDuringHandshake: 10
            }
        }
    }

    private var expiries: [UUID: Date] = [:]

    mutating func recordFailure(for id: UUID, kind: Kind, now: Date) {
        let candidate = now.addingTimeInterval(kind.duration)
        if let existing = expiries[id], existing > candidate {
            return
        }
        expiries[id] = candidate
    }

    mutating func clear(for id: UUID) {
        expiries.removeValue(forKey: id)
    }

    mutating func clearAll() {
        expiries.removeAll()
    }

    mutating func pruneExpired(now: Date) {
        expiries = expiries.filter { $0.value > now }
    }

    func isSuppressed(_ id: UUID, now: Date) -> Bool {
        guard let expiry = expiries[id] else { return false }
        return expiry > now
    }

    func earliestExpiry(after now: Date) -> Date? {
        expiries.values.filter { $0 > now }.min()
    }
}

final class BleCentralManager: NSObject {
    private let logger = Logger(subsystem: "com.skeinlink.mac", category: "BLE")
    var onStateChange: ((BleConnectionState) -> Void)?
    var onActivity: (() -> Void)?
    var onPayload: ((Data) -> Void)?
    var onReady: (() -> Void)?
    var onAuthenticatedConnectionChange: ((Bool) -> Void)?
    var onRSSI: ((Int) -> Void)?
    var onError: ((String) -> Void)?

    private(set) var remoteStaticPublicKey: Data?

    private struct PendingWrite {
        let token = UUID()
        let data: Data
        let characteristic: CBCharacteristic
        let deliveryMode: BleWriteDeliveryMode
        var completion: ((Result<Void, Error>) -> Void)? = nil
    }

    private let localStaticIdentity: BleX25519KeyPair
    private let peerIdentityStore: BlePeerIdentityStore
    private let peerIdentityVerificationPolicy: BlePeerIdentityVerificationPolicy
    private let discoveryService: CBUUID
    private var central: CBCentralManager?
    var bluetoothAvailability: CBManagerState? { central?.state }
    private var peripheral: CBPeripheral?
    private var controlCharacteristic: CBCharacteristic?
    private var clipboardCharacteristic: CBCharacteristic?
    private var notifyPushCharacteristic: CBCharacteristic?
    private var noiseInitiator: SkeinLinkNoiseInitiator?
    private var handshakeAwaitingFinished = false
    private var sendCipher: BleSessionCipher?
    private var receiveCipher: BleSessionCipher?
    private let reassembler = BleFrameReassembler()
    private let notifyPushReassembler = BleFrameReassembler()
    private var nextMessageId: UInt16 = 0
    private var writeQueue: [PendingWrite] = []
    private var pendingClipboardWrites: [PendingWrite]?
    private var currentWrite: PendingWrite?
    private var writeTimeoutWorkItem: DispatchWorkItem?
    private var connectionTimeoutWorkItem: DispatchWorkItem?
    private var handshakeTimeoutWorkItem: DispatchWorkItem?
    private var cooldownRescanWorkItem: DispatchWorkItem?
    private var disconnectRecoveryWorkItem: DispatchWorkItem?
    private var missingServiceDiscoveryWorkItem: DispatchWorkItem?
    private var rssiPollWorkItem: DispatchWorkItem?
    private var peripheralCooldown = BlePeripheralCooldownTracker()
    private let handshakeTimeoutInterval: TimeInterval = 10
    private var missingServiceDiscoveryAttempts = 0
    private var shouldRun = false
    private var handshakeSent = false
    private var isAuthenticatedForProximity = false

    private(set) var state: BleConnectionState = .stopped {
        didSet {
            if oldValue != state {
                logger.info("State: \(oldValue.rawValue, privacy: .public) -> \(self.state.rawValue, privacy: .public)")
                onStateChange?(state)
            }
        }
    }

    init(
        localStaticIdentity: BleX25519KeyPair,
        peerIdentityStore: BlePeerIdentityStore,
        peerIdentityVerificationPolicy: BlePeerIdentityVerificationPolicy = .enrolledPeer,
        discoveryService: CBUUID = BleGattProfile.service
    ) {
        self.localStaticIdentity = localStaticIdentity
        self.peerIdentityStore = peerIdentityStore
        self.peerIdentityVerificationPolicy = peerIdentityVerificationPolicy
        self.discoveryService = discoveryService
        super.init()
    }

    func start() {
        shouldRun = true
        if central == nil {
            central = CBCentralManager(delegate: self, queue: .main)
        } else {
            beginScanningIfPossible()
        }
    }

    func stop() {
        shouldRun = false
        central?.stopScan()
        connectionTimeoutWorkItem?.cancel()
        connectionTimeoutWorkItem = nil
        handshakeTimeoutWorkItem?.cancel()
        handshakeTimeoutWorkItem = nil
        cooldownRescanWorkItem?.cancel()
        cooldownRescanWorkItem = nil
        peripheralCooldown.clearAll()
        disconnectRecoveryWorkItem?.cancel()
        disconnectRecoveryWorkItem = nil
        missingServiceDiscoveryWorkItem?.cancel()
        missingServiceDiscoveryWorkItem = nil
        state = .stopped
        clearProtocolSession(reportPresenceLoss: false)
        if let peripheral, peripheral.state == .connected || peripheral.state == .connecting {
            central?.cancelPeripheralConnection(peripheral)
        }
        releasePeripheral()
    }

    func send(_ payload: Data) throws {
        guard let writes = try encryptedWrites(payload) else { return }
        enqueueClipboard(writes)
    }

    func sendAwaitingDelivery(_ payload: Data) async throws {
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            DispatchQueue.main.async { [weak self] in
                guard let self else {
                    continuation.resume(throwing: BleDeliveryError.notConnected)
                    return
                }
                do {
                    guard var writes = try self.encryptedWrites(payload), !writes.isEmpty else {
                        throw BleDeliveryError.notConnected
                    }
                    writes[writes.count - 1].completion = { result in
                        continuation.resume(with: result)
                    }
                    self.enqueue(writes)
                } catch {
                    continuation.resume(throwing: error)
                }
            }
        }
    }

    func sendHeartbeat(_ payload: Data) throws {
        guard currentWrite == nil, writeQueue.isEmpty, pendingClipboardWrites == nil else { return }
        guard
            let (peripheral, characteristic, frames) = try encryptedFrames(
                payload,
                writeType: .withoutResponse
            ),
            frames.count == 1,
            peripheral.canSendWriteWithoutResponse
        else { return }
        peripheral.writeValue(frames[0], for: characteristic, type: .withoutResponse)
    }

    func requestReconnect(_ reason: String) {
        guard state == .connected else { return }
        fail(reason)
    }

    private func encryptedWrites(_ payload: Data) throws -> [PendingWrite]? {
        guard let (_, characteristic, frames) = try encryptedFrames(payload, writeType: .withoutResponse) else {
            return nil
        }
        return frames.map {
            PendingWrite(data: $0, characteristic: characteristic, deliveryMode: .encryptedPayload)
        }
    }

    private func encryptedFrames(
        _ payload: Data,
        writeType: CBCharacteristicWriteType
    ) throws -> (CBPeripheral, CBCharacteristic, [Data])? {
        guard
            state == .connected,
            let peripheral,
            peripheral.state == .connected,
            let clipboardCharacteristic,
            let sendCipher
        else { return nil }

        let ciphertext = try sendCipher.encrypt(payload)
        let maximumValueLength = peripheral.maximumWriteValueLength(for: writeType)
        let maximumChunkDataSize = maximumValueLength - BleFrameCodec.headerSize
        let frames = try BleFrameCodec.chunk(
            messageId: nextMessageId,
            payload: ciphertext,
            maxChunkDataSize: maximumChunkDataSize
        )
        nextMessageId &+= 1
        return (peripheral, clipboardCharacteristic, frames.map(BleFrameCodec.encode))
    }

    private func beginScanningIfPossible() {
        guard shouldRun, let central else { return }
        guard central.state == .poweredOn else {
            state = .unavailable
            return
        }
        guard peripheral == nil else { return }
        state = .scanning
        central.scanForPeripherals(withServices: [discoveryService], options: [
            CBCentralManagerScanOptionAllowDuplicatesKey: false,
        ])
    }

    private func beginHandshakeIfReady() {
        guard
            isUsable(peripheral),
            !handshakeSent,
            controlCharacteristic?.isNotifying == true,
            clipboardCharacteristic?.isNotifying == true,
            notifyPushCharacteristic?.isNotifying == true,
            let controlCharacteristic
        else { return }

        do {
            let expectedRemoteStatic: Data?
            if peerIdentityVerificationPolicy == .enrolledPeer {
                guard let pinned = peerIdentityStore.pinnedPublicKey else {
                    fail("BLE Noise handshake requires an enrolled Android identity")
                    return
                }
                expectedRemoteStatic = pinned
            } else {
                expectedRemoteStatic = nil
            }
            let initiator = try SkeinLinkNoiseInitiator(
                localStatic: localStaticIdentity,
                domain: SessionDomain.bleV2,
                expectedRemoteStaticPublicKey: expectedRemoteStatic
            )
            noiseInitiator = initiator
            handshakeSent = true
            state = .handshaking
            enqueue([
                PendingWrite(
                    data: try initiator.messageOne(),
                    characteristic: controlCharacteristic,
                    deliveryMode: .controlHandshake(
                        supportsWriteWithoutResponse: controlCharacteristic.properties.contains(.writeWithoutResponse)
                    )
                ),
            ])
        } catch {
            fail("Could not create BLE handshake: \(error)")
        }
    }

    private func receiveHandshake(_ data: Data) {
        guard state == .handshaking, let noiseInitiator else { return }
        do {
            if !handshakeAwaitingFinished {
                let messageThree = try noiseInitiator.receiveMessageTwo(data)
                guard let remoteStatic = noiseInitiator.remoteStaticPublicKey else {
                    throw NoiseHandshakeError.missingRemoteKey("static")
                }
                remoteStaticPublicKey = remoteStatic
                completeControlWriteProvenByPeerResponse()
                handshakeAwaitingFinished = true
                guard let controlCharacteristic else { throw BleDeliveryError.notConnected }
                enqueue([
                    PendingWrite(
                        data: messageThree,
                        characteristic: controlCharacteristic,
                        deliveryMode: .controlHandshake(
                            supportsWriteWithoutResponse: controlCharacteristic.properties.contains(.writeWithoutResponse)
                        )
                    ),
                ])
                return
            }

            let session = try noiseInitiator.receiveFinished(data)
            handshakeTimeoutWorkItem?.cancel()
            handshakeTimeoutWorkItem = nil
            if let id = peripheral?.identifier {
                peripheralCooldown.clear(for: id)
            }
            sendCipher = session.sendCipher
            receiveCipher = session.receiveCipher
            remoteStaticPublicKey = session.remoteStaticPublicKey
            completeControlWriteProvenByPeerResponse()
            state = .connected
            setAuthenticatedForProximity(true)
            scheduleRSSIRead(after: 1)
            onReady?()
        } catch {
            if let id = peripheral?.identifier {
                peripheralCooldown.recordFailure(for: id, kind: .handshakeRejected, now: Date())
            }
            fail("BLE handshake rejected: \(error)")
        }
    }

    private func receiveClipboardChunk(_ data: Data) {
        guard let receiveCipher else { return }
        do {
            let frame = try BleFrameCodec.decode(data)
            guard let ciphertext = try reassembler.accept(frame) else { return }
            onPayload?(try receiveCipher.decrypt(ciphertext))
        } catch {
            onError?("Dropping invalid BLE clipboard frame: \(error)")
        }
    }

    private func receiveNotifyPushChunk(_ data: Data) {
        guard let receiveCipher else { return }
        do {
            let frame = try BleFrameCodec.decode(data)
            guard let ciphertext = try notifyPushReassembler.accept(frame) else { return }
            onPayload?(try receiveCipher.decrypt(ciphertext))
        } catch {
            onError?("Dropping invalid BLE notification frame: \(error)")
        }
    }

    private func enqueue(_ writes: [PendingWrite]) {
        writeQueue.append(contentsOf: writes)
        drainWriteQueue()
    }

    private func enqueueClipboard(_ writes: [PendingWrite]) {
        if currentWrite == nil, writeQueue.isEmpty {
            enqueue(writes)
        } else {
            pendingClipboardWrites = writes
        }
    }

    private func drainWriteQueue() {
        guard currentWrite == nil, let peripheral, isUsable(peripheral) else { return }
        while isUsable(peripheral) {
            if writeQueue.isEmpty, let pendingClipboardWrites {
                writeQueue = pendingClipboardWrites
                self.pendingClipboardWrites = nil
            }
            guard let write = writeQueue.first else { return }
            switch write.deliveryMode {
            case .acknowledged:
                writeQueue.removeFirst()
                currentWrite = write
                peripheral.writeValue(write.data, for: write.characteristic, type: .withResponse)
                scheduleWriteAcknowledgementTimeout(for: write.token)
                return
            case .unacknowledged:
                guard peripheral.canSendWriteWithoutResponse else { return }
                writeQueue.removeFirst()
                guard
                    write.characteristic.properties.contains(.writeWithoutResponse),
                    write.data.count <= peripheral.maximumWriteValueLength(for: .withoutResponse)
                else {
                    write.completion?(.failure(BleDeliveryError.notConnected))
                    continue
                }
                peripheral.writeValue(write.data, for: write.characteristic, type: .withoutResponse)
                write.completion?(.success(()))
            }
        }
    }

    private func scheduleWriteAcknowledgementTimeout(for token: UUID) {
        let timeout = DispatchWorkItem { [weak self] in
            guard let self, self.currentWrite?.token == token else { return }
            self.fail("BLE control write acknowledgement missing; reconnecting")
        }
        writeTimeoutWorkItem = timeout
        DispatchQueue.main.asyncAfter(deadline: .now() + 15, execute: timeout)
    }

    private func completeControlWriteProvenByPeerResponse() {
        guard let write = currentWrite, write.deliveryMode == .acknowledged else { return }
        writeTimeoutWorkItem?.cancel()
        writeTimeoutWorkItem = nil
        currentWrite = nil
        write.completion?(.success(()))
        drainWriteQueue()
    }

    private func clearProtocolSession(reportPresenceLoss: Bool = true) {
        rssiPollWorkItem?.cancel()
        rssiPollWorkItem = nil
        if isAuthenticatedForProximity {
            isAuthenticatedForProximity = false
            if reportPresenceLoss {
                onAuthenticatedConnectionChange?(false)
            }
        }
        failPendingDeliveries(BleDeliveryError.notConnected)
        controlCharacteristic = nil
        clipboardCharacteristic = nil
        notifyPushCharacteristic = nil
        noiseInitiator = nil
        handshakeAwaitingFinished = false
        sendCipher = nil
        receiveCipher = nil
        remoteStaticPublicKey = nil
        reassembler.reset()
        notifyPushReassembler.reset()
        nextMessageId = 0
        writeTimeoutWorkItem?.cancel()
        writeTimeoutWorkItem = nil
        connectionTimeoutWorkItem?.cancel()
        connectionTimeoutWorkItem = nil
        handshakeTimeoutWorkItem?.cancel()
        handshakeTimeoutWorkItem = nil
        missingServiceDiscoveryWorkItem?.cancel()
        missingServiceDiscoveryWorkItem = nil
        missingServiceDiscoveryAttempts = 0
        handshakeSent = false
    }

    private func setAuthenticatedForProximity(_ authenticated: Bool) {
        guard authenticated != isAuthenticatedForProximity else { return }
        isAuthenticatedForProximity = authenticated
        logger.info("BLE proximity authentication state changed authenticated=\(authenticated, privacy: .public)")
        onAuthenticatedConnectionChange?(authenticated)
    }

    func expediteRSSIRead(after delay: TimeInterval) {
        guard rssiPollWorkItem != nil else { return }
        scheduleRSSIRead(after: delay)
    }

    private func scheduleRSSIRead(after delay: TimeInterval = 2) {
        rssiPollWorkItem?.cancel()
        guard shouldRun, isAuthenticatedForProximity else { return }
        let poll = DispatchWorkItem { [weak self, weak peripheral] in
            guard
                let self,
                let peripheral,
                self.isAuthenticatedForProximity,
                self.state == .connected,
                self.isUsable(peripheral)
            else { return }
            self.rssiPollWorkItem = nil
            self.logger.info("BLE RSSI read requested")
            peripheral.readRSSI()
        }
        rssiPollWorkItem = poll
        DispatchQueue.main.asyncAfter(deadline: .now() + delay, execute: poll)
    }

    private func resetAfterCentralBecameUnavailable() {
        central?.stopScan()
        connectionTimeoutWorkItem?.cancel()
        connectionTimeoutWorkItem = nil
        handshakeTimeoutWorkItem?.cancel()
        handshakeTimeoutWorkItem = nil
        cooldownRescanWorkItem?.cancel()
        cooldownRescanWorkItem = nil
        disconnectRecoveryWorkItem?.cancel()
        disconnectRecoveryWorkItem = nil
        clearProtocolSession()
        if let peripheral, peripheral.state == .connected || peripheral.state == .connecting {
            central?.cancelPeripheralConnection(peripheral)
        }
        releasePeripheral()
        state = .unavailable
    }

    private func retryMissingServiceDiscovery(on peripheral: CBPeripheral) -> Bool {
        let maximumAttempts = 3
        guard missingServiceDiscoveryAttempts < maximumAttempts else { return false }
        missingServiceDiscoveryAttempts += 1
        let attempt = missingServiceDiscoveryAttempts
        logger.info("BLE service missing; retrying discovery in place (attempt \(attempt, privacy: .public))")
        missingServiceDiscoveryWorkItem?.cancel()
        let retry = DispatchWorkItem { [weak self, weak peripheral] in
            guard
                let self,
                let peripheral,
                self.isUsable(peripheral),
                self.state == .connecting
            else { return }
            peripheral.discoverServices(nil)
        }
        missingServiceDiscoveryWorkItem = retry
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.75, execute: retry)
        return true
    }

    private func releasePeripheral(_ candidate: CBPeripheral? = nil) {
        guard candidate == nil || peripheral === candidate else { return }
        peripheral?.delegate = nil
        peripheral = nil
    }

    private func fail(_ message: String) {
        guard state != .disconnecting, state != .stopped else { return }
        logger.error("\(message, privacy: .public)")
        state = .disconnecting
        clearProtocolSession()
        onError?(message)
        guard let peripheral else {
            beginScanningIfPossible()
            return
        }
        switch peripheral.state {
        case .connected, .connecting:
            central?.cancelPeripheralConnection(peripheral)
            scheduleForcedDisconnectRecovery(for: peripheral)
        case .disconnecting:
            scheduleForcedDisconnectRecovery(for: peripheral)
        case .disconnected:
            releasePeripheral(peripheral)
            beginScanningIfPossible()
        @unknown default:
            releasePeripheral(peripheral)
            beginScanningIfPossible()
        }
    }

    private func scheduleConnectionTimeout(for candidate: CBPeripheral) {
        connectionTimeoutWorkItem?.cancel()
        let timeout = DispatchWorkItem { [weak self, weak candidate] in
            guard
                let self,
                let candidate,
                self.peripheral === candidate,
                self.state == .connecting
            else { return }
            self.fail("BLE connection timed out; reconnecting")
        }
        connectionTimeoutWorkItem = timeout
        DispatchQueue.main.asyncAfter(deadline: .now() + 8, execute: timeout)
    }

    private func scheduleHandshakeTimeout(for candidate: CBPeripheral) {
        handshakeTimeoutWorkItem?.cancel()
        let timeout = DispatchWorkItem { [weak self, weak candidate] in
            guard
                let self,
                let candidate,
                self.peripheral === candidate,
                self.state == .connecting || self.state == .handshaking
            else { return }
            self.peripheralCooldown.recordFailure(for: candidate.identifier, kind: .timeout, now: Date())
            self.fail("BLE handshake timed out; reconnecting")
        }
        handshakeTimeoutWorkItem = timeout
        DispatchQueue.main.asyncAfter(deadline: .now() + handshakeTimeoutInterval, execute: timeout)
    }

    private func scheduleCooldownRescanIfNeeded(now: Date = Date()) {
        guard let expiry = peripheralCooldown.earliestExpiry(after: now) else { return }
        let delay = max(0.5, expiry.timeIntervalSince(now) + 0.1)
        cooldownRescanWorkItem?.cancel()
        let work = DispatchWorkItem { [weak self] in
            guard let self else { return }
            self.cooldownRescanWorkItem = nil
            self.peripheralCooldown.pruneExpired(now: Date())
            guard self.shouldRun,
                  self.peripheral == nil,
                  self.state == .scanning,
                  let central = self.central,
                  central.state == .poweredOn
            else { return }
            central.stopScan()
            central.scanForPeripherals(withServices: [self.discoveryService], options: [
                CBCentralManagerScanOptionAllowDuplicatesKey: false,
            ])
        }
        cooldownRescanWorkItem = work
        DispatchQueue.main.asyncAfter(deadline: .now() + delay, execute: work)
    }

    private func scheduleForcedDisconnectRecovery(for candidate: CBPeripheral) {
        disconnectRecoveryWorkItem?.cancel()
        let recovery = DispatchWorkItem { [weak self, weak candidate] in
            guard
                let self,
                let candidate,
                self.shouldRun,
                self.peripheral === candidate,
                self.state == .disconnecting
            else { return }
            self.logger.error("CoreBluetooth did not finish disconnect; resuming BLE scan")
            self.releasePeripheral(candidate)
            self.beginScanningIfPossible()
        }
        disconnectRecoveryWorkItem = recovery
        DispatchQueue.main.asyncAfter(deadline: .now() + 1, execute: recovery)
    }

    private func resumeScanningAfterDisconnect(_ candidate: CBPeripheral) {
        connectionTimeoutWorkItem?.cancel()
        connectionTimeoutWorkItem = nil
        handshakeTimeoutWorkItem?.cancel()
        handshakeTimeoutWorkItem = nil
        disconnectRecoveryWorkItem?.cancel()
        disconnectRecoveryWorkItem = nil
        clearProtocolSession()
        releasePeripheral(candidate)
        guard shouldRun else { return }
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) { [weak self] in
            self?.beginScanningIfPossible()
        }
    }

    private func isUsable(_ candidate: CBPeripheral?) -> Bool {
        guard let candidate else { return false }
        return peripheral === candidate
            && candidate.state == .connected
            && state != .disconnecting
            && state != .stopped
    }

    private func failPendingDeliveries(_ error: Error) {
        let writes = [currentWrite].compactMap { $0 } + writeQueue + (pendingClipboardWrites ?? [])
        currentWrite = nil
        writeQueue.removeAll()
        pendingClipboardWrites = nil
        writes.forEach { $0.completion?(.failure(error)) }
    }
}

extension BleCentralManager: CBCentralManagerDelegate {
    func centralManagerDidUpdateState(_ central: CBCentralManager) {
        logger.info("Central state changed: \(central.state.rawValue, privacy: .public)")
        guard shouldRun else { return }
        if central.state == .poweredOn {
            beginScanningIfPossible()
        } else {
            resetAfterCentralBecameUnavailable()
        }
    }

    func centralManager(
        _ central: CBCentralManager,
        didDiscover peripheral: CBPeripheral,
        advertisementData: [String: Any],
        rssi RSSI: NSNumber
    ) {
        guard shouldRun, self.peripheral == nil else { return }
        let now = Date()
        peripheralCooldown.pruneExpired(now: now)
        if peripheralCooldown.isSuppressed(peripheral.identifier, now: now) {
            logger.info("Skipping BLE peripheral on cooldown")
            scheduleCooldownRescanIfNeeded(now: now)
            return
        }
        cooldownRescanWorkItem?.cancel()
        cooldownRescanWorkItem = nil
        central.stopScan()
        self.peripheral = peripheral
        peripheral.delegate = self
        state = .connecting
        central.connect(peripheral)
        scheduleConnectionTimeout(for: peripheral)
    }

    func centralManager(_ central: CBCentralManager, didConnect peripheral: CBPeripheral) {
        guard shouldRun, self.peripheral === peripheral, peripheral.state == .connected else {
            central.cancelPeripheralConnection(peripheral)
            return
        }
        connectionTimeoutWorkItem?.cancel()
        connectionTimeoutWorkItem = nil
        missingServiceDiscoveryAttempts = 0
        logger.info("Connected to peripheral; discovering service")
        scheduleHandshakeTimeout(for: peripheral)
        peripheral.discoverServices([BleGattProfile.service])
    }

    func centralManager(_ central: CBCentralManager, didFailToConnect peripheral: CBPeripheral, error: Error?) {
        guard self.peripheral === peripheral else { return }
        onError?("BLE connection failed: \(error?.localizedDescription ?? "unknown error")")
        resumeScanningAfterDisconnect(peripheral)
    }

    func centralManager(_ central: CBCentralManager, didDisconnectPeripheral peripheral: CBPeripheral, error: Error?) {
        guard self.peripheral === peripheral else { return }
        if state == .handshaking {
            peripheralCooldown.recordFailure(for: peripheral.identifier, kind: .disconnectedDuringHandshake, now: Date())
        }
        if let error { onError?("BLE disconnected: \(error.localizedDescription)") }
        resumeScanningAfterDisconnect(peripheral)
    }
}

extension BleCentralManager: CBPeripheralDelegate {
    func peripheral(_ peripheral: CBPeripheral, didReadRSSI RSSI: NSNumber, error: Error?) {
        guard self.peripheral === peripheral, isAuthenticatedForProximity else { return }
        defer { scheduleRSSIRead() }
        if let error {
            logger.error("BLE RSSI read failed: \(error.localizedDescription, privacy: .public)")
            return
        }
        let rssi = RSSI.intValue
        guard (-127 ... 20).contains(rssi) else {
            logger.error("BLE RSSI sample ignored as invalid value=\(rssi, privacy: .public)")
            return
        }
        logger.info("BLE RSSI read completed value=\(rssi, privacy: .public)")
        onRSSI?(rssi)
    }

    func peripheral(_ peripheral: CBPeripheral, didDiscoverServices error: Error?) {
        guard isUsable(peripheral) else { return }
        logger.info("Service discovery completed; error=\(error?.localizedDescription ?? "none", privacy: .public), count=\(peripheral.services?.count ?? 0)")
        if let error {
            fail("BLE service discovery failed: \(error.localizedDescription)")
            return
        }
        guard let service = peripheral.services?.first(where: { $0.uuid == BleGattProfile.service }) else {
            if retryMissingServiceDiscovery(on: peripheral) { return }
            peripheralCooldown.recordFailure(for: peripheral.identifier, kind: .incompatibleService, now: Date())
            fail("Android did not expose the SkeinLink BLE service")
            return
        }
        missingServiceDiscoveryWorkItem?.cancel()
        missingServiceDiscoveryWorkItem = nil
        missingServiceDiscoveryAttempts = 0
        peripheral.discoverCharacteristics(
            [BleGattProfile.control, BleGattProfile.clipboard, BleGattProfile.notifyPush],
            for: service
        )
    }

    func peripheral(_ peripheral: CBPeripheral, didDiscoverCharacteristicsFor service: CBService, error: Error?) {
        guard isUsable(peripheral) else { return }
        logger.info("Characteristic discovery completed; error=\(error?.localizedDescription ?? "none", privacy: .public), count=\(service.characteristics?.count ?? 0)")
        if let error {
            fail("BLE characteristic discovery failed: \(error.localizedDescription)")
            return
        }
        controlCharacteristic = service.characteristics?.first(where: { $0.uuid == BleGattProfile.control })
        clipboardCharacteristic = service.characteristics?.first(where: { $0.uuid == BleGattProfile.clipboard })
        notifyPushCharacteristic = service.characteristics?.first(where: { $0.uuid == BleGattProfile.notifyPush })
        guard let controlCharacteristic, let clipboardCharacteristic, let notifyPushCharacteristic else {
            peripheralCooldown.recordFailure(for: peripheral.identifier, kind: .incompatibleService, now: Date())
            fail("Android BLE service is missing CONTROL, CLIPBOARD, or NOTIFY_PUSH")
            return
        }
        peripheral.setNotifyValue(true, for: controlCharacteristic)
        peripheral.setNotifyValue(true, for: clipboardCharacteristic)
        peripheral.setNotifyValue(true, for: notifyPushCharacteristic)
    }

    func peripheral(_ peripheral: CBPeripheral, didUpdateNotificationStateFor characteristic: CBCharacteristic, error: Error?) {
        guard isUsable(peripheral) else { return }
        logger.info("Notify state for \(characteristic.uuid.uuidString, privacy: .public): \(characteristic.isNotifying), error=\(error?.localizedDescription ?? "none", privacy: .public)")
        if let error {
            fail("BLE subscription failed: \(error.localizedDescription)")
            return
        }
        beginHandshakeIfReady()
    }

    func peripheral(_ peripheral: CBPeripheral, didUpdateValueFor characteristic: CBCharacteristic, error: Error?) {
        guard isUsable(peripheral) else { return }
        if let error {
            onError?("BLE notification failed: \(error.localizedDescription)")
            return
        }
        guard let data = characteristic.value else { return }
        onActivity?()
        switch characteristic.uuid {
        case BleGattProfile.control:
            receiveHandshake(data)
        case BleGattProfile.clipboard:
            receiveClipboardChunk(data)
        case BleGattProfile.notifyPush:
            receiveNotifyPushChunk(data)
        default:
            break
        }
    }

    func peripheral(_ peripheral: CBPeripheral, didWriteValueFor characteristic: CBCharacteristic, error: Error?) {
        guard self.peripheral === peripheral else { return }
        writeTimeoutWorkItem?.cancel()
        writeTimeoutWorkItem = nil
        guard let completedWrite = currentWrite else {
            logger.debug("Ignoring delayed BLE control-write acknowledgement")
            return
        }
        currentWrite = nil
        if let error {
            completedWrite.completion?(.failure(error))
            fail("BLE control write failed: \(error.localizedDescription)")
        } else if isUsable(peripheral) {
            completedWrite.completion?(.success(()))
            drainWriteQueue()
        } else {
            completedWrite.completion?(.failure(BleDeliveryError.notConnected))
        }
    }

    func peripheral(_ peripheral: CBPeripheral, didModifyServices invalidatedServices: [CBService]) {
        guard isUsable(peripheral) else { return }
        guard invalidatedServices.contains(where: { $0.uuid == BleGattProfile.service }) else { return }
        logger.info("Android BLE service changed; rediscovering in place")
        clearProtocolSession()
        state = .connecting
        peripheral.discoverServices([BleGattProfile.service])
        scheduleHandshakeTimeout(for: peripheral)
    }

    func peripheralIsReady(toSendWriteWithoutResponse peripheral: CBPeripheral) {
        guard self.peripheral === peripheral else { return }
        drainWriteQueue()
    }
}
