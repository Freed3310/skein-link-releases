import XCTest
@testable import SkeinLinkMac

@MainActor
final class FileBrowserCoordinatorTests: XCTestCase {
    func testUnavailableListFailsWithoutLeavingPendingState() {
        let h = Harness()
        h.link = nil
        h.coordinator.loadFileBrowserRoot()
        XCTAssertFalse(h.store.isLoading)
        XCTAssertNotNil(h.store.error)
        XCTAssertEqual(h.store.requestTimeouts.pendingCount, 0)
    }

    func testImmediateResponseCompletesRequestBeforeTimerCanArm() async {
        let h = Harness()
        h.primary.onSend = { message in
            guard case let .storageListRequest(id, _, _, _, _) = message else { return }
            h.coordinator.handle(self.response(id))
        }
        h.coordinator.loadFileBrowserRoot()
        await drain()
        XCTAssertEqual(h.primary.messages.count, 1)
        XCTAssertFalse(h.store.isLoading)
        XCTAssertEqual(h.store.requestTimeouts.pendingCount, 0)
        XCTAssertEqual(h.store.requestTimeouts.timerCount, 0)
    }

    func testEachNewRequestUsesCurrentLinkButQueuedSendKeepsItsCapturedLink() async throws {
        let h = Harness()
        h.coordinator.loadFileBrowserRoot()
        let second = ProbeLink()
        h.link = second
        await drain()
        XCTAssertEqual(h.primary.messages.count, 1)
        XCTAssertTrue(second.messages.isEmpty)
        h.coordinator.invalidatePendingRequests()
        h.coordinator.loadFileBrowserRoot()
        await drain()
        XCTAssertEqual(second.messages.count, 1)
        h.coordinator.invalidatePendingRequests()
    }

    func testDisconnectAndLateSendErrorCannotFailNewSessionRequest() async throws {
        let h = Harness()
        let gate = Gate()
        h.coordinator.dataConnectionChanged(true)
        h.primary.onSend = { _ in try await gate.wait(1); throw ProbeError.failed }
        h.coordinator.loadFileBrowserRoot()
        await until { gate.durations.count == 1 }
        h.coordinator.dataConnectionChanged(false)
        XCTAssertEqual(h.store.requestTimeouts.pendingCount, 0)
        let nextLink = ProbeLink()
        h.link = nextLink
        h.coordinator.dataConnectionChanged(true)
        h.coordinator.loadFileBrowserRoot()
        await drain()
        let current = try listID(XCTUnwrap(nextLink.messages.last))
        gate.release()
        await drain()
        XCTAssertTrue(h.store.isLoading)
        XCTAssertNil(h.store.error)
        XCTAssertEqual(h.store.requestTimeouts.pendingCount, 1)
        h.coordinator.handle(response(current))
        XCTAssertFalse(h.store.isLoading)
        XCTAssertEqual(h.store.requestTimeouts.pendingCount, 0)
    }

    func testSearchPaginationKeepsOffsetOrderAndRejectsStaleResponse() async throws {
        let h = Harness()
        try seed(h)
        h.store.searchQuery = "needle"
        h.coordinator.reloadFileBrowser()
        await drain()
        let first = try listID(XCTUnwrap(h.primary.messages.first))
        h.coordinator.handle(response("stale", entries: [entry("wrong")]))
        XCTAssertTrue(h.store.entries.isEmpty)
        h.coordinator.handle(response(first, entries: [entry("needle")], total: 251))
        await drain()
        guard case let .storageListRequest(next, _, offset, _, _) = h.primary.messages.last else {
            return XCTFail("Expected next page")
        }
        XCTAssertEqual(offset, 250)
        h.coordinator.handle(response(next, offset: 250, entries: [], total: 250))
        h.coordinator.invalidatePendingRequests()
    }

    func testMutationResponseReloadsAndCompletesTimer() async throws {
        let h = Harness()
        try seed(h, entries: [entry("file")])
        h.store.select(h.store.entries[0])
        h.coordinator.renameFileBrowserSelection(to: "renamed")
        await drain()
        guard case let .storageMutationRequest(id, action, entries, _, name) = h.primary.messages.last else {
            return XCTFail("Expected rename")
        }
        XCTAssertEqual(action, "rename")
        XCTAssertEqual(entries, ["file"])
        XCTAssertEqual(name, "renamed")
        h.coordinator.handle(.storageMutationResult(requestId: "stale", success: true, error: nil))
        XCTAssertTrue(h.store.isMutating)
        h.coordinator.handle(.storageMutationResult(requestId: id, success: true, error: nil))
        await drain()
        XCTAssertFalse(h.store.isMutating)
        let reload = try listID(XCTUnwrap(h.primary.messages.last))
        h.coordinator.handle(response(reload))
        XCTAssertEqual(h.store.requestTimeouts.pendingCount, 0)
    }

    func testThumbnailSendFailuresDrainQueuedRequestsWithoutLeakingTimers() async throws {
        let h = Harness()
        let images = (0..<9).map { entry("image-\($0)", image: true) }
        try seed(h, entries: images)
        h.primary.onSend = { _ in throw ProbeError.failed }
        images.forEach { h.coordinator.requestFileBrowserThumbnail($0) }
        await until { h.primary.messages.count == 9 && h.store.requestTimeouts.pendingCount == 0 }
        XCTAssertEqual(h.store.requestTimeouts.timerCount, 0)
        XCTAssertTrue(h.store.thumbnails.isEmpty)
    }

    func testDownloadRegistersDataPlaneExpectationBeforeControlSendAndCleansUpOnFailure() async throws {
        let h = Harness()
        let file = entry("file")
        try seed(h, entries: [file])
        h.primary.onSend = { message in
            guard case let .storageDownloadRequest(_, transfer, id, preview, silent) = message else { return }
            XCTAssertEqual(h.transfers.expected.last?.transfer, transfer)
            XCTAssertEqual(h.transfers.expected.last?.purpose, .download)
            XCTAssertEqual(id, file.entryId)
            XCTAssertFalse(preview)
            XCTAssertFalse(silent)
            throw ProbeError.failed
        }
        h.coordinator.downloadFileBrowserEntry(file)
        await drain()
        XCTAssertEqual(h.transfers.cancelled, h.transfers.expected.map(\.transfer))
        XCTAssertTrue(h.store.activeDownloadTransferIDs.isEmpty)
        XCTAssertNotNil(h.store.error)
    }

    func testDownloadFailureResponseCancelsOnlyItsExpectedTransfer() async throws {
        let h = Harness()
        let file = entry("file")
        try seed(h, entries: [file])
        h.coordinator.downloadFileBrowserEntry(file)
        await drain()
        let upload = try XCTUnwrap(h.transfers.expected.last)
        h.coordinator.handle(.storageDownloadResult(requestId: upload.request, transferId: upload.transfer,
                                                     success: false, error: "access_denied"))
        XCTAssertEqual(h.transfers.cancelled, [upload.transfer])
        XCTAssertTrue(h.store.activeDownloadTransferIDs.isEmpty)
    }

    func testPreviewUsesSixtySecondWaitAndLateTimeoutDoesNotReplaceSuccessfulPreview() async throws {
        let h = Harness()
        let file = entry("file")
        try seed(h, entries: [file])
        h.coordinator.previewFileBrowserEntry(file)
        await until { h.gate.durations.count == 1 }
        XCTAssertEqual(h.gate.durations, [60_000_000_000])
        let expected = try XCTUnwrap(h.transfers.expected.last)
        XCTAssertEqual(expected.purpose, .preview)
        let url = URL(fileURLWithPath: "/tmp/point8-own-preview/file.txt")
        h.coordinator.previewReady(transferID: expected.transfer, url: url)
        XCTAssertEqual(h.previews, [url])
        XCTAssertFalse(h.store.isPreviewLoading)
        h.gate.release()
        await drain()
        XCTAssertNil(h.store.error)
    }

    func testPreviewTimeoutCancelsExpectedUploadAndShowsError() async throws {
        let h = Harness()
        try seed(h, entries: [entry("file")])
        h.coordinator.previewFileBrowserEntry(h.store.entries[0])
        await until { h.gate.durations.count == 1 }
        let expected = try XCTUnwrap(h.transfers.expected.last)
        h.gate.release()
        await drain()
        XCTAssertEqual(h.transfers.cancelled, [expected.transfer])
        XCTAssertFalse(h.store.isPreviewLoading)
        XCTAssertNotNil(h.store.error)
    }

    func testUploadBindsCurrentDirectoryAndPreservesOfferDefaults() async throws {
        let h = Harness()
        try seed(h)
        h.coordinator.uploadFilesToCurrentBrowserDirectory([
            URL(string: "https://example.com/ignored")!, URL(fileURLWithPath: "/tmp/point8-own-upload.txt"),
        ])
        await drain()
        XCTAssertEqual(h.transfers.offered.count, 1)
        XCTAssertEqual(h.transfers.boundDirectories, ["dir"])
        guard case let .storageUploadRequest(_, transfer, directory, _, _, _, _, _) = h.primary.messages.last else {
            return XCTFail("Expected storage upload")
        }
        XCTAssertEqual(transfer, "offered")
        XCTAssertEqual(directory, "dir")
        h.coordinator.handle(.storageUploadResult(requestId: "upload", transferId: transfer, success: true, error: nil))
        await drain()
        XCTAssertEqual(h.transfers.results, [transfer])
        XCTAssertNotNil(h.primary.messages.last.flatMap { if case .storageListRequest = $0 { return true }; return nil })
        h.coordinator.invalidatePendingRequests()
    }

    func testOfferBindAndSendFailuresOnlyFailAnOfferThatWasPrepared() async throws {
        for stage in ["offer", "bind", "send"] {
            let h = Harness()
            try seed(h)
            h.transfers.failingStage = stage
            if stage == "send" { h.primary.onSend = { _ in throw ProbeError.failed } }
            h.coordinator.uploadFilesToCurrentBrowserDirectory([URL(fileURLWithPath: "/tmp/point8-own-upload.txt")])
            await until { h.store.error != nil }
            XCTAssertEqual(h.transfers.failedOffers.count, stage == "offer" ? 0 : 1)
        }
    }

    func testUnknownMessagesAreNotConsumedAndFailureDoesNotReloadBrowser() async throws {
        let h = Harness()
        XCTAssertFalse(h.coordinator.handle(.unpair))
        h.coordinator.handle(.storageUploadResult(requestId: "upload", transferId: "failed", success: false, error: "no"))
        await drain()
        XCTAssertEqual(h.transfers.results, ["failed"])
        XCTAssertTrue(h.primary.messages.isEmpty)
    }

    func testBulkReconnectReloadsOnlyOpenBrowserAndDoesNotRepeatOnTransportHandoff() async throws {
        let h = Harness()
        try seed(h)
        h.coordinator.dataConnectionChanged(true)
        await drain()
        XCTAssertTrue(h.primary.messages.isEmpty, "Closed browser must stay idle")
        h.coordinator.dataConnectionChanged(false)
        h.store.browserClientOpened(UUID())
        h.coordinator.dataConnectionChanged(true)
        await drain()
        XCTAssertEqual(h.primary.messages.count, 1)
        h.coordinator.dataConnectionChanged(true)
        await drain()
        XCTAssertEqual(h.primary.messages.count, 1)
        h.coordinator.invalidatePendingRequests()
        h.coordinator.dataConnectionChanged(false)
        h.link = nil // The server supplies no bulk link for BLE-only sessions.
        h.coordinator.dataConnectionChanged(true)
        await drain()
        XCTAssertEqual(h.primary.messages.count, 1)
        XCTAssertFalse(h.store.isLoading)
    }

    private func seed(_ h: Harness, entries: [StorageEntry] = []) throws {
        let root = try listID(h.store.initialRequest())
        h.store.apply(response(root))
        let open = try XCTUnwrap(h.store.openRequest(entry("dir", directory: true)))
        h.store.apply(response(try listID(open), entries: entries))
    }

    private func listID(_ message: Message) throws -> String {
        guard case let .storageListRequest(id, _, _, _, _) = message else { throw ProbeError.failed }
        return id
    }

    private func response(_ id: String, offset: Int = 0, entries: [StorageEntry] = [], total: Int? = nil) -> Message {
        .storageListResponse(requestId: id, directoryId: "dir", parentDirectoryId: "", directoryName: "dir",
                             offset: offset, totalCount: total ?? entries.count, entries: entries, error: nil)
    }

    private func entry(_ id: String, directory: Bool = false, image: Bool = false) -> StorageEntry {
        StorageEntry(entryId: id, name: id, mimeType: image ? "image/png" : "text/plain",
                     sizeBytes: 7, modifiedAt: 1, isDirectory: directory)
    }

    private func drain() async { for _ in 0..<50 { await Task.yield() } }
    private func until(_ condition: () -> Bool, file: StaticString = #filePath, line: UInt = #line) async {
        for _ in 0..<2000 { if condition() { return }; await Task.yield() }
        XCTFail("Async operation did not finish", file: file, line: line)
    }

    private enum ProbeError: Error { case failed }
    @MainActor
    private final class Gate {
        var durations: [UInt64] = []
        private var continuation: CheckedContinuation<Void, Error>?
        func wait(_ duration: UInt64) async throws {
            durations.append(duration)
            try await withCheckedThrowingContinuation { continuation = $0 }
        }
        func release() { continuation?.resume(); continuation = nil }
    }

    @MainActor
    private final class ProbeLink: PeerLink {
        var messages: [Message] = []
        var onSend: ((Message) async throws -> Void)?
        func send(_ payload: Data) async throws {
            let message = try MessageCodec.decode(payload)
            messages.append(message)
            try await onSend?(message)
        }
    }

    @MainActor
    private final class Harness {
        let store = FileBrowserStore()
        let transfers = ProbeTransfers()
        let primary = ProbeLink()
        let gate = Gate()
        var link: ProbeLink?
        var previews: [URL] = []
        lazy var coordinator = FileBrowserCoordinator(
            store: store, transfers: transfers, currentLink: { [weak self] in self?.link },
            peerName: { "QA phone" }, onPreviewReady: { [weak self] in self?.previews.append($0) },
            previewSleep: { [gate] in try await gate.wait($0) }
        )
        init() { link = primary }
    }

    private final class ProbeTransfers: FileBrowserTransfers {
        struct Expected { let request: String; let transfer: String; let purpose: BrowserUploadPurpose }
        var expected: [Expected] = []
        var cancelled: [String] = []
        var offered: [URL] = []
        var boundDirectories: [String] = []
        var results: [String] = []
        var failedOffers: [Message] = []
        var failingStage: String?
        func expectBrowserUpload(requestId: String, transferId: String, fileName: String,
                                 sizeBytes: Int64, isDirectory: Bool, purpose: BrowserUploadPurpose) {
            expected.append(Expected(request: requestId, transfer: transferId, purpose: purpose))
        }
        func cancelExpectedBrowserUpload(transferId: String) { cancelled.append(transferId) }
        func offer(fileURL: URL, peerName: String, peerId: String?, mimeTypeOverride: String?,
                   recordsHistory: Bool) async throws -> Message {
            XCTAssertEqual(peerName, "QA phone")
            XCTAssertNil(peerId)
            XCTAssertNil(mimeTypeOverride)
            XCTAssertTrue(recordsHistory)
            if failingStage == "offer" { throw ProbeError.failed }
            offered.append(fileURL)
            return .fileOffer(transferId: "offered", fileName: fileURL.lastPathComponent,
                              mimeType: "text/plain", sizeBytes: 7, downloadToken: "own-token", serverPort: 53101)
        }
        func bindStorageUpload(transferId: String, requestId: String, destinationDirectoryId: String) throws -> Message {
            if failingStage == "bind" { throw ProbeError.failed }
            boundDirectories.append(destinationDirectoryId)
            return .storageUploadRequest(requestId: requestId, transferId: transferId,
                                         destinationDirectoryId: destinationDirectoryId, fileName: "own.txt",
                                         mimeType: "text/plain", sizeBytes: 7, downloadToken: "own-token", serverPort: 53101)
        }
        func failOffer(_ message: Message, error: String) { failedOffers.append(message) }
        func applyResult(transferId: String, success: Bool, error: String?) { results.append(transferId) }
    }
}
