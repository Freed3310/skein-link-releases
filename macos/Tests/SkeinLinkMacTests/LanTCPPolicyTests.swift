import XCTest
@testable import SkeinLinkMac

final class LanTCPPolicyTests: XCTestCase {
    func testKeepaliveToleratesSleepingAndroidButRemainsBounded() {
        let options = LanTCPPolicy.makeOptions()
        XCTAssertTrue(options.noDelay)
        XCTAssertTrue(options.enableKeepalive)
        XCTAssertEqual(options.keepaliveIdle, 60)
        XCTAssertEqual(options.keepaliveInterval, 10)
        XCTAssertEqual(options.keepaliveCount, 6)
        XCTAssertEqual(options.keepaliveIdle + options.keepaliveInterval * options.keepaliveCount, 120)
    }
}
