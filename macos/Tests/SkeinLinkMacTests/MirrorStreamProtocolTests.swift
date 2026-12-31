import Combine
import XCTest
@testable import SkeinLinkMac

final class MirrorStreamProtocolTests: XCTestCase {
    func testCloudEncodingProfileTradesResolutionForBoundedLatency() {
        XCTAssertEqual(
            MacMirrorEncodingProfile.cloud,
            MacMirrorEncodingProfile(maximumLongEdge: 1_280, frameRate: 20, bitRate: 700_000)
        )
        XCTAssertEqual(
            MacMirrorEncodingProfile.local,
            MacMirrorEncodingProfile(maximumLongEdge: 1_920, frameRate: 30, bitRate: 8_000_000)
        )
    }

    @MainActor
    func testDeferredPublishedStateIsCommittedBeforeFirstWindowReadsIt() async {
        let session = ScreenMirrorSession()
        let delivered = expectation(description: "streaming state delivered")
        var observedState: ScreenMirrorSessionState?
        let cancellable = session.$state
            .dropFirst()
            .receive(on: DispatchQueue.main)
            .sink { _ in
                observedState = session.state
                delivered.fulfill()
            }

        session.begin(header: MirrorStreamHeader(width: 590, height: 1_280, rotationDegrees: 0))
        await fulfillment(of: [delivered], timeout: 1)

        XCTAssertEqual(observedState, .streaming)
        withExtendedLifetime(cancellable) {}
    }

    func testHeaderDecodesAndroidBigEndianLayout() throws {
        var bytes = Data()
        [mirrorStreamMagic, mirrorStreamVersion, 720, 1_280, 90].forEach { value in
            var bigEndian = value.bigEndian
            withUnsafeBytes(of: &bigEndian) { bytes.append(contentsOf: $0) }
        }

        XCTAssertEqual(
            try MirrorStreamHeader.decode(bytes),
            MirrorStreamHeader(width: 720, height: 1_280, rotationDegrees: 90)
        )
    }

    func testViewerHelloSelectsReverseDirection() throws {
        let bytes = [mirrorViewerMagic, mirrorStreamVersion, 0, 0, 0].bigEndianData()

        XCTAssertEqual(try MirrorConnectionHello.decode(bytes), .androidViewer)
    }

    func testEncodedMacHeaderUsesExistingPublisherLayout() throws {
        let header = MirrorStreamHeader(width: 1_920, height: 1_080, rotationDegrees: 0)

        XCTAssertEqual(try MirrorStreamHeader.decode(header.encode()), header)
    }

    func testRejectsOversizedAccessUnit() {
        var bytes = Data()
        var length = UInt32(maximumMirrorAccessUnitSize + 1).bigEndian
        var presentation = UInt64(42).bigEndian
        var flags = UInt32(1).bigEndian
        withUnsafeBytes(of: &length) { bytes.append(contentsOf: $0) }
        withUnsafeBytes(of: &presentation) { bytes.append(contentsOf: $0) }
        withUnsafeBytes(of: &flags) { bytes.append(contentsOf: $0) }

        XCTAssertThrowsError(try MirrorAccessUnitHeader.decode(bytes))
    }

    func testSplitsThreeAndFourByteAnnexBStartCodes() {
        let data = Data([0, 0, 0, 1, 0x67, 1, 2, 0, 0, 1, 0x68, 3])

        XCTAssertEqual(H264FrameRenderer.nalUnits(in: data), [Data([0x67, 1, 2]), Data([0x68, 3])])
    }

    func testExtractsParameterSetsFromAVCConfigurationRecord() {
        let data = Data([
            1, 0x64, 0, 0x1F, 0xFF, 0xE1,
            0, 4, 0x67, 1, 2, 3,
            1, 0, 3, 0x68, 4, 5,
        ])

        XCTAssertEqual(
            H264FrameRenderer.nalUnits(in: data),
            [Data([0x67, 1, 2, 3]), Data([0x68, 4, 5])]
        )
    }

    func testRemoteCoordinatesFollowDisplayRotation() throws {
        let size = CGSize(width: 200, height: 100)
        let displayedTopLeft = CGPoint(x: 0, y: 100)

        XCTAssertEqual(
            try XCTUnwrap(
                MirrorCoordinateMapper.sourceCoordinates(
                    for: displayedTopLeft,
                    in: size,
                    sourceSize: size,
                    rotationDegrees: 0
                )
            ).x,
            0
        )
        let clockwise = try XCTUnwrap(
            MirrorCoordinateMapper.sourceCoordinates(
                for: CGPoint(x: 0, y: 200),
                in: CGSize(width: 100, height: 200),
                sourceSize: size,
                rotationDegrees: 90
            )
        )
        XCTAssertEqual(clockwise.x, 0)
        XCTAssertEqual(clockwise.y, 10_000)

        let center = try XCTUnwrap(
            MirrorCoordinateMapper.sourceCoordinates(
                for: CGPoint(x: 100, y: 50),
                in: size,
                sourceSize: size,
                rotationDegrees: 270
            )
        )
        XCTAssertEqual(center.x, 5_000)
        XCTAssertEqual(center.y, 5_000)

        let aspectFillTop = try XCTUnwrap(
            MirrorCoordinateMapper.sourceCoordinates(
                for: CGPoint(x: 90, y: 300),
                in: CGSize(width: 180, height: 300),
                sourceSize: CGSize(width: 90, height: 160),
                rotationDegrees: 0
            )
        )
        XCTAssertEqual(aspectFillTop.x, 5_000)
        XCTAssertEqual(aspectFillTop.y, 313)
    }
}
