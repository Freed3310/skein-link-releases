import AppKit
import XCTest
@testable import SkeinLinkMac

final class FocusModeTests: XCTestCase {
    @MainActor
    private final class TestClock {
        var now = Date(timeIntervalSince1970: 10_000)
    }

    @MainActor
    private func withStore(_ body: (FocusModeStore, UserDefaults, TestClock, (TimeInterval) -> Void) -> Void) {
        let name = "skeinlink-focus-test-" + UUID().uuidString
        let defaults = UserDefaults(suiteName: name)!
        defer { defaults.removePersistentDomain(forName: name) }
        let clock = TestClock()
        let store = FocusModeStore(defaults: defaults, clock: { clock.now }, runsTimer: false)
        body(store, defaults, clock, { clock.now = clock.now.addingTimeInterval($0) })
    }

    @MainActor
    func testDefaultPauseIsThirtyMinutesAndExpiresWithoutChangingSettings() {
        withStore { store, defaults, _, advance in
            defaults.set(false, forKey: "clipboardSyncEnabled")
            defaults.set(true, forKey: "notificationsEnabled")
            store.start()
            XCTAssertTrue(store.isActive)
            XCTAssertEqual(store.remainingText, "30:00")
            XCTAssertFalse(store.allowsClipboardSnapshot)
            XCTAssertFalse(store.acceptsRemoteEvent(timestamp: 10_001_000))
            advance(1_800)
            store.refresh()
            XCTAssertFalse(store.isActive)
            XCTAssertEqual(store.lastEndedAt, 11_800_000)
            XCTAssertFalse(defaults.bool(forKey: "clipboardSyncEnabled"))
            XCTAssertTrue(defaults.bool(forKey: "notificationsEnabled"))
        }
    }

    @MainActor
    func testManualPauseSurvivesRestartAndPassageOfTime() {
        withStore { store, defaults, clock, advance in
            store.start(.untilTurnedOff)
            advance(86_400)
            let restored = FocusModeStore(defaults: defaults, clock: { clock.now }, runsTimer: false)
            XCTAssertTrue(restored.isActive)
            XCTAssertNil(restored.expiresAt)
            XCTAssertFalse(restored.acceptsRemoteEvent(timestamp: 96_401_000))
            restored.stop()
            XCTAssertFalse(restored.isActive)
        }
    }

    @MainActor
    func testRestartAfterTimedPauseUsesDeadlineRatherThanRestartTime() {
        withStore { store, defaults, clock, advance in
            store.start(.fifteenMinutes)
            advance(1_000)
            let restored = FocusModeStore(defaults: defaults, clock: { clock.now }, runsTimer: false)
            XCTAssertFalse(restored.isActive)
            XCTAssertEqual(restored.lastEndedAt, 10_900_000)
            XCTAssertFalse(restored.acceptsRemoteEvent(timestamp: 10_899_999))
            XCTAssertTrue(restored.acceptsRemoteEvent(timestamp: 10_900_001))
        }
    }

    @MainActor
    func testPausedClipboardNeverBecomesReconnectSnapshotUntilFreshCopy() {
        withStore { store, defaults, clock, _ in
            let queuedBeforePause = store.generation
            store.start()
            store.stop()
            XCTAssertFalse(store.acceptsLocalChange(generation: queuedBeforePause))
            XCTAssertFalse(store.allowsClipboardSnapshot)
            let restored = FocusModeStore(defaults: defaults, clock: { clock.now }, runsTimer: false)
            XCTAssertFalse(restored.allowsClipboardSnapshot)
            XCTAssertTrue(restored.acceptsLocalChange(generation: restored.generation))
            XCTAssertTrue(restored.allowsClipboardSnapshot)
        }
    }

    @MainActor
    func testDelayedEventsAndCodesStayDroppedAfterManualStop() {
        withStore { store, _, _, advance in
            store.start()
            advance(10)
            store.stop()
            XCTAssertFalse(store.acceptsRemoteEvent(timestamp: 10_005_000))
            XCTAssertFalse(store.acceptsRemoteEvent(timestamp: 10_010_000))
            XCTAssertTrue(store.acceptsRemoteEvent(timestamp: 10_010_001))
            XCTAssertTrue(store.acceptsRemoteEvent(timestamp: 0)) // Legacy live notification.
        }
    }

    @MainActor
    func testUserSettingsChangedDuringPauseAreNotRestoredToOldValues() {
        withStore { store, defaults, _, _ in
            defaults.set(true, forKey: "clipboardSyncEnabled")
            store.start()
            defaults.set(false, forKey: "clipboardSyncEnabled")
            store.stop()
            XCTAssertFalse(defaults.bool(forKey: "clipboardSyncEnabled"))
        }
    }

    @MainActor
    func testChangingDurationReplacesExistingDeadline() {
        withStore { store, _, clock, advance in
            store.start(.fifteenMinutes)
            advance(100)
            store.start(.oneHour)
            XCTAssertEqual(store.expiresAt, clock.now.addingTimeInterval(3_600))
            store.start(.untilTurnedOff)
            XCTAssertNil(store.expiresAt)
            XCTAssertTrue(store.isActive)
        }
    }

    func testAuthorizationCallbackCannotDeliverAfterPauseEvenOnceResumed() {
        let gate = NotificationDeliveryGate()
        let oldCallback = gate.token()!
        gate.setFocus(active: true, expiresAt: nil)
        XCTAssertNil(gate.token())
        gate.setFocus(active: false, expiresAt: nil)
        var delivered = false
        gate.performIfAllowed(oldCallback) { delivered = true }
        XCTAssertFalse(delivered)
        XCTAssertTrue(gate.allows(gate.token()!))
    }

    func testDeliveryDeadlineHandlesSleepWithoutWaitingForUITimer() {
        let gate = NotificationDeliveryGate()
        let deadline = Date(timeIntervalSince1970: 10_000)
        gate.setFocus(active: true, expiresAt: deadline)
        XCTAssertNil(gate.token(now: deadline.addingTimeInterval(-1)))
        XCTAssertNotNil(gate.token(now: deadline))
    }

    @MainActor
    func testExplicitCopiesDuringPauseDoNotEnterSyncCallback() {
        let pasteboard = NSPasteboard(name: .init("skeinlink-focus-test-" + UUID().uuidString))
        defer { pasteboard.releaseGlobally() }
        let watcher = ClipboardWatcher(pasteboard: pasteboard)
        var changes: [ClipboardContent] = []
        watcher.onLocalChange = { changes.append($0) }
        watcher.setFocusPaused(true)
        watcher.copyToClipboard(.text("copied while paused"))
        XCTAssertEqual(pasteboard.string(forType: .string), "copied while paused")
        XCTAssertTrue(changes.isEmpty)
        watcher.setFocusPaused(false)
        watcher.copyToClipboard(.text("fresh copy"))
        XCTAssertEqual(changes, [.text("fresh copy")])
    }
}
