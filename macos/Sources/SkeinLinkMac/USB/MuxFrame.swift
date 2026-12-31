import Foundation

enum MuxFrame {
    static let kindControl: UInt8 = 0
    static let kindOpen: UInt8 = 1
    static let kindData: UInt8 = 2
    static let kindClose: UInt8 = 3

    static let headerSize = 5
    static let controlStreamId: UInt32 = 0

    static func firstStreamId(isInitiator: Bool) -> UInt32 { isInitiator ? 2 : 3 }
    static func nextStreamId(_ previous: UInt32) -> UInt32 { previous &+ 2 }

    struct Decoded: Equatable {
        let kind: UInt8
        let streamId: UInt32
        let payload: Data
    }

    static func encode(kind: UInt8, streamId: UInt32, payload: Data) -> Data {
        var out = Data(capacity: headerSize + payload.count)
        out.append(kind)
        out.append(UInt8(truncatingIfNeeded: streamId >> 24))
        out.append(UInt8(truncatingIfNeeded: streamId >> 16))
        out.append(UInt8(truncatingIfNeeded: streamId >> 8))
        out.append(UInt8(truncatingIfNeeded: streamId))
        out.append(payload)
        return out
    }

    static func control(_ payload: Data) -> Data {
        encode(kind: kindControl, streamId: controlStreamId, payload: payload)
    }

    static func decode(_ frame: Data) -> Decoded? {
        guard frame.count >= headerSize else { return nil }
        let bytes = [UInt8](frame.prefix(headerSize))
        let kind = bytes[0]
        guard kind <= kindClose else { return nil }
        let streamId = (UInt32(bytes[1]) << 24) | (UInt32(bytes[2]) << 16) | (UInt32(bytes[3]) << 8) | UInt32(bytes[4])
        return Decoded(kind: kind, streamId: streamId, payload: Data(frame.dropFirst(headerSize)))
    }
}
