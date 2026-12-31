import XCTest
@testable import SkeinLinkMac

final class MediaDeviceStreamProtocolTests: XCTestCase {
    func testMicrophoneHeaderAcceptsExpectedPcmFormat() throws {
        let bytes = [microphoneStreamMagic, mediaDeviceStreamVersion, 48_000, 1, 2].bigEndianData()

        XCTAssertEqual(
            try MicrophoneStreamHeader.decode(bytes),
            MicrophoneStreamHeader(sampleRate: 48_000, channels: 1, bytesPerSample: 2)
        )
    }

    func testMicrophoneHeaderRejectsUnsupportedSampleRate() {
        let bytes = [microphoneStreamMagic, mediaDeviceStreamVersion, 44_100, 1, 2].bigEndianData()

        XCTAssertThrowsError(try MicrophoneStreamHeader.decode(bytes))
    }

}
