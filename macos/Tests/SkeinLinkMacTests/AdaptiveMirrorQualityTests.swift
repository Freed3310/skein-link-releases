import XCTest
@testable import SkeinLinkMac

final class AdaptiveMirrorQualityTests: XCTestCase {
    func testFastReportsCannotManufactureAStableConnection() {
        let quality = controller()
        for i in 0..<20 { report(quality, pts: Int64(i), now: Int64(i * 200)) }
        XCTAssertEqual(quality.bitRate(now: 3_900), 700_000)
    }

    func testStableHighRoundTripTimePermitsRecovery() {
        let quality = controller()
        for i in 0..<12 { report(quality, pts: Int64(i), now: Int64(i * 1_500), age: 2_300) }
        XCTAssertGreaterThan(quality.bitRate(now: 18_800), 700_000)
    }

    func testLossLowersQualityQuicklyWithCooldown() {
        let quality = controller()
        report(quality, pts: 1, now: 0, loss: 2)
        XCTAssertEqual(quality.bitRate(now: 100), 450_000)
        report(quality, pts: 2, now: 1_000, loss: 10)
        XCTAssertEqual(quality.bitRate(now: 1_100), 450_000)
        report(quality, pts: 3, now: 2_500, loss: 10)
        XCTAssertEqual(quality.bitRate(now: 2_600), 250_000)
    }

    func testLatencyLowersQualityWithoutFrameLossOrPeerClock() {
        let quality = controller()
        report(quality, pts: 1, now: 100)
        for i in 0..<8 { report(quality, pts: Int64(i + 2), now: Int64(1_000 + i * 1_000), age: 1_700) }
        XCTAssertLessThan(quality.bitRate(now: 9_700), 700_000)
    }

    func testEightHealthyReportsPermitGrowthAndMaximumIsBounded() {
        let quality = controller()
        for i in 0..<7 { report(quality, pts: Int64(i), now: Int64(i * 1_000)) }
        XCTAssertEqual(quality.bitRate(now: 6_100), 700_000)
        report(quality, pts: 7, now: 7_000)
        XCTAssertEqual(quality.bitRate(now: 7_100), 1_200_000)
        for i in 8...80 { report(quality, pts: Int64(i), now: Int64(i * 1_000)) }
        XCTAssertEqual(quality.bitRate(now: 80_100), 2_500_000)
    }

    func testMissingFeedbackNeverIncreasesQualityAndEventuallyReachesFloor() {
        let quality = controller()
        quality.recordSent(1, now: 0)
        XCTAssertEqual(quality.bitRate(now: 3_000), 700_000)
        XCTAssertEqual(quality.bitRate(now: 3_001), 450_000)
        XCTAssertEqual(quality.bitRate(now: 6_001), 250_000)
        XCTAssertEqual(quality.bitRate(now: 60_000), 250_000)
    }

    func testInvalidUnknownDuplicateAndOppositeDirectionFeedbackIsIgnored() {
        let quality = controller()
        quality.recordSent(42, now: 0)
        let invalid = [
            MirrorFeedback(direction: "mac_to_android", presentationTimeUs: 42, receivedFrames: 20, droppedFrames: 0, intervalMillis: 1_000),
            MirrorFeedback(direction: "android_to_mac", presentationTimeUs: 40, receivedFrames: 20, droppedFrames: 0, intervalMillis: 1_000),
            MirrorFeedback(direction: "android_to_mac", presentationTimeUs: 42, receivedFrames: 0, droppedFrames: 0, intervalMillis: 1_000),
            MirrorFeedback(direction: "android_to_mac", presentationTimeUs: 42, receivedFrames: 20, droppedFrames: 21, intervalMillis: 1_000),
            MirrorFeedback(direction: "android_to_mac", presentationTimeUs: 42, receivedFrames: 20, droppedFrames: 0, intervalMillis: 0),
        ]
        for feedback in invalid { XCTAssertFalse(quality.accept(feedback, now: 100)) }
        let valid = MirrorFeedback(direction: "android_to_mac", presentationTimeUs: 42,
                                   receivedFrames: 20, droppedFrames: 0, intervalMillis: 1_000)
        XCTAssertTrue(quality.accept(valid, now: 100))
        XCTAssertFalse(quality.accept(valid, now: 200))
    }

    func testBoundedHistoryAndOldStreamCannotAffectNewSession() {
        let quality = controller()
        for i in 0..<181 { quality.recordSent(Int64(i), now: Int64(i)) }
        let old = MirrorFeedback(direction: "android_to_mac", presentationTimeUs: 0,
                                 receivedFrames: 20, droppedFrames: 0, intervalMillis: 1_000)
        XCTAssertFalse(quality.accept(old, now: 200))
        let current = MirrorFeedback(direction: "android_to_mac", presentationTimeUs: 180,
                                     receivedFrames: 20, droppedFrames: 0, intervalMillis: 1_000)
        XCTAssertTrue(quality.accept(current, now: 200))
        XCTAssertFalse(controller().accept(current, now: 200))
    }

    func testLocalBackpressureLowersBitrate() {
        let quality = controller()
        quality.congested(now: 0)
        XCTAssertEqual(quality.bitRate(now: 0), 450_000)
    }

    private func controller() -> AdaptiveMirrorQuality {
        AdaptiveMirrorQuality(direction: "android_to_mac", initialBitRate: 700_000, maximumBitRate: 2_500_000)
    }

    private func report(_ quality: AdaptiveMirrorQuality, pts: Int64, now: Int64, loss: Int = 0, age: Int64 = 100) {
        quality.recordSent(pts, now: now)
        XCTAssertTrue(quality.accept(MirrorFeedback(direction: "android_to_mac", presentationTimeUs: pts,
                                                  receivedFrames: 20, droppedFrames: loss, intervalMillis: 1_000), now: now + age))
    }
}
