import XCTest
@testable import SkeinLinkMac

@MainActor
final class MediaImportCoordinatorTests: XCTestCase {
    func testDisabledAndDisconnectedDoNotSend() async throws {
        let h = try Harness(); defer { h.close() }
        h.settings.setEnabled(false)
        h.coordinator.refreshMediaImportTask()
        h.coordinator.tickMediaImport()
        await drain()
        XCTAssertTrue(h.primary.messages.isEmpty)
        h.settings.setEnabled(true); h.link = nil
        h.coordinator.refreshMediaImportTask()
        await drain()
        XCTAssertFalse(h.settings.isImporting)
        XCTAssertTrue(h.primary.messages.isEmpty)
    }

    func testListRetryAfter40SecondsRejectsOldReplyAndPreservesPageContract() async throws {
        let h = try Harness(); defer { h.close() }
        h.coordinator.tickMediaImport(); await drain()
        let first = try h.list()
        XCTAssertEqual(first.offset, 0); XCTAssertEqual(first.limit, 100); XCTAssertEqual(first.since, 100)
        h.time += 40; h.coordinator.tickMediaImport(); await drain()
        XCTAssertEqual(h.primary.messages.count, 1)
        h.time += 1; h.coordinator.tickMediaImport(); await drain()
        let next = try h.list(); XCTAssertNotEqual(first.id, next.id)
        XCTAssertFalse(h.coordinator.handle(h.response(first.id)))
        XCTAssertTrue(h.settings.isImporting)
        XCTAssertTrue(h.coordinator.handle(h.response(next.id)))
        XCTAssertFalse(h.settings.isImporting)
    }

    func testFiltersMediaSinceDirectoryAndLedgerThenAdvancesPages() async throws {
        let h = try Harness(); defer { h.close() }
        let recorded = entry("recorded")
        try h.ledger.record(recorded, destination: h.root, peerID: "peer")
        h.coordinator.tickMediaImport(); await drain()
        let id = try h.list().id
        let accepted = entry("accepted")
        h.coordinator.handle(h.response(id, entries: [entry("text", mime: "text/plain"),
            entry("dir", directory: true), entry("old", added: 100), recorded, accepted], total: 101))
        await drain()
        let download = try h.download()
        XCTAssertEqual(download.entry, "accepted")
        XCTAssertEqual(h.transfers.expected.last?.purpose, .mediaImport)
        XCTAssertEqual(h.transfers.expected.last?.request, download.request)
        let own = h.root.appendingPathComponent("accepted.png")
        try Data([1, 2]).write(to: own)
        h.coordinator.finishMediaImport(transferID: "stale", destination: own)
        XCTAssertEqual(h.settings.importedCount, 0)
        h.coordinator.finishMediaImport(transferID: download.transfer, destination: own)
        await drain()
        XCTAssertEqual(h.settings.importedCount, 1)
        XCTAssertTrue(h.ledger.contains(accepted, destination: h.root, peerID: "peer"))
        XCTAssertTrue(FileManager.default.fileExists(atPath: own.path))
        let page = try h.list(); XCTAssertEqual(page.offset, 100)
        h.coordinator.handle(h.response(page.id, offset: 100, total: 101))
        XCTAssertFalse(h.settings.isImporting)
    }

    func testDownloadRegistersBeforeSendAndUsesSilentNonPreview() async throws {
        let h = try Harness(); defer { h.close() }
        h.primary.onSend = { message in
            if case let .storageDownloadRequest(request, transfer, _, preview, silent) = message {
                XCTAssertEqual(h.transfers.expected.last?.transfer, transfer)
                XCTAssertEqual(h.transfers.expected.last?.request, request)
                XCTAssertFalse(preview); XCTAssertTrue(silent)
            }
        }
        try await beginDownload(h)
        XCTAssertEqual(h.transfers.expected.count, 1)
    }

    func testInactivityUsesLastActivityAndResumesSameTransfer() async throws {
        let h = try Harness(); defer { h.close() }
        try await beginDownload(h)
        let first = try h.download()
        h.transfers.lastActivity = Date(timeIntervalSince1970: h.time + 500)
        h.time += 601; h.coordinator.tickMediaImport(); await drain()
        XCTAssertEqual(h.transfers.expected.count, 1)
        h.time += 500; h.coordinator.tickMediaImport(); await drain()
        let resumed = try h.download()
        XCTAssertEqual(resumed.transfer, first.transfer); XCTAssertEqual(resumed.request, first.request)
        XCTAssertEqual(h.transfers.expected.count, 2)
    }

    func testLinkReplacementResendsSameTransferAndPeerReplacementCancelsIt() async throws {
        let h = try Harness(); defer { h.close() }
        h.coordinator.refreshMediaImportTask(); await drain()
        h.coordinator.handle(h.response(try h.list().id, entries: [entry("own")]))
        await drain(); let first = try h.download()
        let second = ProbeLink(); h.link = second
        h.coordinator.refreshMediaImportTask(); await drain()
        XCTAssertEqual(try h.download(from: second).transfer, first.transfer)
        h.peer = "other"; h.link = ProbeLink()
        h.coordinator.refreshMediaImportTask(); await drain()
        XCTAssertEqual(h.transfers.cancelled, [first.transfer])
        XCTAssertFalse(h.settings.isImporting)
        XCTAssertFalse(h.coordinator.handle(h.response("old")))
    }

    func testListLinkReplacementReissuesOffsetWithNewRequest() async throws {
        let h = try Harness(); defer { h.close() }
        h.coordinator.refreshMediaImportTask(); await drain()
        let first = try h.list()
        let second = ProbeLink(); h.link = second
        h.coordinator.refreshMediaImportTask(); await drain()
        let next = try h.list(from: second)
        XCTAssertNotEqual(first.id, next.id); XCTAssertEqual(first.offset, next.offset)
        XCTAssertFalse(h.coordinator.handle(h.response(first.id)))
    }

    func testFailureConsumesOnlyCurrentImportAndDoesNotConsumeSuccessOrBrowserReply() async throws {
        let h = try Harness(); defer { h.close() }
        try await beginDownload(h); let pending = try h.download()
        XCTAssertFalse(h.coordinator.handle(.storageDownloadResult(requestId: pending.request,
            transferId: pending.transfer, success: true, error: nil)))
        XCTAssertFalse(h.coordinator.handle(.storageDownloadResult(requestId: "browser",
            transferId: "other", success: false, error: "no")))
        XCTAssertTrue(h.coordinator.handle(.storageDownloadResult(requestId: pending.request,
            transferId: pending.transfer, success: false, error: "entry_not_found")))
        XCTAssertFalse(h.settings.isImporting); XCTAssertNotNil(h.settings.lastError)
        XCTAssertEqual(h.transfers.cancelledExpected, [pending.transfer])
        let sentBefore = h.primary.messages.count
        h.time += 24 * 3600
        h.coordinator.tickMediaImport(); await drain()
        XCTAssertEqual(h.primary.messages.count, sentBefore)
    }

    func testLateListSendFailureCannotFailReplacementRequest() async throws {
        let h = try Harness(); defer { h.close() }
        var release: CheckedContinuation<Void, Error>?
        h.primary.onSend = { _ in try await withCheckedThrowingContinuation { release = $0 } }
        h.coordinator.tickMediaImport(); await until { release != nil }
        h.coordinator.resetMediaImportWork(); h.primary.onSend = nil
        h.coordinator.tickMediaImport(); await drain()
        let next = try h.list()
        release?.resume(throwing: ProbeError.failed); await drain()
        XCTAssertNil(h.settings.lastError); XCTAssertTrue(h.settings.isImporting)
        h.coordinator.handle(h.response(next.id))
    }

    func testPhotoPermissionAndMissingFolderFailBeforeSend() async throws {
        let h = try Harness(); defer { h.close() }
        h.settings.setDestination(.photos); h.photos.hasAddAccess = false
        h.coordinator.tickMediaImport(); await drain()
        XCTAssertEqual(h.settings.lastError, SystemPhotoLibraryImportError.accessDenied.localizedDescription)
        XCTAssertTrue(h.primary.messages.isEmpty)
        h.settings.setDestination(.folder)
        try h.settings.selectDirectory(h.root.appendingPathComponent("missing"))
        h.coordinator.tickMediaImport(); await drain()
        XCTAssertNotNil(h.settings.lastError); XCTAssertTrue(h.primary.messages.isEmpty)
    }

    func testPhotoFailureKeepsStagingAndNeverRedownloadsSameEntryAfterRestart() async throws {
        let h = try Harness(); defer { h.close() }
        h.settings.setDestination(.photos); h.photos.failure = true
        try await beginDownload(h); let pending = try h.download()
        let own = h.root.appendingPathComponent("staging.png"); try Data([1]).write(to: own)
        h.coordinator.finishMediaImport(transferID: pending.transfer, destination: own)
        await until { h.settings.lastError != nil }
        XCTAssertTrue(FileManager.default.fileExists(atPath: own.path))
        XCTAssertEqual(h.settings.importedCount, 0)
        XCTAssertTrue(MediaImportLedger(url: h.root.appendingPathComponent("ledger.txt"))
            .contains(entry("own"), destination: h.root, peerID: "peer"))
        h.time += 24 * 3600
        h.coordinator.tickMediaImport(); await drain()
        let next = try h.list()
        h.coordinator.handle(h.response(next.id, entries: [entry("own"), entry("another")]))
        await drain()
        XCTAssertEqual(try h.download().entry, "another")
        XCTAssertEqual(h.photos.calls, 1)
        XCTAssertNotNil(h.settings.lastError)
    }

    func testAndroidHeaderRejectionSkipsFileBeforeUploadAndContinuesOtherMedia() async throws {
        let h = try Harness(); defer { h.close() }
        h.settings.setDestination(.photos)
        h.coordinator.tickMediaImport(); await drain()
        h.coordinator.handle(h.response(try h.list().id, entries: [entry("bad"), entry("valid")]))
        await drain(); let first = try h.download()
        XCTAssertTrue(h.coordinator.handle(.storageDownloadResult(requestId: first.request,
            transferId: first.transfer, success: false, error: "invalid_media_type")))
        await drain()
        XCTAssertEqual(try h.download().entry, "valid")
        XCTAssertEqual(h.photos.calls, 0)
        XCTAssertTrue(h.ledger.contains(entry("bad"), destination: h.root, peerID: "peer"))
        XCTAssertNotNil(h.settings.lastError)
    }

    func testInterruptedNetworkUploadKeepsTransferIDAndResumesPrefix() async throws {
        let h = try Harness(); defer { h.close() }
        try await beginDownload(h); let first = try h.download()
        XCTAssertTrue(h.coordinator.handle(.storageDownloadResult(requestId: first.request,
            transferId: first.transfer, success: false, error: "INTERRUPTED: connection reset")))
        XCTAssertTrue(h.transfers.cancelledExpected.isEmpty)
        h.time += 601
        h.coordinator.tickMediaImport(); await drain()
        let retry = try h.download()
        XCTAssertEqual(retry.transfer, first.transfer)
        XCTAssertEqual(retry.request, first.request)
        XCTAssertEqual(h.transfers.expected.count, 2)
    }

    func testDuplicateEntryInPageIsNotImportedTwice() async throws {
        let h = try Harness(); defer { h.close() }
        h.coordinator.tickMediaImport(); await drain()
        h.coordinator.handle(h.response(try h.list().id, entries: [entry("own"), entry("own")]))
        await drain(); let first = try h.download()
        let own = h.root.appendingPathComponent("own.png"); try Data([1]).write(to: own)
        h.coordinator.finishMediaImport(transferID: first.transfer, destination: own)
        await drain()
        XCTAssertEqual(h.transfers.expected.count, 1)
        XCTAssertEqual(h.settings.importedCount, 1)
    }

    func testDuplicatePhotoCompletionAndLateSuccessDoNotAdvanceReplacement() async throws {
        let h = try Harness(); defer { h.close() }
        h.settings.setDestination(.photos); h.photos.suspend = true
        try await beginDownload(h); let pending = try h.download()
        let own = h.root.appendingPathComponent("staging.png"); try Data([1]).write(to: own)
        h.coordinator.finishMediaImport(transferID: pending.transfer, destination: own)
        h.coordinator.finishMediaImport(transferID: pending.transfer, destination: own)
        await until { h.photos.continuation != nil }
        h.time += 1000; h.coordinator.tickMediaImport(); await drain()
        XCTAssertEqual(h.photos.calls, 1); XCTAssertEqual(h.transfers.expected.count, 1)
        h.coordinator.resetMediaImportWork(); h.coordinator.tickMediaImport(); await drain()
        let replacement = try h.list()
        h.photos.continuation?.resume(); h.photos.continuation = nil
        await drain()
        XCTAssertEqual(h.settings.importedCount, 0)
        XCTAssertTrue(h.settings.isImporting)
        XCTAssertTrue(h.ledger.contains(entry("own"), destination: h.root, peerID: "peer"))
        XCTAssertFalse(FileManager.default.fileExists(atPath: own.path))
        h.coordinator.handle(h.response(replacement.id))
    }

    private func beginDownload(_ h: Harness) async throws {
        h.coordinator.tickMediaImport(); await drain()
        h.coordinator.handle(h.response(try h.list().id, entries: [entry("own")]))
        await drain(); _ = try h.download()
    }
    private func entry(_ id: String, mime: String = "image/png", directory: Bool = false,
                       added: Int64 = 101) -> StorageEntry {
        StorageEntry(entryId: id, name: id + ".png", mimeType: mime, sizeBytes: 2,
                     modifiedAt: 1, isDirectory: directory, addedAt: added)
    }
    private func drain() async { for _ in 0..<100 { await Task.yield() } }
    private func until(_ condition: () -> Bool) async {
        for _ in 0..<2000 { if condition() { return }; await Task.yield() }
        XCTFail("Async operation did not finish")
    }
    private enum ProbeError: Error { case failed }
    @MainActor private final class ProbeLink: PeerLink {
        var messages: [Message] = []
        var onSend: ((Message) async throws -> Void)?
        func send(_ payload: Data) async throws {
            let message = try MessageCodec.decode(payload); messages.append(message)
            try await onSend?(message)
        }
    }
    @MainActor private final class Transfers: MediaImportTransfers {
        struct Expected { let request: String; let transfer: String; let purpose: BrowserUploadPurpose }
        var expected: [Expected] = []; var cancelled: [String] = []; var cancelledExpected: [String] = []
        var lastActivity: Date?
        func expectBrowserUpload(requestId: String, transferId: String, fileName: String,
                                 sizeBytes: Int64, isDirectory: Bool, purpose: BrowserUploadPurpose) {
            expected.append(Expected(request: requestId, transfer: transferId, purpose: purpose))
        }
        func cancelExpectedBrowserUpload(transferId: String) { cancelledExpected.append(transferId) }
        func cancel(transferId: String) { cancelled.append(transferId) }
        func browserUploadLastActivity(transferId: String) -> Date? { lastActivity }
    }
    @MainActor private final class Photos: MediaImportPhotoLibrary {
        var hasAddAccess = true
        var accessError: SystemPhotoLibraryImportError? { .accessDenied }
        var failure = false; var suspend = false; var calls = 0
        var continuation: CheckedContinuation<Void, Never>?
        func importFile(at url: URL, fileName: String, mimeType: String) async throws {
            calls += 1
            if suspend { await withCheckedContinuation { continuation = $0 } }
            if failure { throw ProbeError.failed }
        }
    }
    @MainActor private final class Harness {
        let root: URL; let suite = "skein.qa.media." + UUID().uuidString
        let settings: MediaImportSettingsStore; let ledger: MediaImportLedger
        let transfers = Transfers(); let photos = Photos(); let primary = ProbeLink()
        var link: ProbeLink?; var peer: String? = "peer"; var time: TimeInterval = 10000
        lazy var coordinator = MediaImportCoordinator(settings: settings, ledger: ledger,
            transfers: transfers, photoLibrary: photos, currentLink: { [weak self] in self?.link },
            currentPeerID: { [weak self] in self?.peer }, now: { [unowned self] in Date(timeIntervalSince1970: time) },
            sleep: { _ in try await Task.sleep(nanoseconds: UInt64.max) })
        init() throws {
            root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
            try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
            settings = MediaImportSettingsStore(defaults: UserDefaults(suiteName: suite)!,
                defaultDirectory: root, photosStagingDirectory: root)
            settings.applyRemote(enabled: true, mode: .new, sinceMillis: 100)
            ledger = MediaImportLedger(url: root.appendingPathComponent("ledger.txt")); link = primary
        }
        func close() {
            coordinator.stop(); UserDefaults().removePersistentDomain(forName: suite)
            try? FileManager.default.removeItem(at: root)
        }
        func list(from source: ProbeLink? = nil) throws -> (id: String, offset: Int, limit: Int, since: Int64?) {
            guard case let .storageListRequest(id, directory, offset, limit, since) = (source ?? primary).messages.last else {
                throw ProbeError.failed
            }
            XCTAssertEqual(directory, "media:all"); return (id, offset, limit, since)
        }
        func download(from source: ProbeLink? = nil) throws -> (request: String, transfer: String, entry: String) {
            guard case let .storageDownloadRequest(request, transfer, entry, _, _) = (source ?? primary).messages.last else {
                throw ProbeError.failed
            }
            return (request, transfer, entry)
        }
        func response(_ id: String, offset: Int = 0, entries: [StorageEntry] = [], total: Int = 0) -> Message {
            .storageListResponse(requestId: id, directoryId: "media:all", parentDirectoryId: "",
                directoryName: "media", offset: offset, totalCount: total, entries: entries, error: nil)
        }
    }
}
