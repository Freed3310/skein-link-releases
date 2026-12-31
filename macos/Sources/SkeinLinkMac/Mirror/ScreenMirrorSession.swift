import AppKit
import CoreImage
import CoreMedia
import VideoToolbox

enum ScreenMirrorSessionState: Equatable {
    case waiting
    case streaming
    case failed(String)
}

struct RemoteControlGesture: Equatable {
    enum Action: String {
        case probe
        case tap
        case swipe
        case text
        case showUnlock = "show_unlock"
        case secureText = "secure_text"
        case deleteBackward = "delete_backward"
        case deleteForward = "delete_forward"
        case selectAll = "select_all"
        case copy
        case cut
        case paste
        case enter
        case globalBack = "global_back"
        case globalHome = "global_home"
        case globalRecents = "global_recents"
        case universalEnter = "uc_enter"
        case universalExit = "uc_exit"
        case universalHeartbeat = "uc_heartbeat"
        case universalMove = "uc_move"
        case universalTap = "uc_tap"
        case universalLongPress = "uc_long_press"
        case universalSwipe = "uc_swipe"
        case universalScroll = "uc_scroll"
        case universalText = "uc_text"
        case universalDeleteBackward = "uc_delete_backward"
        case universalDeleteForward = "uc_delete_forward"
        case universalSelectAll = "uc_select_all"
        case universalCopy = "uc_copy"
        case universalCut = "uc_cut"
        case universalPaste = "uc_paste"
        case universalEnterKey = "uc_enter_key"
        case universalBack = "uc_back"
    }

    let action: Action
    let startX: Int
    let startY: Int
    let endX: Int
    let endY: Int
    let durationMs: Int
    let text: String

    init(
        action: Action,
        startX: Int = 0,
        startY: Int = 0,
        endX: Int = 0,
        endY: Int = 0,
        durationMs: Int = 0,
        text: String = ""
    ) {
        self.action = action
        self.startX = startX
        self.startY = startY
        self.endX = endX
        self.endY = endY
        self.durationMs = durationMs
        self.text = text
    }

    static let probe = RemoteControlGesture(action: .probe)
}

@MainActor
final class ScreenMirrorSession: ObservableObject {
    @Published private(set) var state: ScreenMirrorSessionState = .waiting
    @Published private(set) var width = 0
    @Published private(set) var height = 0
    @Published private(set) var sourceRotationDegrees = 0
    @Published private(set) var startedAt: Date?
    @Published var displayRotationDegrees = 0
    @Published private(set) var remoteControlEnabled = false
    @Published private(set) var remoteControlError: String?

    let screenshotStorageSettings = ScreenshotStorageSettingsStore()
    lazy var renderer = H264FrameRenderer(storageSettings: screenshotStorageSettings)

    func begin(header: MirrorStreamHeader) {
        renderer.reset()
        width = header.width
        height = header.height
        sourceRotationDegrees = header.rotationDegrees
        displayRotationDegrees = 0
        remoteControlEnabled = false
        remoteControlError = nil
        startedAt = Date()
        state = .streaming
    }

    func rotateClockwise() {
        displayRotationDegrees = (displayRotationDegrees + 90) % 360
    }

    func saveSnapshot() throws -> URL {
        try renderer.saveSnapshot()
    }

    func setRemoteControlEnabled(_ enabled: Bool) {
        guard state == .streaming else {
            remoteControlEnabled = false
            return
        }
        remoteControlEnabled = enabled
        remoteControlError = nil
    }

    func applyRemoteControlResult(accepted: Bool, error: String?) {
        guard state == .streaming else { return }
        if accepted {
            remoteControlError = nil
        } else {
            if let error, ["accessibility_disabled", "mirror_inactive", "device_disconnected"].contains(error) {
                remoteControlEnabled = false
            }
            remoteControlError = error ?? "gesture_rejected"
        }
    }

    func fail(_ message: String) {
        state = .failed(message)
    }

    func end() {
        guard state != .waiting else { return }
        renderer.reset()
        guard state == .streaming else { return }
        state = .waiting
        startedAt = nil
        remoteControlEnabled = false
        remoteControlError = nil
    }
}

final class H264FrameRenderer: @unchecked Sendable {
    private let storageSettings: ScreenshotStorageSettingsStore
    private let decoderQueue = DispatchQueue(label: "SkeinLinkMac.h264", qos: .userInteractive)
    private let output: MirrorFrameOutput
    private var decompressionSession: VTDecompressionSession?
    private var formatDescription: CMVideoFormatDescription?
    private var sequenceParameterSet: Data?
    private var pictureParameterSet: Data?
    private let decodedTimeLock = NSLock()
    private var decodedPts: Int64?
    var lastDecodedPresentationTimeUs: Int64? { decodedTimeLock.withLock { decodedPts } }

    var onDecodedPixelBuffer: ((CVPixelBuffer) -> Void)? {
        get { output.onPixelBuffer }
        set { output.onPixelBuffer = newValue }
    }

    var generation: UInt64 { output.generation }
    var statistics: MirrorFrameOutput.Statistics { output.statistics }

    init(storageSettings: ScreenshotStorageSettingsStore, outputMode: MirrorFrameOutput.Mode = .display) {
        self.storageSettings = storageSettings
        output = MirrorFrameOutput(mode: outputMode)
    }

    deinit {
        if let decompressionSession { VTDecompressionSessionInvalidate(decompressionSession) }
    }

    @MainActor
    func attach(layer: CALayer) { output.attach(layer: layer) }

    @MainActor
    func detach(layer: CALayer) { output.detach(layer: layer) }

    func reset() {
        decoderQueue.sync {
            output.reset()
            if let decompressionSession { VTDecompressionSessionInvalidate(decompressionSession) }
            decompressionSession = nil
            formatDescription = nil
            sequenceParameterSet = nil
            pictureParameterSet = nil
            decodedTimeLock.withLock { decodedPts = nil }
        }
    }

    func consumeAsync(
        _ data: Data,
        presentationTimeUs: Int64,
        flags: Int32,
        expectedGeneration: UInt64
    ) async throws {
        try Task.checkCancellation()
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            decoderQueue.async { [self] in
                do {
                    guard generation == expectedGeneration else { throw CancellationError() }
                    try decode(data, presentationTimeUs: presentationTimeUs, flags: flags)
                    continuation.resume()
                } catch {
                    continuation.resume(throwing: error)
                }
            }
        }
        try Task.checkCancellation()
    }

    private func decode(_ data: Data, presentationTimeUs: Int64, flags _: Int32) throws {
        let nals = Self.nalUnits(in: data)
        guard !nals.isEmpty else { return }
        for nal in nals where !nal.isEmpty {
            switch nal[0] & 0x1F {
            case 7: sequenceParameterSet = nal
            case 8: pictureParameterSet = nal
            default: break
            }
        }
        try configureDecoderIfPossible()
        guard let formatDescription, let decompressionSession else { return }
        let videoNals = nals.filter { !$0.isEmpty && ![7, 8, 9].contains(Int($0[0] & 0x1F)) }
        guard !videoNals.isEmpty else { return }

        var sampleData = Data()
        for nal in videoNals {
            var length = UInt32(nal.count).bigEndian
            withUnsafeBytes(of: &length) { sampleData.append(contentsOf: $0) }
            sampleData.append(nal)
        }
        var blockBuffer: CMBlockBuffer?
        var status = CMBlockBufferCreateWithMemoryBlock(
            allocator: kCFAllocatorDefault,
            memoryBlock: nil,
            blockLength: sampleData.count,
            blockAllocator: nil,
            customBlockSource: nil,
            offsetToData: 0,
            dataLength: sampleData.count,
            flags: 0,
            blockBufferOut: &blockBuffer
        )
        guard status == kCMBlockBufferNoErr, let blockBuffer else {
            throw MirrorDecodeError.blockBuffer(status)
        }
        status = sampleData.withUnsafeBytes { bytes in
            CMBlockBufferReplaceDataBytes(
                with: bytes.baseAddress!,
                blockBuffer: blockBuffer,
                offsetIntoDestination: 0,
                dataLength: sampleData.count
            )
        }
        guard status == kCMBlockBufferNoErr else { throw MirrorDecodeError.blockBuffer(status) }

        var timing = CMSampleTimingInfo(
            duration: .invalid,
            presentationTimeStamp: CMTime(value: presentationTimeUs, timescale: 1_000_000),
            decodeTimeStamp: .invalid
        )
        var sampleSize = sampleData.count
        var sampleBuffer: CMSampleBuffer?
        status = CMSampleBufferCreateReady(
            allocator: kCFAllocatorDefault,
            dataBuffer: blockBuffer,
            formatDescription: formatDescription,
            sampleCount: 1,
            sampleTimingEntryCount: 1,
            sampleTimingArray: &timing,
            sampleSizeEntryCount: 1,
            sampleSizeArray: &sampleSize,
            sampleBufferOut: &sampleBuffer
        )
        guard status == noErr, let sampleBuffer else { throw MirrorDecodeError.sampleBuffer(status) }
        var outputFlags = VTDecodeInfoFlags()
        let frameGeneration = generation
        status = VTDecompressionSessionDecodeFrame(
            decompressionSession,
            sampleBuffer: sampleBuffer,
            flags: [],
            infoFlagsOut: &outputFlags,
            outputHandler: { [weak self] status, _, imageBuffer, _, _ in
                guard status == noErr, let imageBuffer else { return }
                self?.decodedTimeLock.withLock { self?.decodedPts = presentationTimeUs }
                self?.output.receive(imageBuffer, generation: frameGeneration)
            }
        )
        guard status == noErr else { throw MirrorDecodeError.decode(status) }
    }

    @MainActor
    func saveSnapshot() throws -> URL {
        guard let latestImage = output.snapshot() else { throw MirrorDecodeError.noFrame }
        let folder = try storageSettings.destinationDirectory()
        let formatter = DateFormatter()
        formatter.dateFormat = "yyyy-MM-dd HH.mm.ss"
        let url = folder.appendingPathComponent("Skein Link \(formatter.string(from: Date())).png")
        let representation = NSBitmapImageRep(cgImage: latestImage)
        guard let png = representation.representation(using: .png, properties: [:]) else {
            throw MirrorDecodeError.snapshotEncoding
        }
        try png.write(to: url, options: .atomic)
        return url
    }

    private func configureDecoderIfPossible() throws {
        guard decompressionSession == nil, let sps = sequenceParameterSet, let pps = pictureParameterSet else {
            return
        }
        var description: CMFormatDescription?
        let formatStatus = sps.withUnsafeBytes { spsBytes in
            pps.withUnsafeBytes { ppsBytes in
                let pointers = [
                    spsBytes.bindMemory(to: UInt8.self).baseAddress!,
                    ppsBytes.bindMemory(to: UInt8.self).baseAddress!,
                ]
                let sizes = [sps.count, pps.count]
                return pointers.withUnsafeBufferPointer { pointerBuffer in
                    sizes.withUnsafeBufferPointer { sizeBuffer in
                        CMVideoFormatDescriptionCreateFromH264ParameterSets(
                            allocator: kCFAllocatorDefault,
                            parameterSetCount: 2,
                            parameterSetPointers: pointerBuffer.baseAddress!,
                            parameterSetSizes: sizeBuffer.baseAddress!,
                            nalUnitHeaderLength: 4,
                            formatDescriptionOut: &description
                        )
                    }
                }
            }
        }
        guard formatStatus == noErr, let description else {
            throw MirrorDecodeError.formatDescription(formatStatus)
        }
        formatDescription = description

        let attributes: [CFString: Any] = [
            kCVPixelBufferPixelFormatTypeKey: kCVPixelFormatType_32BGRA,
            kCVPixelBufferIOSurfacePropertiesKey: [:] as CFDictionary,
        ]
        var session: VTDecompressionSession?
        let sessionStatus = VTDecompressionSessionCreate(
            allocator: kCFAllocatorDefault,
            formatDescription: description,
            decoderSpecification: nil,
            imageBufferAttributes: attributes as CFDictionary,
            outputCallback: nil,
            decompressionSessionOut: &session
        )
        guard sessionStatus == noErr, let session else {
            throw MirrorDecodeError.session(sessionStatus)
        }
        decompressionSession = session
    }

    static func nalUnits(in data: Data) -> [Data] {
        let bytes = [UInt8](data)
        var starts: [(offset: Int, prefix: Int)] = []
        var index = 0
        while index + 3 <= bytes.count {
            if index + 4 <= bytes.count,
               bytes[index] == 0, bytes[index + 1] == 0, bytes[index + 2] == 0, bytes[index + 3] == 1 {
                starts.append((index, 4))
                index += 4
            } else if bytes[index] == 0, bytes[index + 1] == 0, bytes[index + 2] == 1 {
                starts.append((index, 3))
                index += 3
            } else {
                index += 1
            }
        }
        if !starts.isEmpty {
            return starts.enumerated().compactMap { item in
                let start = item.element.offset + item.element.prefix
                let end = item.offset + 1 < starts.count ? starts[item.offset + 1].offset : bytes.count
                return start < end ? Data(bytes[start ..< end]) : nil
            }
        }
        if let configurationNALs = avcConfigurationNALUnits(in: bytes) {
            return configurationNALs
        }
        var avccNals: [Data] = []
        index = 0
        while index + 4 <= bytes.count {
            let length = bytes[index ..< index + 4].reduce(0) { ($0 << 8) | Int($1) }
            index += 4
            guard length > 0, index + length <= bytes.count else { return [data] }
            avccNals.append(Data(bytes[index ..< index + length]))
            index += length
        }
        return avccNals.isEmpty ? [data] : avccNals
    }

    private static func avcConfigurationNALUnits(in bytes: [UInt8]) -> [Data]? {
        guard bytes.count >= 7, bytes[0] == 1 else { return nil }
        var index = 6
        var nals: [Data] = []

        func readNAL() -> Data? {
            guard index + 2 <= bytes.count else { return nil }
            let length = Int(bytes[index]) << 8 | Int(bytes[index + 1])
            index += 2
            guard length > 0, index + length <= bytes.count else { return nil }
            defer { index += length }
            return Data(bytes[index ..< index + length])
        }

        let sequenceParameterSetCount = Int(bytes[5] & 0x1F)
        for _ in 0 ..< sequenceParameterSetCount {
            guard let nal = readNAL() else { return nil }
            nals.append(nal)
        }
        guard index < bytes.count else { return nil }
        let pictureParameterSetCount = Int(bytes[index])
        index += 1
        for _ in 0 ..< pictureParameterSetCount {
            guard let nal = readNAL() else { return nil }
            nals.append(nal)
        }
        return nals.isEmpty ? nil : nals
    }
}

private enum MirrorDecodeError: Error, LocalizedError {
    case formatDescription(OSStatus)
    case session(OSStatus)
    case blockBuffer(OSStatus)
    case sampleBuffer(OSStatus)
    case decode(OSStatus)
    case noFrame
    case snapshotEncoding

    var errorDescription: String? {
        switch self {
        case let .formatDescription(status): "Could not read H.264 parameters (\(status))"
        case let .session(status): "Could not create the H.264 decoder (\(status))"
        case let .blockBuffer(status): "Could not allocate a video frame (\(status))"
        case let .sampleBuffer(status): "Could not create a video sample (\(status))"
        case let .decode(status): "H.264 decoding failed (\(status))"
        case .noFrame: "No decoded frame is available yet"
        case .snapshotEncoding: "Could not encode the screenshot"
        }
    }
}
