import XCTest
@testable import SkeinLinkMac

@MainActor
final class MacRemoteControlDispatcherTests: XCTestCase {
    func testRejectsAndroidDirectedRemoteControlAction() {
        let result = MacRemoteControlDispatcher().dispatch(
            action: "tap",
            modifierMask: 0,
            deltaX: 0,
            deltaY: 0,
            text: ""
        )

        XCTAssertEqual(
            result,
            MacRemoteControlResult(accepted: false, error: "unsupported_direction")
        )
    }

    func testRoutesSystemMediaAndBrightnessActionsToExpectedKeys() {
        var posted: [Int32] = []
        let dispatcher = MacRemoteControlDispatcher(
            postSystemKey: {
                posted.append($0)
                return true
            },
            accessibilityTrusted: { _ in true }
        )

        let actions = [
            "mac_brightness_down",
            "mac_brightness_up",
            "mac_volume_down",
            "mac_volume_up",
            "mac_media_previous",
            "mac_media_play_pause",
            "mac_media_next",
        ]
        for action in actions {
            XCTAssertEqual(
                dispatcher.dispatch(action: action, modifierMask: 0, deltaX: 0, deltaY: 0, text: ""),
                .accepted
            )
        }

        XCTAssertEqual(posted, [3, 2, 1, 0, 18, 16, 17])
    }

    func testSystemKeyFailureIsReturnedToAndroid() {
        let dispatcher = MacRemoteControlDispatcher(
            postSystemKey: { _ in false },
            accessibilityTrusted: { _ in true }
        )

        XCTAssertEqual(
            dispatcher.dispatch(
                action: "mac_volume_up",
                modifierMask: 0,
                deltaX: 0,
                deltaY: 0,
                text: ""
            ),
            .systemEventFailure
        )
    }

    func testLockAndUnlockUseSecurityManagerRoute() {
        XCTAssertEqual(MacRemoteCommandTarget(action: "mac_lock"), .lock)
        XCTAssertEqual(MacRemoteCommandTarget(action: "mac_unlock"), .unlock)
        XCTAssertEqual(MacRemoteCommandTarget(action: "mac_pointer_move"), .input)
    }

    func testReplayGuardReturnsOriginalResultWithoutSecondDispatch() {
        var guardState = MacRemoteCommandReplayGuard(ttl: 60, limit: 4)
        let now = Date(timeIntervalSince1970: 100)
        let result = MacRemoteControlResult.accepted

        XCTAssertNil(guardState.cachedResult(for: "request-1", now: now))
        guardState.record(result, for: "request-1", now: now)
        XCTAssertEqual(
            guardState.cachedResult(for: "request-1", now: now.addingTimeInterval(30)),
            result
        )
        XCTAssertNil(
            guardState.cachedResult(for: "request-1", now: now.addingTimeInterval(61))
        )
    }
}
