import Foundation
import os

enum UsbConnectionState: Equatable {
    case stopped
    case searching
    case connected
}

func performUsbProxyWrite(
    failureReported: inout Bool,
    write: () throws -> Void
) -> Error? {
    guard !failureReported else { return nil }
    do {
        try write()
        return nil
    } catch {
        failureReported = true
        return error
    }
}

final class UsbTransport: PeerLink, @unchecked Sendable {
    var onStateChange: ((UsbConnectionState) -> Void)?
    var onPayload: ((Data) -> Void)?
    var onError: ((String) -> Void)?

    var expectsTraffic: Bool {
        get {
            expectationLock.lock()
            defer { expectationLock.unlock() }
            return expectsTrafficValue
        }
        set {
            expectationLock.lock()
            expectsTrafficValue = newValue
            expectationLock.unlock()
        }
    }

    private let expectationLock = NSLock()
    private var expectsTrafficValue = true

    private let log = Logger(subsystem: "com.skeinlink.mac", category: "UsbTransport")
    private let localStatic: BleX25519KeyPair
    private let host = AoaHost()
    private let writeQueue = DispatchQueue(label: "com.skeinlink.mac.usb.write")
    private let stateLock = NSLock()

    private let proxy = UsbStreamProxy()
    private var pumpThread: Thread?
    private var session: SecureStreamSession?
    private var proxyWriteFailureReported = false
    private let retryWait = ConnectionRetryWait()
    private var deviceWakeMonitor: UsbDeviceWakeMonitor?

    init(localStatic: BleX25519KeyPair) {
        self.localStatic = localStatic
        proxy.sendFrame = { [weak self] kind, streamId, payload in
            self?.enqueue(MuxFrame.encode(kind: kind, streamId: streamId, payload: payload))
        }
    }

    private func enqueue(_ frame: Data) {
        writeQueue.async { [weak self] in
            guard let self else { return }
            var failure: Error?
            self.stateLock.lock()
            if let session = self.session, !self.proxyWriteFailureReported {
                failure =
                    performUsbProxyWrite(failureReported: &self.proxyWriteFailureReported) {
                        try session.writeFrame(frame)
                    }
            }
            self.stateLock.unlock()

            guard let failure else { return }
            self.log.error("USB proxy write failed; reconnecting: \(String(describing: failure), privacy: .public)")
            self.onError?("USB: \(failure)")
            self.proxy.closeAll()
            self.host.disconnect()
        }
    }

    func start() {
        guard let run = retryWait.start() else { return }
        deviceWakeMonitor = UsbDeviceWakeMonitor { [weak self] in self?.requestReconnect() }
        let thread = Thread { [weak self] in self?.pump(run: run) }
        thread.name = "SkeinLink-USB"
        thread.stackSize = 512 * 1024
        pumpThread = thread
        onStateChange?(.searching)
        thread.start()
    }

    func stop() {
        retryWait.stop()
        deviceWakeMonitor = nil
        stateLock.lock()
        session = nil
        stateLock.unlock()

        host.disconnect()
        pumpThread = nil
        onStateChange?(.stopped)
    }

    var isConnected: Bool {
        stateLock.lock()
        defer { stateLock.unlock() }
        return session != nil
    }

    func send(_ payload: Data) async throws {
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            writeQueue.async { [weak self] in
                guard let self else {
                    continuation.resume()
                    return
                }
                self.stateLock.lock()
                defer { self.stateLock.unlock() }
                guard let session = self.session else {
                    continuation.resume(throwing: AoaError.noDeviceFound)
                    return
                }
                do {
                    try session.writeFrame(MuxFrame.control(payload))
                    continuation.resume()
                } catch {
                    continuation.resume(throwing: error)
                }
            }
        }
    }


    func requestReconnect() { retryWait.wake() }

    private func pump(run: UInt64) {
        var backoff = ConnectionRetryBackoff(initial: 2, maximum: 60)
        while let attempt = retryWait.ticket(for: run) {
            var missingDevice = false
            do {
                log.debug("USB discovery attempt")
                let stream = try host.connect()
                guard retryWait.ticket(for: run) != nil else { host.disconnect(); break }
                stream.drainStaleBytes()
                stream.ioTimeout = UsbBulkStream.handshakeLivenessTimeout
                stream.livenessTimeout = UsbBulkStream.handshakeLivenessTimeout
                log.info("Bulk pipes ready; starting session handshake as initiator")
                let session = try SecureStreamSession.handshake(
                    stream: stream,
                    localStatic: localStatic,
                    isInitiator: true
                )
                stream.ioTimeout = 6.0
                stateLock.lock()
                guard retryWait.ticket(for: run) != nil else {
                    stateLock.unlock()
                    host.disconnect()
                    return
                }
                self.session = session
                proxyWriteFailureReported = false
                stateLock.unlock()

                backoff.reset()
                log.info("USB accessory session established")
                onStateChange?(.connected)

                while retryWait.ticket(for: run) != nil {
                    stream.livenessTimeout = expectsTraffic ? UsbBulkStream.defaultLivenessTimeout : .infinity
                    guard let frame = try session.readFrame() else { break }
                    guard let muxed = MuxFrame.decode(frame) else {
                        log.error("Dropping an unparseable mux frame")
                        continue
                    }
                    switch muxed.kind {
                    case MuxFrame.kindControl:
                        onPayload?(muxed.payload)
                    default:
                        proxy.handle(muxed)
                    }
                }
            } catch {
                stateLock.lock()
                let failureWasAlreadyReported = proxyWriteFailureReported
                stateLock.unlock()
                missingDevice = isMissingDevice(error)
                if retryWait.ticket(for: run) != nil, !missingDevice, !failureWasAlreadyReported {
                    log.error("USB session ended: \(String(describing: error), privacy: .public)")
                    onError?("USB: \(error)")
                }
            }

            stateLock.lock()
            let wasConnected = session != nil
            session = nil
            proxyWriteFailureReported = false
            stateLock.unlock()
            proxy.closeAll()
            host.disconnect()

            guard retryWait.ticket(for: run) != nil else { break }
            if wasConnected { onStateChange?(.searching) }
            let delay = min(backoff.delay(), missingDevice ? 60 : 30)
            switch retryWait.wait(after: attempt, seconds: delay) {
            case .signalled: backoff.reset()
            case .stopped: return
            case .elapsed: break
            }
        }
        onStateChange?(.stopped)
    }

    private func isMissingDevice(_ error: Error) -> Bool {
        guard let aoaError = error as? AoaError else { return false }
        switch aoaError {
        case .noDeviceFound, .reenumerationTimedOut, .accessoryModeUnsupported, .peerSilent:
            return true
        case let .transferFailed(underlying):
            return isUsbDeviceGone(underlying)
        default:
            return false
        }
    }
}
