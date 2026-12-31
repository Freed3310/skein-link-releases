import XCTest
@testable import SkeinLinkMac

@MainActor
final class FileBrowserRequestTimeoutTests: XCTestCase {
    func testImmediateResponseBeforeSendReturnsDoesNotArmTimer() async {
        let gate = ManualSleeper()
        let waits = FileBrowserRequestTimeouts(sleep: gate.sleep)
        waits.send(requestID: "immediate", timeoutNanoseconds: 30, operation: {
            XCTAssertTrue(waits.finish(requestID: "immediate"))
        }, onTimeout: { XCTFail("Completed request timed out") }, onFailure: { _ in XCTFail("Unexpected failure") })
        await drain()
        XCTAssertEqual(waits.pendingCount, 0)
        XCTAssertEqual(waits.timerCount, 0)
        XCTAssertTrue(gate.durations.isEmpty)
    }

    func testResponseCancelsArmedTimerEvenIfSleeperIgnoresCancellation() async {
        let gate = ManualSleeper()
        let waits = FileBrowserRequestTimeouts(sleep: gate.sleep)
        let ticket = waits.register(requestID: "response")
        waits.arm(ticket, timeoutNanoseconds: 30) { XCTFail("Late timer callback") }
        await until { gate.durations.count == 1 }
        XCTAssertTrue(waits.finish(requestID: "response"))
        gate.release(0)
        await drain()
        XCTAssertEqual(waits.pendingCount, 0)
        XCTAssertEqual(waits.timerCount, 0)
        XCTAssertEqual(gate.cancelledAfterWake, [true])
    }

    func testTimeoutAndResponseHaveOnlyOneWinnerInBothOrders() async {
        for responseFirst in [true, false] {
            let gate = ManualSleeper()
            let waits = FileBrowserRequestTimeouts(sleep: gate.sleep)
            var timeouts = 0
            let ticket = waits.register(requestID: "race")
            waits.arm(ticket, timeoutNanoseconds: 15) { timeouts += 1 }
            await until { gate.durations.count == 1 }
            if responseFirst { XCTAssertTrue(waits.finish(ticket)) }
            gate.release(0)
            await until { waits.pendingCount == 0 }
            await drain()
            XCTAssertFalse(waits.finish(ticket))
            XCTAssertEqual(timeouts, responseFirst ? 0 : 1)
        }
    }

    func testOldTimerAndTicketCannotFinishReusedIDInNewGeneration() async {
        let gate = ManualSleeper()
        let waits = FileBrowserRequestTimeouts(sleep: gate.sleep)
        let old = waits.register(requestID: "same")
        waits.arm(old, timeoutNanoseconds: 600) { XCTFail("Old generation timed out") }
        await until { gate.durations.count == 1 }
        waits.invalidate()
        let new = waits.register(requestID: "same")
        waits.arm(new, timeoutNanoseconds: 15) { XCTFail("New request was not completed") }
        await until { gate.durations.count == 2 }
        XCTAssertFalse(waits.finish(old))
        gate.release(0)
        await drain()
        XCTAssertTrue(waits.contains(new))
        XCTAssertEqual(waits.pendingCount, 1)
        XCTAssertEqual(waits.timerCount, 1)
        XCTAssertTrue(waits.finish(new))
        gate.release(1)
        await drain()
    }

    nonisolated func testOldSendFailureCannotTouchNewGeneration() async {
        await exerciseOldSendFailureAfterInvalidation()
    }

    private func exerciseOldSendFailureAfterInvalidation() async {
        let sendGate = ManualSleeper()
        let waits = FileBrowserRequestTimeouts()
        waits.send(requestID: "same", timeoutNanoseconds: 600, operation: {
            try await sendGate.sleep(1)
            throw ProbeError.failed
        }, onTimeout: { XCTFail("Old timeout") }, onFailure: { _ in XCTFail("Old send error") })
        await until { sendGate.durations.count == 1 }
        waits.invalidate()
        let new = waits.register(requestID: "same")
        sendGate.release(0)
        await drain()
        XCTAssertTrue(waits.contains(new))
        waits.invalidate()
    }

    func testCloseBeforeSendStartsSkipsOperation() async {
        let waits = FileBrowserRequestTimeouts()
        waits.send(requestID: "closed", timeoutNanoseconds: 30, operation: {
            XCTFail("Send after close")
        }, onTimeout: { XCTFail("Timeout after close") }, onFailure: { _ in XCTFail("Failure after close") })
        waits.invalidate()
        await drain()
        XCTAssertEqual(waits.pendingCount, 0)
    }

    func testSendFailureCompletesWithoutStartingTimer() async {
        let gate = ManualSleeper()
        let waits = FileBrowserRequestTimeouts(sleep: gate.sleep)
        var failures = 0
        waits.send(requestID: "failed", timeoutNanoseconds: 30, operation: { throw ProbeError.failed },
                   onTimeout: { XCTFail("Failed send timed out") }, onFailure: { _ in failures += 1 })
        await until { failures == 1 }
        XCTAssertEqual(waits.pendingCount, 0)
        XCTAssertEqual(waits.timerCount, 0)
        XCTAssertTrue(gate.durations.isEmpty)
    }

    func testCancelledSendDoesNotReportFailureOrLeaveRegistryEntry() async {
        let waits = FileBrowserRequestTimeouts()
        waits.send(requestID: "cancelled", timeoutNanoseconds: 30, operation: { throw CancellationError() },
                   onTimeout: { XCTFail("Cancelled send timed out") }, onFailure: { _ in XCTFail("Cancellation error") })
        await drain()
        XCTAssertEqual(waits.pendingCount, 0)
    }

    func testWaitingTimerDoesNotKeepSendingLinkAlive() async {
        let gate = ManualSleeper()
        let waits = FileBrowserRequestTimeouts(sleep: gate.sleep)
        weak var releasedLink: ProbeLink?
        do {
            let link = ProbeLink()
            releasedLink = link
            waits.send(requestID: "retention", timeoutNanoseconds: 30, operation: { [link] in await link.send() },
                       onTimeout: {}, onFailure: { _ in XCTFail("Send failed") })
        }
        await until { gate.durations.count == 1 && releasedLink == nil }
        XCTAssertEqual(waits.timerCount, 1)
        XCTAssertNil(releasedLink)
        waits.invalidate()
        gate.release(0)
        await drain()
    }

    func testTimeoutStartsOnlyAfterSendCompletes() async {
        let sending = ManualSleeper(), sleeping = ManualSleeper()
        let waits = FileBrowserRequestTimeouts(sleep: sleeping.sleep)
        waits.send(requestID: "sending", timeoutNanoseconds: 600, operation: { try await sending.sleep(1) },
                   onTimeout: { XCTFail("Unexpected timeout") }, onFailure: { _ in XCTFail("Unexpected failure") })
        await until { sending.durations.count == 1 }
        XCTAssertEqual(waits.pendingCount, 1)
        XCTAssertEqual(waits.timerCount, 0)
        XCTAssertTrue(sleeping.durations.isEmpty)
        sending.release(0)
        await until { sleeping.durations.count == 1 }
        XCTAssertEqual(sleeping.durations, [600])
        waits.invalidate()
        sleeping.release(0)
        await drain()
    }

    func testOwnerReleaseCancelsOutstandingTimer() async {
        let gate = ManualSleeper()
        var waits: FileBrowserRequestTimeouts? = FileBrowserRequestTimeouts(sleep: gate.sleep)
        weak var owner = waits
        let ticket = waits!.register(requestID: "owner")
        waits!.arm(ticket, timeoutNanoseconds: 30) { XCTFail("Released owner timed out") }
        await until { gate.durations.count == 1 }
        waits = nil
        XCTAssertNil(owner)
        gate.release(0)
        await drain()
        XCTAssertEqual(gate.cancelledAfterWake, [true])
    }

    func testReplacingSameIDCancelsPreviousTicket() {
        let waits = FileBrowserRequestTimeouts()
        let first = waits.register(requestID: "replace")
        let second = waits.register(requestID: "replace")
        XCTAssertFalse(waits.contains(first))
        XCTAssertFalse(waits.finish(first))
        XCTAssertTrue(waits.contains(second))
        XCTAssertTrue(waits.finish(second))
    }

    private func drain() async { for _ in 0..<30 { await Task.yield() } }

    private func until(_ condition: () -> Bool, file: StaticString = #filePath, line: UInt = #line) async {
        for _ in 0..<2000 {
            if condition() { return }
            await Task.yield()
        }
        XCTFail("Async operation did not reach expected state", file: file, line: line)
    }

    private enum ProbeError: Error { case failed }
    private final class ProbeLink { func send() async {} }

    @MainActor
    private final class ManualSleeper {
        var durations: [UInt64] = []
        var cancelledAfterWake: [Bool] = []
        private var continuations: [Int: CheckedContinuation<Void, Error>] = [:]

        func sleep(_ duration: UInt64) async throws {
            let index = durations.count
            durations.append(duration)
            try await withCheckedThrowingContinuation { continuations[index] = $0 }
            cancelledAfterWake.append(Task.isCancelled)
        }

        func release(_ index: Int) { continuations.removeValue(forKey: index)?.resume() }
    }
}
