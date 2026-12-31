import Foundation

enum BleFrameError: Error, CustomStringConvertible {
    case malformed(String)

    var description: String {
        switch self {
        case let .malformed(reason): return "Malformed BLE frame: \(reason)"
        }
    }
}

struct BleFrame: Equatable {
    let messageId: UInt16
    let sequence: UInt16
    let total: UInt16
    let data: Data
}

enum BleFrameCodec {
    static let headerSize = 6

    static func encode(_ frame: BleFrame) -> Data {
        var output = Data()
        output.reserveCapacity(headerSize + frame.data.count)
        appendUInt16(frame.messageId, to: &output)
        appendUInt16(frame.sequence, to: &output)
        appendUInt16(frame.total, to: &output)
        output.append(frame.data)
        return output
    }

    static func decode(_ data: Data) throws -> BleFrame {
        guard data.count >= headerSize else { throw BleFrameError.malformed("shorter than 6-byte header") }
        let bytes = [UInt8](data.prefix(headerSize))
        return BleFrame(
            messageId: readUInt16(bytes, offset: 0),
            sequence: readUInt16(bytes, offset: 2),
            total: readUInt16(bytes, offset: 4),
            data: data.dropFirst(headerSize)
        )
    }

    static func chunk(messageId: UInt16, payload: Data, maxChunkDataSize: Int) throws -> [BleFrame] {
        guard maxChunkDataSize > 0 else { throw BleFrameError.malformed("chunk capacity must be positive") }
        if payload.isEmpty {
            return [BleFrame(messageId: messageId, sequence: 0, total: 1, data: Data())]
        }
        let count = (payload.count + maxChunkDataSize - 1) / maxChunkDataSize
        guard count <= Int(UInt16.max) else { throw BleFrameError.malformed("too many chunks") }
        return (0..<count).map { sequence in
            let start = sequence * maxChunkDataSize
            let end = min(start + maxChunkDataSize, payload.count)
            return BleFrame(
                messageId: messageId,
                sequence: UInt16(sequence),
                total: UInt16(count),
                data: payload[start..<end]
            )
        }
    }

    private static func appendUInt16(_ value: UInt16, to data: inout Data) {
        data.append(UInt8(value >> 8))
        data.append(UInt8(value & 0xFF))
    }

    private static func readUInt16(_ bytes: [UInt8], offset: Int) -> UInt16 {
        (UInt16(bytes[offset]) << 8) | UInt16(bytes[offset + 1])
    }
}

final class BleFrameReassembler {
    private let maximumPendingMessages: Int
    private let maximumChunksPerMessage: Int
    private let maximumPayloadSize: Int
    private var pending: [UInt16: [Data?]] = [:]

    init(maximumPendingMessages: Int = 8, maximumChunksPerMessage: Int = 4096, maximumPayloadSize: Int = 16 * 1024 * 1024) {
        self.maximumPendingMessages = maximumPendingMessages
        self.maximumChunksPerMessage = maximumChunksPerMessage
        self.maximumPayloadSize = maximumPayloadSize
    }

    func accept(_ frame: BleFrame) throws -> Data? {
        guard frame.total > 0 else { throw BleFrameError.malformed("total must be positive") }
        guard frame.sequence < frame.total else { throw BleFrameError.malformed("sequence is out of range") }
        guard Int(frame.total) <= maximumChunksPerMessage else { throw BleFrameError.malformed("chunk count exceeds limit") }
        if pending[frame.messageId] == nil, pending.count >= maximumPendingMessages {
            throw BleFrameError.malformed("too many incomplete messages")
        }

        var slots = pending[frame.messageId] ?? Array(repeating: nil, count: Int(frame.total))
        if slots.count != Int(frame.total) {
            slots = Array(repeating: nil, count: Int(frame.total))
        }
        slots[Int(frame.sequence)] = frame.data
        let accumulatedSize = slots.compactMap { $0?.count }.reduce(0, +)
        guard accumulatedSize <= maximumPayloadSize else {
            pending.removeValue(forKey: frame.messageId)
            throw BleFrameError.malformed("payload exceeds limit")
        }
        pending[frame.messageId] = slots
        guard slots.allSatisfy({ $0 != nil }) else { return nil }
        pending.removeValue(forKey: frame.messageId)
        return slots.compactMap { $0 }.reduce(into: Data()) { $0.append($1) }
    }

    func reset() {
        pending.removeAll()
    }
}
