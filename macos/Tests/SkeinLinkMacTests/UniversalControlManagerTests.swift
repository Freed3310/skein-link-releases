import XCTest
@testable import SkeinLinkMac

final class UniversalControlManagerTests: XCTestCase {
    func testEdgeGateRequiresOutwardMovementPastThreshold() {
        var gate = UniversalControlEdgeGate(threshold: 24, edgeTolerance: 2)
        let frame = CGRect(x: 0, y: 0, width: 1_000, height: 700)

        XCTAssertFalse(
            gate.observe(pointerX: 1_000, frame: frame, deltaX: 12, side: .right, isExternalEdge: true)
        )
        XCTAssertTrue(
            gate.observe(pointerX: 1_000, frame: frame, deltaX: 12, side: .right, isExternalEdge: true)
        )
    }

    func testEdgeGateResetsAtInternalDisplaySeam() {
        var gate = UniversalControlEdgeGate(threshold: 24, edgeTolerance: 2)
        let frame = CGRect(x: 0, y: 0, width: 1_000, height: 700)

        XCTAssertFalse(
            gate.observe(pointerX: 1_000, frame: frame, deltaX: 20, side: .right, isExternalEdge: true)
        )
        XCTAssertFalse(
            gate.observe(pointerX: 1_000, frame: frame, deltaX: 20, side: .right, isExternalEdge: false)
        )
        XCTAssertFalse(
            gate.observe(pointerX: 1_000, frame: frame, deltaX: 20, side: .right, isExternalEdge: true)
        )
    }

    func testRemotePointerStartsAtPhoneFacingEdgeAndClampsMovement() {
        var right = UniversalControlRemotePointer(side: .right, y: 12_000)
        var left = UniversalControlRemotePointer(side: .left, y: -1)

        XCTAssertEqual(right, UniversalControlRemotePointer(side: .right, y: 10_000))
        XCTAssertEqual(left, UniversalControlRemotePointer(side: .left, y: 0))

        right.move(deltaX: -1_000, deltaY: -1_000)
        left.move(deltaX: 1_000, deltaY: 1_000)

        XCTAssertEqual(right, UniversalControlRemotePointer(side: .right, y: 0))
        XCTAssertEqual(left, UniversalControlRemotePointer(side: .left, y: 10_000))
    }

    func testExitShortcutRoundTripsValidatesAndMatchesExactFlags() {
        let def = UniversalControlExitShortcut.defaultShortcut
        XCTAssertEqual(def.displayName, "⌃⌥⌘⎋")
        XCTAssertEqual(UniversalControlExitShortcut.parse(def.storageString), def)
        XCTAssertTrue(def.matches(keyCode: 53, flags: [.maskControl, .maskAlternate, .maskCommand]))
        XCTAssertFalse(def.matches(keyCode: 53, flags: [.maskControl, .maskAlternate, .maskShift, .maskCommand]))

        let custom = UniversalControlExitShortcut(keyCode: 12, control: true, option: false, shift: true, command: false)
        XCTAssertEqual(custom.displayName, "⌃⇧Q")
        XCTAssertNil(custom.validate())
        XCTAssertEqual(UniversalControlExitShortcut.parse(custom.storageString), custom)

        let noMod = UniversalControlExitShortcut(keyCode: 12, control: false, option: false, shift: true, command: false)
        XCTAssertEqual(noMod.validate(), .needsModifier)

        let cmdC = UniversalControlExitShortcut(keyCode: 8, control: false, option: false, shift: false, command: true)
        XCTAssertEqual(cmdC.validate(), .conflictsWithUniversalControl)

        let ctrlSpace = UniversalControlExitShortcut(keyCode: 49, control: true, option: false, shift: false, command: false)
        XCTAssertEqual(ctrlSpace.validate(), .conflictsWithUniversalControl)
    }

    func testReturnGateRespectsGracePeriodButtonsAndBothSides() {
        let t0 = Date(timeIntervalSince1970: 1_000)
        var gate = UniversalControlReturnGate(threshold: 48, maxIdleGap: 0.35, awayFromEdgeDistance: 800, entryGrace: 0.8)
        gate.arm(now: t0)

        XCTAssertFalse(gate.observe(remotePointerX: 0, deltaX: -80, side: .right, anyButtonDown: false, now: t0.addingTimeInterval(0.2)))

        XCTAssertFalse(gate.observe(remotePointerX: 1_200, deltaX: 10, side: .right, anyButtonDown: false, now: t0.addingTimeInterval(0.3)))

        XCTAssertFalse(gate.observe(remotePointerX: 0, deltaX: -80, side: .right, anyButtonDown: true, now: t0.addingTimeInterval(0.4)))

        XCTAssertFalse(gate.observe(remotePointerX: 0, deltaX: -25, side: .right, anyButtonDown: false, now: t0.addingTimeInterval(0.5)))
        XCTAssertTrue(gate.observe(remotePointerX: 0, deltaX: -25, side: .right, anyButtonDown: false, now: t0.addingTimeInterval(0.6)))

        gate.arm(now: t0)
        XCTAssertTrue(gate.observe(remotePointerX: 10_000, deltaX: 50, side: .left, anyButtonDown: false, now: t0.addingTimeInterval(1.0)))
    }

    func testSendQueueCoalescesMovesFlushesBeforeTapAndClearsOnExit() {
        var queue = UniversalControlSendQueue()
        queue.enqueue(Message.remoteControl(requestId: "", action: "uc_move", startX: 100, startY: 200, endX: 0, endY: 0, durationMs: 0, text: ""))
        queue.enqueue(Message.remoteControl(requestId: "", action: "uc_move", startX: 300, startY: 400, endX: 0, endY: 0, durationMs: 0, text: ""))
        queue.enqueue(Message.remoteControl(requestId: "", action: "uc_move", startX: 500, startY: 600, endX: 0, endY: 0, durationMs: 0, text: ""))
        queue.enqueue(Message.remoteControl(requestId: "", action: "uc_tap", startX: 0, startY: 0, endX: 0, endY: 0, durationMs: 0, text: ""))

        if case let .remoteControl(_, action, startX, startY, _, _, _, _) = queue.next() {
            XCTAssertEqual(action, "uc_move")
            XCTAssertEqual(startX, 500)
            XCTAssertEqual(startY, 600)
        } else {
            return XCTFail("Expected coalesced uc_move before uc_tap")
        }

        if case let .remoteControl(_, action, _, _, _, _, _, _) = queue.next() {
            XCTAssertEqual(action, "uc_tap")
        } else {
            return XCTFail("Expected uc_tap after uc_move")
        }
        XCTAssertTrue(queue.isEmpty)

        queue.enqueue(Message.remoteControl(requestId: "", action: "uc_move", startX: 900, startY: 900, endX: 0, endY: 0, durationMs: 0, text: ""))
        queue.enqueue(Message.remoteControl(requestId: "", action: "uc_exit", startX: 0, startY: 0, endX: 0, endY: 0, durationMs: 0, text: ""))
        if case let .remoteControl(_, action, _, _, _, _, _, _) = queue.next() {
            XCTAssertEqual(action, "uc_exit")
        } else {
            return XCTFail("Expected uc_exit to drop pending uc_move")
        }
        XCTAssertTrue(queue.isEmpty)
    }

    func testRemotePointerAccumulatesSubunitDeltasAndClearsRemainderAtBounds() {
        var pointer = UniversalControlRemotePointer(side: .right, y: 100)
        pointer.move(deltaX: 0.25, deltaY: 0, sensitivity: 1)
        pointer.move(deltaX: 0.25, deltaY: 0, sensitivity: 1)
        XCTAssertEqual(pointer.x, 1)

        pointer.move(deltaX: -10.4, deltaY: 0, sensitivity: 1)
        XCTAssertEqual(pointer.x, 0)
        pointer.move(deltaX: 0.4, deltaY: 0, sensitivity: 1)
        XCTAssertEqual(pointer.x, 0)
        pointer.move(deltaX: 0.2, deltaY: 0, sensitivity: 1)
        XCTAssertEqual(pointer.x, 1)
    }
}
