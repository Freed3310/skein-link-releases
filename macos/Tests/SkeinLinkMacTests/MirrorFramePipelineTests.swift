import AppKit
import CoreImage
import VideoToolbox
import XCTest
@testable import SkeinLinkMac

final class MirrorFramePipelineTests: XCTestCase {
    @MainActor
    func testPixelBufferOutputNeverConvertsOrSchedulesPresentation() throws {
        let buffer = try Self.makeBuffer()
        var received = 0
        let output = MirrorFrameOutput(
            mode: .pixelBuffers,
            convert: { _ in XCTFail("Camera must not convert images"); return nil },
            scheduleConversion: { _ in XCTFail("Camera must not queue conversion") },
            schedulePresentation: { _ in XCTFail("Camera must not queue UI") }
        )
        output.onPixelBuffer = { received += 1; XCTAssertTrue($0 === buffer) }
        for _ in 0 ..< 100 { output.receive(buffer, generation: output.generation) }
        output.reset()
        XCTAssertEqual(received, 100)
        XCTAssertEqual(output.statistics.converted, 0)
        XCTAssertEqual(output.statistics.presented, 0)
    }

    @MainActor
    func testSlowMainCoalescesBeforeConversionAndPresentsNewestWaitingFrame() throws {
        let first = try Self.makeBuffer()
        let latest = try Self.makeBuffer()
        var conversionJobs: [() -> Void] = []
        var mainJobs: [() -> Void] = []
        var converted: [CVPixelBuffer] = []
        let image = try XCTUnwrap(CIContext().createCGImage(CIImage(color: .red), from: CGRect(x: 0, y: 0, width: 4, height: 4)))
        let output = MirrorFrameOutput(
            mode: .display,
            convert: { converted.append($0); return image },
            scheduleConversion: { conversionJobs.append($0) },
            schedulePresentation: { mainJobs.append($0) }
        )
        let layer = CALayer()
        output.attach(layer: layer)
        output.receive(first, generation: output.generation)
        for _ in 0 ..< 100 { output.receive(latest, generation: output.generation) }
        XCTAssertEqual(conversionJobs.count, 1)
        conversionJobs.removeFirst()()
        XCTAssertTrue(try XCTUnwrap(converted.first) === latest)
        for _ in 0 ..< 100 { output.receive(first, generation: output.generation) }
        output.receive(latest, generation: output.generation)
        XCTAssertTrue(conversionJobs.isEmpty, "Main is stalled: do not keep converting")
        XCTAssertEqual(mainJobs.count, 1)
        mainJobs.removeFirst()()
        XCTAssertEqual(conversionJobs.count, 1)
        conversionJobs.removeFirst()()
        mainJobs.removeFirst()()
        XCTAssertEqual(converted.count, 2)
        XCTAssertTrue(converted[1] === latest)
        XCTAssertNotNil(layer.contents)
        XCTAssertNotNil(output.snapshot())
        XCTAssertEqual(output.statistics.dropped, 200, "Only frames replaced before presentation count as drops")
        XCTAssertEqual(output.statistics.received, 202)
        XCTAssertEqual(output.statistics.converted, 2)
        XCTAssertEqual(output.statistics.presented, 2)
    }

    @MainActor
    func testResetRejectsConvertedAndDecodedOldFramesAndAllowsRestart() throws {
        let buffer = try Self.makeBuffer()
        var conversionJobs: [() -> Void] = []
        var mainJobs: [() -> Void] = []
        let image = try XCTUnwrap(CIContext().createCGImage(CIImage(color: .blue), from: CGRect(x: 0, y: 0, width: 4, height: 4)))
        let output = MirrorFrameOutput(
            mode: .display,
            convert: { _ in image },
            scheduleConversion: { conversionJobs.append($0) },
            schedulePresentation: { mainJobs.append($0) }
        )
        let oldGeneration = output.generation
        output.receive(buffer, generation: oldGeneration)
        conversionJobs.removeFirst()()
        output.reset()
        output.receive(buffer, generation: oldGeneration)
        mainJobs.removeFirst()() // Already converted image from previous stream.
        mainJobs.removeFirst()() // Clear the old image.
        XCTAssertNil(output.snapshot())
        XCTAssertEqual(output.statistics.received, 1)
        XCTAssertEqual(output.statistics.presented, 0)
        output.receive(buffer, generation: output.generation)
        conversionJobs.removeFirst()()
        mainJobs.removeFirst()()
        XCTAssertEqual(output.statistics.presented, 1)
    }

    @MainActor
    func testRealH264CameraDeliversBuffersWithoutImages() async throws {
        let units = try await Task.detached { try Self.encodedVideo(frameCount: 12) }.value
        let renderer = H264FrameRenderer(storageSettings: ScreenshotStorageSettingsStore(), outputMode: .pixelBuffers)
        let delivered = expectation(description: "Decoded camera frames")
        delivered.expectedFulfillmentCount = units.count
        renderer.onDecodedPixelBuffer = { buffer in
            XCTAssertEqual(CVPixelBufferGetWidth(buffer), 320)
            XCTAssertEqual(CVPixelBufferGetHeight(buffer), 180)
            XCTAssertFalse(Thread.isMainThread)
            delivered.fulfill()
        }
        for (index, unit) in units.enumerated() {
            try await renderer.consumeAsync(unit, presentationTimeUs: Int64(index * 33_333), flags: 0, expectedGeneration: renderer.generation)
        }
        await fulfillment(of: [delivered], timeout: 5)
        XCTAssertEqual(renderer.statistics.received, 12)
        XCTAssertEqual(renderer.statistics.converted, 0)
        XCTAssertEqual(renderer.statistics.presented, 0)
        renderer.reset()
    }

    @MainActor
    func testRealH264DisplaySnapshotResetAndNewStream() async throws {
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: folder) }
        let suite = "MirrorFramePipelineTests.\(UUID())"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let settings = ScreenshotStorageSettingsStore(defaults: defaults, defaultDirectoryURL: folder)
        let renderer = H264FrameRenderer(storageSettings: settings)
        let layer = CALayer()
        renderer.attach(layer: layer)
        let units = try await Task.detached { try Self.encodedVideo(frameCount: 4) }.value
        for unit in units {
            try await renderer.consumeAsync(unit, presentationTimeUs: 0, flags: 0, expectedGeneration: renderer.generation)
        }
        for _ in 0 ..< 100 where layer.contents == nil { try await Task.sleep(for: .milliseconds(10)) }
        XCTAssertNotNil(layer.contents)
        let snapshot = try renderer.saveSnapshot()
        let image = try XCTUnwrap(NSImage(contentsOf: snapshot))
        XCTAssertEqual(image.size, NSSize(width: 320, height: 180))
        let oldGeneration = renderer.generation
        renderer.reset()
        await Task.yield()
        do {
            try await renderer.consumeAsync(units[0], presentationTimeUs: 0, flags: 0, expectedGeneration: oldGeneration)
            XCTFail("Late old access unit must be rejected")
        } catch is CancellationError {} catch { XCTFail("Unexpected error: \(error)") }
        for _ in 0 ..< 100 where layer.contents != nil { try await Task.sleep(for: .milliseconds(10)) }
        XCTAssertThrowsError(try renderer.saveSnapshot())
        try await renderer.consumeAsync(units[0], presentationTimeUs: 0, flags: 0, expectedGeneration: renderer.generation)
        for _ in 0 ..< 100 where layer.contents == nil { try await Task.sleep(for: .milliseconds(10)) }
        XCTAssertNotNil(layer.contents)
        renderer.detach(layer: layer)
        renderer.reset()
    }

    @MainActor
    func testSessionEndAndRestartKeepGeometryRotationAndControlConsistent() {
        let session = ScreenMirrorSession()
        session.begin(header: MirrorStreamHeader(width: 720, height: 1280, rotationDegrees: 90))
        session.rotateClockwise()
        session.setRemoteControlEnabled(true)
        XCTAssertEqual(session.sourceRotationDegrees, 90)
        XCTAssertEqual(session.displayRotationDegrees, 90)
        XCTAssertTrue(session.remoteControlEnabled)
        let generation = session.renderer.generation
        session.end()
        XCTAssertEqual(session.state, .waiting)
        XCTAssertNil(session.startedAt)
        XCTAssertFalse(session.remoteControlEnabled)
        XCTAssertGreaterThan(session.renderer.generation, generation)
        session.begin(header: MirrorStreamHeader(width: 1280, height: 720, rotationDegrees: 0))
        XCTAssertEqual(session.width, 1280)
        XCTAssertEqual(session.height, 720)
        XCTAssertEqual(session.displayRotationDegrees, 0)
        XCTAssertEqual(session.sourceRotationDegrees, 0)
        XCTAssertEqual(session.state, .streaming)
        session.end()
    }

    private static func makeBuffer() throws -> CVPixelBuffer {
        var buffer: CVPixelBuffer?
        XCTAssertEqual(CVPixelBufferCreate(kCFAllocatorDefault, 320, 180, kCVPixelFormatType_32BGRA,
                                         [kCVPixelBufferIOSurfacePropertiesKey: [:]] as CFDictionary, &buffer), kCVReturnSuccess)
        return try XCTUnwrap(buffer)
    }

    private static func encodedVideo(frameCount: Int) throws -> [Data] {
        let output = EncodedVideoCollector()
        var session: VTCompressionSession?
        let status = VTCompressionSessionCreate(
            allocator: kCFAllocatorDefault, width: 320, height: 180, codecType: kCMVideoCodecType_H264,
            encoderSpecification: nil, imageBufferAttributes: nil, compressedDataAllocator: nil,
            outputCallback: { reference, _, status, _, sample in
                guard status == noErr, let reference, let sample else { return }
                Unmanaged<EncodedVideoCollector>.fromOpaque(reference).takeUnretainedValue().append(sample)
            }, refcon: Unmanaged.passUnretained(output).toOpaque(), compressionSessionOut: &session
        )
        XCTAssertEqual(status, noErr)
        let encoder = try XCTUnwrap(session)
        defer { VTCompressionSessionInvalidate(encoder) }
        XCTAssertEqual(VTSessionSetProperty(encoder, key: kVTCompressionPropertyKey_RealTime, value: kCFBooleanTrue), noErr)
        XCTAssertEqual(VTSessionSetProperty(encoder, key: kVTCompressionPropertyKey_AllowFrameReordering, value: kCFBooleanFalse), noErr)
        for index in 0 ..< frameCount {
            let buffer = try Self.makeBuffer()
            CVPixelBufferLockBaseAddress(buffer, [])
            memset(CVPixelBufferGetBaseAddress(buffer), Int32(index * 10), CVPixelBufferGetDataSize(buffer))
            CVPixelBufferUnlockBaseAddress(buffer, [])
            XCTAssertEqual(VTCompressionSessionEncodeFrame(encoder, imageBuffer: buffer,
                presentationTimeStamp: CMTime(value: Int64(index), timescale: 30), duration: .invalid,
                frameProperties: nil, sourceFrameRefcon: nil, infoFlagsOut: nil), noErr)
        }
        XCTAssertEqual(VTCompressionSessionCompleteFrames(encoder, untilPresentationTimeStamp: .invalid), noErr)
        XCTAssertEqual(output.units.count, frameCount)
        return output.units
    }
}

private final class EncodedVideoCollector {
    private let lock = NSLock()
    private var frames: [Data] = []
    var units: [Data] { lock.withLock { frames } }

    func append(_ sample: CMSampleBuffer) {
        guard let format = CMSampleBufferGetFormatDescription(sample), let block = CMSampleBufferGetDataBuffer(sample) else { return }
        var data = Data()
        for index in 0 ..< 2 {
            var pointer: UnsafePointer<UInt8>?
            var size = 0
            guard CMVideoFormatDescriptionGetH264ParameterSetAtIndex(format, parameterSetIndex: index,
                parameterSetPointerOut: &pointer, parameterSetSizeOut: &size,
                parameterSetCountOut: nil, nalUnitHeaderLengthOut: nil) == noErr, let pointer else { return }
            data.append(contentsOf: [0, 0, 0, 1])
            data.append(pointer, count: size)
        }
        let length = CMBlockBufferGetDataLength(block)
        var avcc = Data(count: length)
        let status = avcc.withUnsafeMutableBytes { CMBlockBufferCopyDataBytes(block, atOffset: 0, dataLength: length, destination: $0.baseAddress!) }
        guard status == noErr else { return }
        var offset = 0
        while offset + 4 <= avcc.count {
            let count = avcc[offset ..< offset + 4].reduce(0) { ($0 << 8) | Int($1) }
            offset += 4
            guard count > 0, offset + count <= avcc.count else { return }
            data.append(contentsOf: [0, 0, 0, 1])
            data.append(avcc[offset ..< offset + count])
            offset += count
        }
        guard offset == avcc.count else { return }
        lock.withLock { frames.append(data) }
    }
}
