import XCTest
@testable import SkeinLinkMac

@MainActor
final class ControlCoordinatorTests: XCTestCase {
    func testScanRequestExpiryAndMatchingResponseCancelLateTimer() async throws {
        let h = ScanHarness(); defer { h.close() }
        h.coordinator.requestRemoteScan(); await drain()
        let request = try h.request()
        XCTAssertEqual(request.expires, 70000); XCTAssertTrue(h.pending)
        XCTAssertEqual(h.gate.durations, [60_000_000_000])
        h.coordinator.acceptResult(requestId: "stale", kind: "code", format: "QR", value: "wrong", error: nil)
        XCTAssertNil(h.card); XCTAssertTrue(h.pending)
        h.time = 70 // The boundary is inclusive, as before.
        h.coordinator.acceptResult(requestId: request.id, kind: "code", format: "QR", value: "own", error: nil)
        XCTAssertEqual(h.card?.value, "own"); XCTAssertFalse(h.pending)
        h.gate.releaseAll(); await drain()
        XCTAssertTrue(h.errors.isEmpty)
    }

    func testCancelledAndExpiredScanNeverRestoreCard() async throws {
        let h = ScanHarness(); defer { h.close() }
        h.coordinator.requestRemoteScan(); await drain(); let first = try h.request()
        h.coordinator.cancelRemoteScan()
        h.coordinator.acceptResult(requestId: first.id, kind: "code", format: "QR", value: "late", error: nil)
        XCTAssertNil(h.card); XCTAssertFalse(h.pending)
        h.coordinator.requestRemoteScan(); await drain(); let next = try h.request()
        h.time = 71
        h.coordinator.acceptResult(requestId: next.id, kind: "code", format: "QR", value: "expired", error: nil)
        XCTAssertNil(h.card); XCTAssertTrue(h.pending)
        h.gate.releaseAll(); await drain()
        XCTAssertFalse(h.pending); XCTAssertEqual(h.errors.count, 1)
    }

    func testOldTimeoutCannotExpireReplacementScanAndResetClearsCard() async throws {
        let h = ScanHarness(); defer { h.close() }
        h.coordinator.requestRemoteScan(); await drain()
        h.coordinator.cancelRemoteScan()
        h.coordinator.requestRemoteScan(); await drain(); let next = try h.request()
        h.gate.release(0); await drain()
        XCTAssertTrue(h.pending); XCTAssertTrue(h.errors.isEmpty)
        h.coordinator.acceptResult(requestId: next.id, kind: "code", format: "QR", value: "own", error: nil)
        h.coordinator.reset()
        XCTAssertNil(h.card); XCTAssertFalse(h.pending)
    }

    func testScanValueValidationAndErrorMapping() throws {
        let h = ScanHarness(); defer { h.close() }
        for value in ["", String(repeating: "x", count: 16385), "12345678901", "12345678901234567890", "12345678901x"] {
            h.coordinator.requestRemoteScan(); let request = try h.request()
            h.coordinator.acceptResult(requestId: request.id, kind: value.hasPrefix("x") || value.isEmpty ? "code" : "card_pan",
                format: "QR", value: value, error: nil)
            XCTAssertNil(h.card); XCTAssertFalse(h.pending)
        }
        XCTAssertEqual(h.errors.count, 5)
        for value in ["123456789012", "1234567890123456789"] {
            h.coordinator.requestRemoteScan(); let request = try h.request()
            h.coordinator.acceptResult(requestId: request.id, kind: "card_pan", format: "NFC", value: value, error: nil)
            XCTAssertEqual(h.card?.value, value)
        }
        let expected = ["card_number_unavailable": String(localized: "No payment card number was available over NFC"),
            "nfc_read_failed": String(localized: "The NFC card could not be read"),
            "other": String(localized: "Android could not scan the code")]
        for (error, text) in expected {
            h.coordinator.requestRemoteScan(); let request = try h.request()
            h.coordinator.acceptResult(requestId: request.id, kind: "code", format: "QR", value: "ignored", error: error)
            XCTAssertEqual(h.errors.last, text); XCTAssertNil(h.card)
        }
    }

    func testWiFiAuthorizationHasNoTimerAndDenialDoesNotReadCredentials() async {
        let h = WiFiHarness(); defer { h.close() }
        h.coordinator.prepareWiFiShare(); await drain()
        XCTAssertEqual(h.presentation?.state, .loading)
        XCTAssertTrue(h.gate.durations.isEmpty); XCTAssertTrue(h.loads.isEmpty)
        h.authorizations[0](false); await drain()
        XCTAssertEqual(h.presentation?.state, .failed(CurrentWiFiCredentialsError.locationDenied.localizedDescription))
        XCTAssertTrue(h.loads.isEmpty)
    }

    func testWiFiDismissAndReplacementIgnoreStaleAuthorization() async {
        let h = WiFiHarness(); defer { h.close() }
        h.coordinator.prepareWiFiShare(); let first = h.presentation?.id
        h.coordinator.dismissWiFiShare(); h.authorizations[0](true); await drain()
        XCTAssertNil(h.presentation); XCTAssertTrue(h.loads.isEmpty)
        h.coordinator.prepareWiFiShare(); let next = h.presentation?.id
        XCTAssertNotEqual(first, next)
        h.authorizations[0](false)
        XCTAssertEqual(h.presentation?.state, .loading)
        h.authorizations[1](true); await until { h.loads.count == 1 }
        XCTAssertEqual(h.gate.durations, [15_000_000_000])
    }

    func testWiFiLoadUsesCachedNetworkAndCancelledTimerCannotReplaceReady() async {
        let h = WiFiHarness(); defer { h.close() }
        h.coordinator.prepareWiFiShare(); h.authorizations[0](true)
        await until { h.loads.count == 1 }
        XCTAssertNil(h.loads[0])
        h.finishLoad(.success(h.network)); await drain()
        XCTAssertEqual(h.presentation?.state, .ready(h.network))
        h.gate.releaseAll(); await drain()
        XCTAssertEqual(h.presentation?.state, .ready(h.network))
        h.coordinator.dismissWiFiShare(); h.coordinator.prepareWiFiShare(); h.authorizations[1](true)
        await until { h.loads.count == 2 }
        XCTAssertEqual(h.loads[1], h.network)
    }

    func testWiFiTimeoutAndDismissRejectLateCredentialsAndDoNotCacheThem() async {
        let h = WiFiHarness(); defer { h.close() }
        h.coordinator.prepareWiFiShare(); h.authorizations[0](true)
        await until { h.loads.count == 1 && h.gate.durations.count == 1 }
        h.gate.releaseAll(); await drain()
        XCTAssertEqual(h.presentation?.state, .failed(CurrentWiFiCredentialsError.timedOut.localizedDescription))
        h.finishLoad(.success(h.network)); await drain()
        XCTAssertEqual(h.presentation?.state, .failed(CurrentWiFiCredentialsError.timedOut.localizedDescription))
        h.coordinator.prepareWiFiShare(); h.authorizations[1](true)
        await until { h.loads.count == 2 }
        XCTAssertNil(h.loads[1])
        h.coordinator.dismissWiFiShare(); h.finishLoad(.success(h.network)); await drain()
        XCTAssertNil(h.presentation)
    }

    func testWiFiOldTimeoutAndLoadCannotOverwriteNewPresentationAndErrorsAreShown() async {
        let h = WiFiHarness(); defer { h.close() }
        h.coordinator.prepareWiFiShare(); h.authorizations[0](true)
        await until { h.loads.count == 1 && h.gate.durations.count == 1 }
        h.coordinator.prepareWiFiShare(); let next = h.presentation?.id
        h.gate.release(0); h.finishLoad(.success(h.network)); await drain()
        XCTAssertEqual(h.presentation?.id, next); XCTAssertEqual(h.presentation?.state, .loading)
        h.authorizations[1](true); await until { h.loads.count == 2 }
        h.finishLoad(.failure(CurrentWiFiCredentialsError.notConnected)); await drain()
        XCTAssertEqual(h.presentation?.state, .failed(CurrentWiFiCredentialsError.notConnected.localizedDescription))
    }

    private func drain() async { for _ in 0..<100 { await Task.yield() } }
    private func until(_ condition: () -> Bool) async {
        for _ in 0..<2000 { if condition() { return }; await Task.yield() }
        XCTFail("Async operation did not finish")
    }
    @MainActor private final class Gate {
        var durations: [UInt64] = []
        var continuations: [CheckedContinuation<Void, Error>?] = []
        func sleep(_ duration: UInt64) async throws {
            try Task.checkCancellation()
            durations.append(duration)
            try await withCheckedThrowingContinuation { continuations.append($0) }
        }
        func release(_ index: Int) { continuations[index]?.resume(); continuations[index] = nil }
        func releaseAll() { for i in continuations.indices { release(i) } }
    }
    @MainActor private final class ScanHarness {
        var time: TimeInterval = 10; var pending = false; var card: RemoteScanCard?
        var errors: [String] = []; var messages: [Message] = []; let gate = Gate()
        lazy var coordinator = RemoteScanCoordinator(sendControl: { [weak self] in self?.messages.append($0) },
            onPending: { [weak self] in self?.pending = $0 }, onCard: { [weak self] in self?.card = $0 },
            onError: { [weak self] in self?.errors.append($0) }, now: { [unowned self] in Date(timeIntervalSince1970: time) },
            sleep: { [gate] in try await gate.sleep($0) })
        func request() throws -> (id: String, expires: Int64) {
            guard case let .remoteScanRequest(id, expires, _) = messages.last else { throw CocoaError(.coderInvalidValue) }
            return (id, expires)
        }
        func close() { coordinator.reset(); gate.releaseAll() }
    }
    @MainActor private final class WiFiHarness {
        var presentation: WiFiSharePresentation?; var authorizations: [(Bool) -> Void] = []
        var loads: [WiFiShareNetwork?] = []; let gate = Gate()
        let network = WiFiShareNetwork(ssid: "QA", securityRawValue: 0, qrPayload: "WIFI:S:QA;T:nopass;;")
        var loadContinuation: CheckedContinuation<Result<WiFiShareNetwork, Error>, Never>?
        lazy var coordinator = WiFiShareCoordinator(authorize: { [weak self] in self?.authorizations.append($0) },
            onPresentation: { [weak self] in self?.presentation = $0 },
            load: { [weak self] cached in
                guard let self else { return .failure(CurrentWiFiCredentialsError.notConnected) }
                loads.append(cached)
                return await withCheckedContinuation { self.loadContinuation = $0 }
            }, sleep: { [gate] in try await gate.sleep($0) })
        func finishLoad(_ result: Result<WiFiShareNetwork, Error>) {
            loadContinuation?.resume(returning: result); loadContinuation = nil
        }
        func close() {
            coordinator.dismissWiFiShare(); gate.releaseAll()
            finishLoad(.failure(CurrentWiFiCredentialsError.timedOut))
        }
    }
}
