import Foundation
import XCTest

final class AudioDriverPatchTests: XCTestCase {
    func testSharedAudioReaderResetsAfterApplicationRecreatesRing() throws {
        let sourceRoot = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
        let patchURL = sourceRoot.appendingPathComponent("scripts/SkeinLinkAudioDriver.patch")
        let patch = try String(contentsOf: patchURL, encoding: .utf8)

        XCTAssertTrue(
            patch.contains("gSkeinLinkReadFrame > (double)writeFrame"),
            "The HAL reader must detect write-index rewind when the Mac app recreates the ring"
        )
    }
}
