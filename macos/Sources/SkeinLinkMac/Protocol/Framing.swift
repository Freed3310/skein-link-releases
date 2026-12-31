import Foundation

enum Framing {
    static let maxFrameSize = 16 * 1024 * 1024

    static func frame(_ payload: Data) -> Data {
        var length = UInt32(payload.count).bigEndian
        var out = Data(bytes: &length, count: 4)
        out.append(payload)
        return out
    }

    static func parseLength(_ header: Data) -> Int? {
        guard header.count == 4 else { return nil }
        let length = header.reduce(UInt32(0)) { ($0 << 8) | UInt32($1) }
        guard length <= UInt32(maxFrameSize) else { return nil }
        return Int(length)
    }
}
