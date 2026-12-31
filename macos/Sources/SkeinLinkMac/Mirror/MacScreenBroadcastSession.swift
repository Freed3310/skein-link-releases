import AppKit
import CoreImage
import CoreMedia
import Foundation
import OSLog
import ScreenCaptureKit
import VideoToolbox

enum MacScreenBroadcastState: Equatable {
    case idle
    case selecting
    case streaming
    case failed(String)
}

struct MacMirrorEncodingProfile: Equatable {
    let maximumLongEdge: Int
    let frameRate: Int
    let bitRate: Int

    static let local = MacMirrorEncodingProfile(maximumLongEdge: 1_920, frameRate: 30, bitRate: 8_000_000)
    static let cloud = MacMirrorEncodingProfile(maximumLongEdge: 1_280, frameRate: 20, bitRate: 700_000)
}

@MainActor
final class MacScreenBroadcastSession: ObservableObject {
    @Published private(set) var state: MacScreenBroadcastState = .idle
    @Published private(set) var startedAt: Date?
    @Published private(set) var previewImage: CGImage?
    @Published private(set) var width = 0
    @Published private(set) var height = 0

    var onStateChanged: ((MacScreenBroadcastState, Date?) -> Void)?
    var isCloudDataPlane: () -> Bool = { true }

    private let output = MacMirrorStreamOutput()
    private lazy var capture = MacScreenCapture(
        onStarted: { [weak self] width, height in
            Task { @MainActor in self?.didStart(width: width, height: height) }
        },
        onFrame: { [weak self] image in
            Task { @MainActor in self?.previewImage = image }
        },
        onAccessUnit: { [weak self] data, presentationTimeUs, flags in
            self?.output.sendAccessUnit(data, presentationTimeUs: presentationTimeUs, flags: flags)
        },
        onFailure: { [weak self] message in
            Task { @MainActor in self?.fail(message) }
        }
    )

    init() {
        output.onCongestion = { [weak self] in
            Task { @MainActor in self?.capture.congested() }
        }
        output.onNeedsKeyframe = { [weak self] in
            Task { @MainActor in self?.capture.requestKeyframe() }
        }
    }

    func chooseContent() {
        guard state == .idle || isFailure else { return }
        state = .selecting
        onStateChanged?(state, nil)
        capture.presentPicker(profile: isCloudDataPlane() ? .cloud : .local)
    }

    func attachViewer(_ connection: AsyncFramedConnection) {
        output.attach(connection)
    }

    func detachViewer(_ connection: AsyncFramedConnection) {
        output.detach(connection)
    }

    func applyFeedback(_ feedback: MirrorFeedback) { capture.applyFeedback(feedback) }

    func stop() {
        capture.stop()
        output.reset()
        previewImage = nil
        width = 0
        height = 0
        startedAt = nil
        state = .idle
        onStateChanged?(state, nil)
    }

    private func didStart(width: Int, height: Int) {
        self.width = width
        self.height = height
        startedAt = Date()
        state = .streaming
        output.begin(width: width, height: height)
        onStateChanged?(state, startedAt)
    }

    private func fail(_ message: String) {
        capture.stop()
        output.reset()
        startedAt = nil
        state = .failed(message)
        onStateChanged?(state, nil)
    }

    private var isFailure: Bool {
        if case .failed = state { return true }
        return false
    }
}

private final class MacMirrorStreamOutput {
    private static let maximumPendingFrames = 12
    private let queue = DispatchQueue(label: "SkeinLinkMac.macMirrorOutput")
    private weak var connection: AsyncFramedConnection?
    private var pending: [Data] = []
    private var sending = false
    private var streamHeader: Data?
    private var waitingForKeyframe = false
    var onNeedsKeyframe: (() -> Void)?
    var onCongestion: (() -> Void)?

    func attach(_ connection: AsyncFramedConnection) {
        queue.async {
            self.connection?.cancel()
            self.connection = connection
            self.pending.removeAll(keepingCapacity: true)
            self.waitingForKeyframe = self.streamHeader != nil
            if let streamHeader = self.streamHeader {
                self.pending.append(streamHeader)
                self.onNeedsKeyframe?()
            }
            self.sendNext()
        }
    }

    func detach(_ connection: AsyncFramedConnection) {
        queue.async {
            guard self.connection === connection else { return }
            self.connection = nil
            self.pending.removeAll(keepingCapacity: true)
            self.waitingForKeyframe = false
            self.sending = false
        }
    }

    func begin(width: Int, height: Int) {
        let header = MirrorStreamHeader(width: width, height: height, rotationDegrees: 0).encode()
        queue.async {
            self.streamHeader = header
            guard self.connection != nil else { return }
            self.pending.removeAll(keepingCapacity: true)
            self.waitingForKeyframe = true
            self.pending.append(header)
            self.onNeedsKeyframe?()
            self.sendNext()
        }
    }

    func sendAccessUnit(_ data: Data, presentationTimeUs: Int64, flags: Int32) {
        var header = Data()
        var length = UInt32(data.count).bigEndian
        var timestamp = UInt64(bitPattern: presentationTimeUs).bigEndian
        var encodedFlags = UInt32(bitPattern: flags).bigEndian
        withUnsafeBytes(of: &length) { header.append(contentsOf: $0) }
        withUnsafeBytes(of: &timestamp) { header.append(contentsOf: $0) }
        withUnsafeBytes(of: &encodedFlags) { header.append(contentsOf: $0) }
        let packet = header + data
        let isKeyframe = flags & 1 != 0
        queue.async {
            guard self.connection != nil, self.streamHeader != nil else { return }
            if self.waitingForKeyframe {
                guard isKeyframe else { return }
                self.waitingForKeyframe = false
            } else if self.pending.count >= Self.maximumPendingFrames {
                self.onCongestion?()
                self.pending.removeAll(keepingCapacity: true)
                self.waitingForKeyframe = !isKeyframe
                self.onNeedsKeyframe?()
                guard isKeyframe else { return }
            }
            self.pending.append(packet)
            self.sendNext()
        }
    }

    func reset() {
        queue.async {
            self.connection?.cancel()
            self.connection = nil
            self.pending.removeAll()
            self.streamHeader = nil
            self.waitingForKeyframe = false
            self.sending = false
        }
    }

    private func sendNext() {
        guard !sending, let connection, !pending.isEmpty else { return }
        sending = true
        let packet = pending.removeFirst()
        connection.connection.send(content: packet, completion: .contentProcessed { [weak self, weak connection] error in
            guard let self else { return }
            self.queue.async {
                self.sending = false
                guard self.connection === connection else {
                    self.sendNext()
                    return
                }
                if error != nil {
                    self.connection = nil
                    self.pending.removeAll()
                } else {
                    self.sendNext()
                }
            }
        })
    }
}

private final class MacScreenCapture: NSObject, SCStreamOutput, SCStreamDelegate {
    private let outputQueue = DispatchQueue(label: "SkeinLinkMac.macScreenCapture")
    private let outputQueueKey = DispatchSpecificKey<Void>()
    private let previewQueue = DispatchQueue(label: "SkeinLinkMac.macScreenPreview", qos: .userInitiated)
    private let imageContext = CIContext(options: [.cacheIntermediates: false])
    private let onStarted: (Int, Int) -> Void
    private let onFrame: (CGImage) -> Void
    private let onAccessUnit: (Data, Int64, Int32) -> Void
    private let onFailure: (String) -> Void
    private var stream: SCStream?
    private var encoder: VTCompressionSession?
    private var captureWidth = 0
    private var captureHeight = 0
    private var lastPreviewTime = CMTime.invalid
    private var forceNextKeyframe = false
    private var previewPending = false
    private var profile = MacMirrorEncodingProfile.local
    private var quality: AdaptiveMirrorQuality?
    private var appliedBitRate = 0
    private let epochLock = NSLock()
    private var captureEpoch: UInt64 = 0

    init(
        onStarted: @escaping (Int, Int) -> Void,
        onFrame: @escaping (CGImage) -> Void,
        onAccessUnit: @escaping (Data, Int64, Int32) -> Void,
        onFailure: @escaping (String) -> Void
    ) {
        self.onStarted = onStarted
        self.onFrame = onFrame
        self.onAccessUnit = onAccessUnit
        self.onFailure = onFailure
        super.init()
        outputQueue.setSpecific(key: outputQueueKey, value: ())
    }

    deinit {
        if #available(macOS 14.0, *) { SCContentSharingPicker.shared.remove(self) }
    }

    func presentPicker(profile: MacMirrorEncodingProfile) {
        guard #available(macOS 14.0, *) else {
            onFailure(String(localized: "Screen selection requires macOS 14 or later"))
            return
        }
        self.profile = profile
        let picker = SCContentSharingPicker.shared
        var configuration = SCContentSharingPickerConfiguration()
        configuration.allowedPickerModes = [.singleDisplay, .singleWindow]
        configuration.allowsChangingSelectedContent = false
        picker.defaultConfiguration = configuration
        picker.add(self)
        picker.isActive = true
        picker.present()
    }

    func stop() {
        if DispatchQueue.getSpecific(key: outputQueueKey) != nil {
            stopOnOutputQueue()
        } else {
            outputQueue.sync { stopOnOutputQueue() }
        }
    }

    private func stopOnOutputQueue() {
        let currentStream = stream
        stream = nil
        if let currentStream {
            try? currentStream.removeStreamOutput(self, type: .screen)
        }
        currentStream?.stopCapture { _ in }
        let currentEncoder = encoder
        encoder = nil
        if let currentEncoder {
            VTCompressionSessionCompleteFrames(currentEncoder, untilPresentationTimeStamp: .invalid)
            VTCompressionSessionInvalidate(currentEncoder)
        }
        epochLock.withLock { captureEpoch &+= 1 }
        captureWidth = 0
        captureHeight = 0
        quality = nil
        lastPreviewTime = .invalid
        forceNextKeyframe = false
        previewPending = false
    }

    func applyFeedback(_ feedback: MirrorFeedback) {
        outputQueue.async { self.quality?.accept(feedback, now: AdaptiveMirrorQuality.nowMillis) }
    }

    func congested() {
        outputQueue.async { self.quality?.congested(now: AdaptiveMirrorQuality.nowMillis) }
    }

    func requestKeyframe() {
        outputQueue.async { self.forceNextKeyframe = true }
    }

    @available(macOS 14.0, *)
    func contentSharingPicker(
        _ picker: SCContentSharingPicker,
        didUpdateWith filter: SCContentFilter,
        for stream: SCStream?
    ) {
        picker.isActive = false
        picker.remove(self)
        start(filter: filter)
    }

    @available(macOS 14.0, *)
    func contentSharingPicker(_ picker: SCContentSharingPicker, didCancelFor stream: SCStream?) {
        picker.isActive = false
        picker.remove(self)
        onFailure(String(localized: "Screen selection was cancelled"))
    }

    @available(macOS 14.0, *)
    func contentSharingPickerStartDidFailWithError(_ error: Error) {
        SCContentSharingPicker.shared.isActive = false
        SCContentSharingPicker.shared.remove(self)
        onFailure(error.localizedDescription)
    }

    @available(macOS 14.0, *)
    private func start(filter: SCContentFilter) {
        stop()
        let sourceSize = filter.contentRect.size
        let scale = min(1, CGFloat(profile.maximumLongEdge) / max(sourceSize.width, sourceSize.height))
        captureWidth = max(2, Int(sourceSize.width * scale) / 2 * 2)
        captureHeight = max(2, Int(sourceSize.height * scale) / 2 * 2)
        Logger(subsystem: "com.skeinlink.mac", category: "MacScreenCapture").info(
            "Mirror encoding profile: \(self.captureWidth)x\(self.captureHeight), \(self.profile.frameRate) fps, \(self.profile.bitRate) bps"
        )

        let configuration = SCStreamConfiguration()
        configuration.width = captureWidth
        configuration.height = captureHeight
        configuration.minimumFrameInterval = CMTime(value: 1, timescale: CMTimeScale(profile.frameRate))
        configuration.queueDepth = 3
        configuration.pixelFormat = kCVPixelFormatType_32BGRA
        configuration.showsCursor = true

        do {
            quality = AdaptiveMirrorQuality(direction: "mac_to_android", initialBitRate: profile.bitRate,
                                            maximumBitRate: profile == .cloud ? 2_500_000 : 8_000_000)
            try createEncoder(width: captureWidth, height: captureHeight, profile: profile)
            appliedBitRate = profile.bitRate
            let stream = SCStream(filter: filter, configuration: configuration, delegate: self)
            try stream.addStreamOutput(self, type: .screen, sampleHandlerQueue: outputQueue)
            self.stream = stream
            stream.startCapture { [weak self] error in
                guard let self else { return }
                self.outputQueue.async {
                    guard self.stream === stream else { return }
                    if let error {
                        self.onFailure(error.localizedDescription)
                    } else {
                        self.onStarted(self.captureWidth, self.captureHeight)
                    }
                }
            }
        } catch {
            onFailure(error.localizedDescription)
        }
    }

    func stream(_ stream: SCStream, didOutputSampleBuffer sampleBuffer: CMSampleBuffer, of type: SCStreamOutputType) {
        guard
            self.stream === stream,
            type == .screen,
            sampleBuffer.isValid,
            let pixelBuffer = sampleBuffer.imageBuffer,
            let encoder
        else { return }
        applyAdaptiveBitRate(encoder)
        let timestamp = sampleBuffer.presentationTimeStamp
        let frameProperties: CFDictionary?
        if forceNextKeyframe {
            forceNextKeyframe = false
            frameProperties = [kVTEncodeFrameOptionKey_ForceKeyFrame: true] as CFDictionary
        } else {
            frameProperties = nil
        }
        let status = VTCompressionSessionEncodeFrame(
            encoder,
            imageBuffer: pixelBuffer,
            presentationTimeStamp: timestamp,
            duration: .invalid,
            frameProperties: frameProperties,
            sourceFrameRefcon: nil,
            infoFlagsOut: nil
        )
        if status != noErr {
            guard status != kVTInvalidSessionErr || self.stream === stream else { return }
            onFailure("H.264 encoder failed with status \(status)")
            return
        }
        schedulePreviewIfNeeded(pixelBuffer: pixelBuffer, timestamp: timestamp, stream: stream)
    }

    func stream(_ stream: SCStream, didStopWithError error: Error) {
        outputQueue.async {
            guard self.stream === stream else { return }
            self.onFailure(error.localizedDescription)
        }
    }

    private func schedulePreviewIfNeeded(
        pixelBuffer: CVPixelBuffer,
        timestamp: CMTime,
        stream: SCStream
    ) {
        guard
            !previewPending,
            !lastPreviewTime.isValid || timestamp.seconds - lastPreviewTime.seconds >= 1.0 / 15.0
        else { return }
        lastPreviewTime = timestamp
        previewPending = true
        previewQueue.async { [weak self] in
            guard let self else { return }
            let image = CIImage(cvPixelBuffer: pixelBuffer)
            let preview = self.imageContext.createCGImage(image, from: image.extent)
            self.outputQueue.async {
                self.previewPending = false
                guard self.stream === stream, let preview else { return }
                self.onFrame(preview)
            }
        }
    }

    private func applyAdaptiveBitRate(_ encoder: VTCompressionSession) {
        guard let bitRate = quality?.bitRate(now: AdaptiveMirrorQuality.nowMillis), bitRate != appliedBitRate else { return }
        let status = VTSessionSetProperty(encoder, key: kVTCompressionPropertyKey_AverageBitRate, value: bitRate as CFNumber)
        guard status == noErr else { onFailure("Could not adapt H.264 bitrate (\(status))"); return }
        if profile == .cloud {
            let limits = [bitRate / 8 * 5 / 4, 1] as CFArray
            let capStatus = VTSessionSetProperty(encoder, key: kVTCompressionPropertyKey_DataRateLimits, value: limits)
            guard capStatus == noErr else { onFailure("Could not adapt H.264 rate limit (\(capStatus))"); return }
        }
        appliedBitRate = bitRate
        Logger(subsystem: "com.skeinlink.mac", category: "MacScreenCapture").info("Adaptive mirror bitrate: \(bitRate) bps")
    }

    private func createEncoder(width: Int, height: Int, profile: MacMirrorEncodingProfile) throws {
        var session: VTCompressionSession?
        let status = VTCompressionSessionCreate(
            allocator: kCFAllocatorDefault,
            width: Int32(width),
            height: Int32(height),
            codecType: kCMVideoCodecType_H264,
            encoderSpecification: [
                kVTVideoEncoderSpecification_EnableHardwareAcceleratedVideoEncoder: true
            ] as CFDictionary,
            imageBufferAttributes: nil,
            compressedDataAllocator: nil,
            outputCallback: { outputCallbackRefCon, _, status, _, sampleBuffer in
                guard
                    status == noErr,
                    let outputCallbackRefCon,
                    let sampleBuffer
                else { return }
                let owner = Unmanaged<MacScreenCapture>.fromOpaque(outputCallbackRefCon).takeUnretainedValue()
                owner.consumeEncoded(sampleBuffer)
            },
            refcon: Unmanaged.passUnretained(self).toOpaque(),
            compressionSessionOut: &session
        )
        guard status == noErr, let session else {
            throw MacScreenCaptureError.encoder(status)
        }
        encoder = session
        VTSessionSetProperty(session, key: kVTCompressionPropertyKey_RealTime, value: kCFBooleanTrue)
        VTSessionSetProperty(session, key: kVTCompressionPropertyKey_AllowFrameReordering, value: kCFBooleanFalse)
        VTSessionSetProperty(
            session,
            key: kVTCompressionPropertyKey_ExpectedFrameRate,
            value: profile.frameRate as CFNumber
        )
        VTSessionSetProperty(session, key: kVTCompressionPropertyKey_MaxFrameDelayCount, value: 1 as CFNumber)
        VTSessionSetProperty(
            session,
            key: kVTCompressionPropertyKey_ProfileLevel,
            value: kVTProfileLevel_H264_Baseline_AutoLevel
        )
        VTSessionSetProperty(
            session,
            key: kVTCompressionPropertyKey_AverageBitRate,
            value: profile.bitRate as CFNumber
        )
        if profile == .cloud {
            let rateLimit = [profile.bitRate / 8 * 5 / 4, 1] as CFArray
            let rateStatus = VTSessionSetProperty(session, key: kVTCompressionPropertyKey_DataRateLimits, value: rateLimit)
            guard rateStatus == noErr else { throw MacScreenCaptureError.encoder(rateStatus) }
        }
        VTSessionSetProperty(session, key: kVTCompressionPropertyKey_MaxKeyFrameIntervalDuration, value: 1 as CFNumber)
        let prepareStatus = VTCompressionSessionPrepareToEncodeFrames(session)
        guard prepareStatus == noErr else { throw MacScreenCaptureError.encoder(prepareStatus) }
    }

    private func consumeEncoded(_ sampleBuffer: CMSampleBuffer) {
        guard let blockBuffer = sampleBuffer.dataBuffer else { return }
        let keyframe = !sampleBuffer.isDependedOnByOthers
        var annexB = Data()
        if keyframe, let format = sampleBuffer.formatDescription {
            appendParameterSets(from: format, to: &annexB)
        }
        var lengthAtOffset = 0
        let totalLength = blockBuffer.dataLength
        while lengthAtOffset + 4 <= totalLength {
            var nalLength: UInt32 = 0
            let lengthStatus = CMBlockBufferCopyDataBytes(
                blockBuffer,
                atOffset: lengthAtOffset,
                dataLength: 4,
                destination: &nalLength
            )
            guard lengthStatus == noErr else { return }
            nalLength = UInt32(bigEndian: nalLength)
            let payloadLength = Int(nalLength)
            guard payloadLength > 0, lengthAtOffset + 4 + payloadLength <= totalLength else { return }
            annexB.append(contentsOf: [0, 0, 0, 1])
            let start = annexB.count
            annexB.append(Data(count: payloadLength))
            let copyStatus = annexB.withUnsafeMutableBytes { bytes in
                CMBlockBufferCopyDataBytes(
                    blockBuffer,
                    atOffset: lengthAtOffset + 4,
                    dataLength: payloadLength,
                    destination: bytes.baseAddress!.advanced(by: start)
                )
            }
            guard copyStatus == noErr else { return }
            lengthAtOffset += 4 + payloadLength
        }
        guard !annexB.isEmpty else { return }
        let timeUs = Int64((sampleBuffer.presentationTimeStamp.seconds * 1_000_000).rounded())
        let epoch = epochLock.withLock { captureEpoch }
        outputQueue.async { [weak self] in
            guard let self, self.encoder != nil, self.epochLock.withLock({ self.captureEpoch }) == epoch else { return }
            self.quality?.recordSent(timeUs, now: AdaptiveMirrorQuality.nowMillis)
            self.onAccessUnit(annexB, timeUs, keyframe ? 1 : 0)
        }
    }

    private func appendParameterSets(from format: CMFormatDescription, to data: inout Data) {
        var count = 0
        CMVideoFormatDescriptionGetH264ParameterSetAtIndex(
            format,
            parameterSetIndex: 0,
            parameterSetPointerOut: nil,
            parameterSetSizeOut: nil,
            parameterSetCountOut: &count,
            nalUnitHeaderLengthOut: nil
        )
        for index in 0 ..< count {
            var pointer: UnsafePointer<UInt8>?
            var size = 0
            guard CMVideoFormatDescriptionGetH264ParameterSetAtIndex(
                format,
                parameterSetIndex: index,
                parameterSetPointerOut: &pointer,
                parameterSetSizeOut: &size,
                parameterSetCountOut: nil,
                nalUnitHeaderLengthOut: nil
            ) == noErr, let pointer else { continue }
            data.append(contentsOf: [0, 0, 0, 1])
            data.append(pointer, count: size)
        }
    }
}

@available(macOS 14.0, *)
extension MacScreenCapture: SCContentSharingPickerObserver {}

private enum MacScreenCaptureError: LocalizedError {
    case encoder(OSStatus)

    var errorDescription: String? {
        switch self {
        case let .encoder(status): "Could not create H.264 encoder (\(status))"
        }
    }
}

private extension CMSampleBuffer {
    var isDependedOnByOthers: Bool {
        guard
            let attachments = CMSampleBufferGetSampleAttachmentsArray(self, createIfNecessary: false) as? [[CFString: Any]],
            let first = attachments.first
        else { return false }
        return (first[kCMSampleAttachmentKey_NotSync] as? Bool) == true
    }
}
