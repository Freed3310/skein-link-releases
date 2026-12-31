import Foundation
import Network
import os

final class UsbStreamProxy {
    private let log = Logger(subsystem: "com.skeinlink.mac", category: "UsbProxy")
    private let queue = DispatchQueue(label: "com.skeinlink.mac.usb.proxy")
    private var connections: [UInt32: NWConnection] = [:]
    private let lock = NSLock()

    var sendFrame: ((UInt8, UInt32, Data) -> Void)?

    func handle(_ frame: MuxFrame.Decoded) {
        switch frame.kind {
        case MuxFrame.kindOpen:
            open(streamId: frame.streamId, payload: frame.payload)
        case MuxFrame.kindData:
            connection(for: frame.streamId)?.send(
                content: frame.payload,
                completion: .contentProcessed { [weak self] error in
                    guard let self, let error else { return }
                    self.log.error(
                        "Local stream \(frame.streamId, privacy: .public) rejected USB data: \(String(describing: error), privacy: .public)"
                    )
                    self.close(streamId: frame.streamId, notifyPeer: true)
                }
            )
        case MuxFrame.kindClose:
            close(streamId: frame.streamId, notifyPeer: false)
        default:
            break
        }
    }

    func closeAll() {
        lock.lock()
        let all = connections
        connections.removeAll()
        lock.unlock()
        all.values.forEach { $0.cancel() }
    }

    private func open(streamId: UInt32, payload: Data) {
        guard payload.count >= 2 else {
            log.error("OPEN without a target port")
            return
        }
        let bytes = [UInt8](payload.prefix(2))
        let port = UInt16(bytes[0]) << 8 | UInt16(bytes[1])
        guard let nwPort = NWEndpoint.Port(rawValue: port) else { return }

        let connection = NWConnection(host: .ipv4(.loopback), port: nwPort, using: .tcp)
        lock.lock()
        connections[streamId] = connection
        lock.unlock()

        connection.stateUpdateHandler = { [weak self] state in
            switch state {
            case .failed, .cancelled:
                self?.close(streamId: streamId, notifyPeer: true)
            default:
                break
            }
        }
        connection.start(queue: queue)
        receive(on: connection, streamId: streamId)
        log.info("Forwarding cable stream \(streamId, privacy: .public) to 127.0.0.1:\(port, privacy: .public)")
    }

    private func receive(on connection: NWConnection, streamId: UInt32) {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 64 * 1024) { [weak self] data, _, isComplete, error in
            guard let self else { return }
            if let data, !data.isEmpty {
                self.sendFrame?(MuxFrame.kindData, streamId, data)
            }
            if isComplete || error != nil {
                self.close(streamId: streamId, notifyPeer: true)
                return
            }
            self.receive(on: connection, streamId: streamId)
        }
    }

    private func close(streamId: UInt32, notifyPeer: Bool) {
        lock.lock()
        let connection = connections.removeValue(forKey: streamId)
        lock.unlock()
        guard connection != nil else { return }
        connection?.cancel()
        if notifyPeer { sendFrame?(MuxFrame.kindClose, streamId, Data()) }
    }

    private func connection(for streamId: UInt32) -> NWConnection? {
        lock.lock()
        defer { lock.unlock() }
        return connections[streamId]
    }
}
