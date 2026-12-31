import XCTest
@testable import SkeinLinkMac

final class ConnectionRetryWaitTests: XCTestCase {
    func testEventDuringAttemptIsRetainedAndRepeatedEventsCoalesce() throws {
        let wait = ConnectionRetryWait()
        let run = try XCTUnwrap(wait.start())
        let attempt = try XCTUnwrap(wait.ticket(for: run))
        for _ in 0..<100 { wait.wake() }
        let start = Date()
        XCTAssertEqual(wait.wait(after: attempt, seconds: 60), .signalled)
        XCTAssertLessThan(Date().timeIntervalSince(start), 0.1)
        let next = try XCTUnwrap(wait.ticket(for: run))
        XCTAssertEqual(wait.wait(after: next, seconds: 0.01), .elapsed)
    }

    func testWakeInterruptsLongWaitAndStopInterruptsItToo() throws {
        let wait = ConnectionRetryWait()
        let run = try XCTUnwrap(wait.start())
        let attempt = try XCTUnwrap(wait.ticket(for: run))
        let started = expectation(description: "wait started")
        let finished = expectation(description: "wake")
        DispatchQueue.global().async {
            started.fulfill()
            XCTAssertEqual(wait.wait(after: attempt, seconds: 60), .signalled)
            finished.fulfill()
        }
        self.wait(for: [started], timeout: 1)
        wait.wake()
        self.wait(for: [finished], timeout: 1)
        let next = try XCTUnwrap(wait.ticket(for: run))
        let stopped = expectation(description: "stop")
        DispatchQueue.global().async {
            XCTAssertEqual(wait.wait(after: next, seconds: 60), .stopped)
            stopped.fulfill()
        }
        wait.stop()
        self.wait(for: [stopped], timeout: 1)
    }

    func testStopStartFencesOldAttemptAndDoesNotPermitDuplicateStart() throws {
        let wait = ConnectionRetryWait()
        let old = try XCTUnwrap(wait.start())
        let ticket = try XCTUnwrap(wait.ticket(for: old))
        XCTAssertNil(wait.start())
        wait.stop()
        let new = try XCTUnwrap(wait.start())
        XCTAssertNotEqual(old, new)
        XCTAssertNil(wait.ticket(for: old))
        XCTAssertNotNil(wait.ticket(for: new))
        XCTAssertEqual(wait.wait(after: ticket, seconds: 60), .stopped)
    }

    func testIdleRetryCountsAndResetOnWake() {
        var usb = ConnectionRetryBackoff(initial: 2, maximum: 60)
        var elapsed: TimeInterval = 0
        var scans = 0
        while elapsed < 300 {
            scans += 1
            elapsed += usb.delay()
        }
        XCTAssertEqual(scans, 9)
        usb.reset()
        XCTAssertEqual(usb.delay(), 2)
        var network = ConnectionRetryBackoff(initial: 3, maximum: 60)
        XCTAssertEqual((0..<8).map { _ in network.delay() }, [3, 6, 12, 24, 48, 60, 60, 60])
        network.reset()
        XCTAssertEqual(network.delay(), 3)
    }

    func testRelayPeerWaitBeginsAfterRegistrationAndBeforeReady() throws {
        let stream = RegistrationStream()
        var switchedToPeerWait = false
        stream.beforeReady = { XCTAssertTrue(switchedToPeerWait) }
        try CloudRelayProtocol.register(stream: stream, onRegistered: {
            XCTAssertEqual(stream.registration?.prefix(8), CloudRelayProtocol.magic)
            switchedToPeerWait = true
        }) { epoch in
            XCTAssertEqual(epoch, 42)
            return CloudRelayCredential(channelId: Data(count: 32), proof: Data(count: 32))
        }
        XCTAssertTrue(switchedToPeerWait)
    }
}

private final class RegistrationStream: ByteStream {
    var registration: Data?
    var beforeReady: (() -> Void)?

    func read(exactly count: Int) throws -> Data? {
        if count == 1 {
            beforeReady?()
            return Data([CloudRelayProtocol.ready])
        }
        var epoch = UInt64(42).bigEndian
        return CloudRelayProtocol.helloMagic + withUnsafeBytes(of: &epoch) { Data($0) }
    }

    func write(_ data: Data) throws { registration = data }
}
