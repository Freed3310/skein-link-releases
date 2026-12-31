import Foundation

let skeinLinkMirrorStreamPort = 57_998
let mirrorStreamMagic: UInt32 = 0x534B4D52
let mirrorViewerMagic: UInt32 = 0x534B4D56
let mirrorStreamVersion: UInt32 = 1
let maximumMirrorAccessUnitSize = 8 * 1_024 * 1_024

struct MirrorStreamHeader: Equatable {
    let width: Int
    let height: Int
    let rotationDegrees: Int

    static func decode(_ data: Data) throws -> MirrorStreamHeader {
        guard data.count == 20 else { throw MirrorStreamError.invalidHeader }
        let values = data.bigEndianUInt32Values()
        guard values.count == 5, values[0] == mirrorStreamMagic else {
            throw MirrorStreamError.invalidHeader
        }
        guard values[1] == mirrorStreamVersion else {
            throw MirrorStreamError.unsupportedVersion(values[1])
        }
        let width = Int(values[2])
        let height = Int(values[3])
        let rotation = Int(Int32(bitPattern: values[4]))
        guard width > 0, height > 0, width <= 8_192, height <= 8_192 else {
            throw MirrorStreamError.invalidHeader
        }
        return MirrorStreamHeader(width: width, height: height, rotationDegrees: rotation)
    }

    func encode() -> Data {
        [mirrorStreamMagic, mirrorStreamVersion, UInt32(width), UInt32(height), UInt32(bitPattern: Int32(rotationDegrees))]
            .bigEndianData()
    }
}

enum MirrorConnectionHello: Equatable {
    case androidPublisher(MirrorStreamHeader)
    case androidViewer

    static func decode(_ data: Data) throws -> MirrorConnectionHello {
        guard data.count == 20 else { throw MirrorStreamError.invalidHeader }
        switch data.bigEndianUInt32(at: 0) {
        case mirrorStreamMagic:
            return .androidPublisher(try MirrorStreamHeader.decode(data))
        case mirrorViewerMagic:
            let values = data.bigEndianUInt32Values()
            guard values.count == 5, values[1] == mirrorStreamVersion else {
                throw MirrorStreamError.invalidHeader
            }
            return .androidViewer
        default:
            throw MirrorStreamError.invalidHeader
        }
    }
}

struct MirrorAccessUnitHeader: Equatable {
    let payloadLength: Int
    let presentationTimeUs: Int64
    let flags: Int32

    static func decode(_ data: Data) throws -> MirrorAccessUnitHeader {
        guard data.count == 16 else { throw MirrorStreamError.invalidAccessUnit }
        let length = Int(data.bigEndianUInt32(at: 0))
        let presentation = Int64(bitPattern: data.bigEndianUInt64(at: 4))
        let flags = Int32(bitPattern: data.bigEndianUInt32(at: 12))
        guard length > 0, length <= maximumMirrorAccessUnitSize else {
            throw MirrorStreamError.invalidAccessUnit
        }
        return MirrorAccessUnitHeader(
            payloadLength: length,
            presentationTimeUs: presentation,
            flags: flags
        )
    }
}

enum MirrorStreamError: Error, LocalizedError {
    case listenerUnavailable
    case invalidHeader
    case unsupportedVersion(UInt32)
    case invalidAccessUnit
    case closedMidFrame

    var errorDescription: String? {
        switch self {
        case .listenerUnavailable: "Mirror listener is unavailable"
        case .invalidHeader: "Android sent an invalid mirror stream header"
        case let .unsupportedVersion(version): "Unsupported mirror stream version: \(version)"
        case .invalidAccessUnit: "Android sent an invalid H.264 access unit"
        case .closedMidFrame: "Mirror connection closed mid-frame"
        }
    }
}

extension Data {
    func bigEndianUInt32Values() -> [UInt32] {
        stride(from: 0, to: count, by: 4).map(bigEndianUInt32(at:))
    }

    func bigEndianUInt32(at offset: Int) -> UInt32 {
        self[offset ..< offset + 4].reduce(UInt32(0)) { ($0 << 8) | UInt32($1) }
    }

    func bigEndianUInt64(at offset: Int) -> UInt64 {
        self[offset ..< offset + 8].reduce(UInt64(0)) { ($0 << 8) | UInt64($1) }
    }
}

extension Array where Element == UInt32 {
    func bigEndianData() -> Data {
        reduce(into: Data()) { result, value in
            var value = value.bigEndian
            Swift.withUnsafeBytes(of: &value) { result.append(contentsOf: $0) }
        }
    }
}
