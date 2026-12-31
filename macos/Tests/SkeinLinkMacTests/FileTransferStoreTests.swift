import XCTest
@testable import SkeinLinkMac

@MainActor
final class FileTransferStoreTests: XCTestCase {
    func testUpdatesPromoteTransferAndPersistTerminalState() throws {
        let suiteName = "FileTransferStoreTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suiteName))
        defer { defaults.removePersistentDomain(forName: suiteName) }
        let store = FileTransferStore(defaults: defaults)
        let first = item(id: "first", timestamp: Date(timeIntervalSince1970: 1))
        let second = item(id: "second", timestamp: Date(timeIntervalSince1970: 2))

        store.begin(first)
        store.begin(second)
        store.progress(id: "first", value: 0.5)
        store.complete(id: "first")

        XCTAssertEqual(store.items.map(\.id), ["first", "second"])
        XCTAssertEqual(store.items.first?.progress, 1)
        XCTAssertEqual(store.items.first?.state, .completed)
        let restored = FileTransferStore(defaults: defaults)
        XCTAssertEqual(restored.items.first, store.items.first)
        XCTAssertEqual(restored.items.last?.state, .waiting)
    }

    func testInterruptedOutgoingTransfersWaitForConnectionAfterRestart() throws {
        let suiteName = "FileTransferStoreTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suiteName))
        defer { defaults.removePersistentDomain(forName: suiteName) }
        FileTransferStore(defaults: defaults).begin(item(id: "pending", timestamp: Date()))

        let restored = FileTransferStore(defaults: defaults)

        XCTAssertEqual(restored.items.first?.state, .waiting)
        XCTAssertNil(restored.items.first?.error)
    }

    func testManualPauseAndAllPendingItemsSurviveHistoryLimitAndRestart() throws {
        let suiteName = "FileTransferStoreTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suiteName))
        defer { defaults.removePersistentDomain(forName: suiteName) }
        let store = FileTransferStore(defaults: defaults)
        for index in 0..<35 { store.begin(item(id: "pending-\(index)", timestamp: Date())) }
        store.pause(id: "pending-0")
        for index in 0..<30 {
            let id = "done-\(index)"
            store.begin(item(id: id, timestamp: Date()))
            store.complete(id: id)
        }
        let restored = FileTransferStore(defaults: defaults)
        XCTAssertEqual(restored.items.filter { $0.state.isUnfinished }.count, 35)
        XCTAssertEqual(restored.items.filter { $0.state == .completed }.count, 20)
        XCTAssertEqual(restored.items.first { $0.id == "pending-0" }?.state, .paused)
        restored.markOutgoingWaiting()
        XCTAssertEqual(restored.items.first { $0.id == "pending-0" }?.state, .paused)
        restored.cancel(id: "pending-1")
        restored.progress(id: "pending-1", value: 1)
        restored.complete(id: "pending-1")
        XCTAssertEqual(restored.items.first { $0.id == "pending-1" }?.state, .cancelled)
    }

    func testPreparingCannotBecomeReadyAfterRestartAndStorageIsReleased() throws {
        let suiteName = "FileTransferStoreTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suiteName))
        defer { defaults.removePersistentDomain(forName: suiteName) }
        let store = FileTransferStore(defaults: defaults)
        var transfer = item(id: "copying", timestamp: Date())
        transfer.state = .preparing
        store.begin(transfer)
        XCTAssertEqual(FileTransferStore(defaults: defaults).items.first?.state, .failed)
        transfer.state = .waiting
        transfer.retainedBytes = 42
        store.begin(transfer)
        XCTAssertEqual(store.queuedBytes, 42)
        store.releaseSource(id: transfer.id)
        XCTAssertEqual(FileTransferStore(defaults: defaults).queuedBytes, 0)
    }

    func testTerminalAndPendingStatesNeverShowStaleTechnicalFailureDetails() {
        var transfer = item(id: "cancelled", timestamp: Date())
        transfer.error = "Transfer cancelled"
        for state in [FileTransferState.cancelled, .completed, .waiting, .paused] {
            transfer.state = state
            XCTAssertNil(FileHistoryPresentation.failure(transfer, locale: Locale(identifier: "ru")))
        }
    }

    func testFailureExplanationIsLocalizedAndDoesNotExposeRawDiagnostics() throws {
        var transfer = item(id: "failed", timestamp: Date())
        transfer.state = .failed
        for diagnostic in [nil, "UNKNOWN: unexpected end of stream", "UNREACHABLE: /192.168.1.2:57997", "SSLHandshakeException: secret-path"] {
            transfer.error = diagnostic
            let russian = try XCTUnwrap(FileHistoryPresentation.failure(transfer, locale: Locale(identifier: "ru")))
            let english = try XCTUnwrap(FileHistoryPresentation.failure(transfer, locale: Locale(identifier: "en")))
            XCTAssertNotEqual(russian, english)
            XCTAssertTrue(russian.contains("попробуйте снова"))
            XCTAssertTrue(english.contains("try again"))
            if let diagnostic { XCTAssertFalse(russian.contains(diagnostic)); XCTAssertFalse(english.contains(diagnostic)) }
        }
    }

    func testClearPreservesEveryLiveStateAndDoesNotResurrectLateCallbacks() throws {
        let suite = "FileHistoryClear.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let store = FileTransferStore(defaults: defaults)
        let states: [FileTransferState] = [.preparing, .waiting, .queued, .inProgress, .paused, .completed, .failed, .cancelled]
        for state in states {
            var transfer = item(id: state.rawValue, timestamp: Date())
            transfer.state = state
            store.begin(transfer)
        }
        store.clearFinished()
        let expected = Set(states.filter(\.isUnfinished).map(\.rawValue))
        XCTAssertEqual(Set(store.items.map(\.id)), expected)
        XCTAssertEqual(Set(FileTransferStore(defaults: defaults).items.map(\.id)), expected)
        store.complete(id: "completed")
        store.fail(id: "failed", error: "late callback")
        XCTAssertEqual(Set(store.items.map(\.id)), expected)
        store.complete(id: "waiting")
        XCTAssertEqual(store.items.first { $0.id == "waiting" }?.state, .completed)
    }

    private func item(
        id: String,
        timestamp: Date
    ) -> FileTransferItem {
        FileTransferItem(
            id: id,
            fileName: "report.pdf",
            mimeType: "application/pdf",
            sizeBytes: 42,
            direction: .sent,
            peerName: "Android",
            progress: 0,
            state: .inProgress,
            timestamp: timestamp,
            error: nil,
            localPath: "/tmp/report.pdf"
        )
    }
}
