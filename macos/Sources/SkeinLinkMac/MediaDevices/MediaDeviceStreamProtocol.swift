import Foundation

let skeinLinkMicrophoneStreamPort: UInt16 = 58_002
let microphoneStreamMagic: UInt32 = 0x534B4155 // SKAU
let mediaDeviceStreamVersion: UInt32 = 1
let maximumAudioChunkSize = 256 * 1_024

struct MicrophoneStreamHeader: Equatable {
    let sampleRate: Int
    let channels: Int
    let bytesPerSample: Int

    static func decode(_ data: Data) throws -> MicrophoneStreamHeader {
        guard data.count == 20 else { throw MediaDeviceStreamError.invalidHeader }
        let values = data.bigEndianUInt32s
        guard values[0] == microphoneStreamMagic, values[1] == mediaDeviceStreamVersion,
              values[2] == 48_000, values[3] == 1, values[4] == 2 else {
            throw MediaDeviceStreamError.unsupportedAudioFormat
        }
        return MicrophoneStreamHeader(
            sampleRate: Int(values[2]),
            channels: Int(values[3]),
            bytesPerSample: Int(values[4])
        )
    }
}

enum MediaDeviceStreamError: Error, LocalizedError {
    case invalidHeader
    case invalidPayloadLength
    case unsupportedAudioFormat
    case listenerUnavailable

    var errorDescription: String? {
        switch self {
        case .invalidHeader: "Invalid Android media stream header"
        case .invalidPayloadLength: "Invalid Android media payload length"
        case .unsupportedAudioFormat: "Android microphone sent an unsupported PCM format"
        case .listenerUnavailable: "Android media listener is unavailable"
        }
    }
}

private extension Data {
    var bigEndianUInt32s: [UInt32] {
        stride(from: 0, to: count, by: 4).map { offset in
            self[offset ..< offset + 4].reduce(UInt32(0)) { ($0 << 8) | UInt32($1) }
        }
    }
}
