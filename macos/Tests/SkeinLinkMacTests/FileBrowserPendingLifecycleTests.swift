import XCTest
@testable import SkeinLinkMac

@MainActor
final class FileBrowserPendingLifecycleTests: XCTestCase {
    func testOnlyAcceptedListResponseCompletesItsTimer() throws {
        let store = FileBrowserStore()
        let request = store.initialRequest()
        let id = try listID(request)
        let ticket = store.requestTimeouts.register(requestID: id)
        store.apply(response(id, offset: 250))
        XCTAssertTrue(store.requestTimeouts.contains(ticket))
        XCTAssertTrue(store.isLoading)
        store.apply(response(id))
        XCTAssertEqual(store.requestTimeouts.pendingCount, 0)
        XCTAssertFalse(store.isLoading)
    }

    func testSupersededListAndErrorClearTheirWaits() throws {
        let store = FileBrowserStore()
        let old = try listID(store.initialRequest())
        store.requestTimeouts.register(requestID: old)
        let new = try listID(store.initialRequest())
        XCTAssertEqual(store.requestTimeouts.pendingCount, 0)
        store.requestTimeouts.register(requestID: new)
        store.apply(response(old, error: "stale"))
        XCTAssertEqual(store.requestTimeouts.pendingCount, 1)
        store.apply(response(new, error: "access_denied"))
        XCTAssertEqual(store.requestTimeouts.pendingCount, 0)
        XCTAssertNotNil(store.error)
    }

    func testSidebarResponseCompletesOnlySidebarWait() throws {
        let store = FileBrowserStore()
        let root = try listID(store.initialRequest())
        store.apply(response(root, entries: [entry("volume", directory: true)]))
        let sidebar = try listID(XCTUnwrap(store.sidebarPreloadRequest()))
        store.requestTimeouts.register(requestID: sidebar)
        let foreground = try listID(store.initialRequest())
        let current = store.requestTimeouts.register(requestID: foreground)
        store.apply(response(sidebar))
        XCTAssertTrue(store.requestTimeouts.contains(current))
        XCTAssertEqual(store.requestTimeouts.pendingCount, 1)
        store.invalidatePendingRequests()
    }

    func testThumbnailNeedsMatchingEntryAndReloadCancelsOtherThumbnailWaits() throws {
        let store = FileBrowserStore()
        let first = entry("image-a")
        let second = entry("image-b")
        let root = try listID(store.initialRequest())
        store.apply(response(root, entries: [first, second]))
        guard case let .storageThumbnailRequest(a, _, _) = store.thumbnailRequest(for: first),
              case let .storageThumbnailRequest(b, _, _) = store.thumbnailRequest(for: second) else {
            return XCTFail("Expected thumbnail requests")
        }
        let ticketA = store.requestTimeouts.register(requestID: a)
        store.requestTimeouts.register(requestID: b)
        store.applyThumbnail(.storageThumbnailResult(requestId: a, entryId: "wrong", imageData: Data(), mimeType: "", error: nil))
        XCTAssertTrue(store.requestTimeouts.contains(ticketA))
        store.applyThumbnail(.storageThumbnailResult(requestId: a, entryId: first.entryId, imageData: Data(), mimeType: "", error: nil))
        XCTAssertFalse(store.requestTimeouts.contains(ticketA))
        XCTAssertEqual(store.requestTimeouts.pendingCount, 1)
        XCTAssertNotNil(store.reloadRequest())
        XCTAssertEqual(store.requestTimeouts.pendingCount, 0)
        store.invalidatePendingRequests()
    }

    func testMutationSuccessAndFailureCompleteWaitAndDoNotLetStaleResultFinishNext() throws {
        let store = FileBrowserStore()
        let file = entry("file")
        let root = try listID(store.initialRequest())
        store.apply(response(root, entries: [file]))
        store.select(file)
        guard case let .storageMutationRequest(id, _, _, _, _) = store.renameRequest(to: "renamed") else {
            return XCTFail("Expected mutation")
        }
        store.requestTimeouts.register(requestID: id)
        XCTAssertNotNil(store.applyMutation(.storageMutationResult(requestId: id, success: true, error: nil)))
        XCTAssertFalse(store.isMutating)
        XCTAssertEqual(store.requestTimeouts.pendingCount, 0)
        let reload = try listID(store.initialRequest())
        store.apply(response(reload, entries: [file]))
        store.select(file)
        guard case let .storageMutationRequest(next, _, _, _, _) = store.renameRequest(to: "again") else {
            return XCTFail("Expected next mutation")
        }
        let ticket = store.requestTimeouts.register(requestID: next)
        store.applyMutation(.storageMutationResult(requestId: id, success: false, error: "stale"))
        XCTAssertTrue(store.requestTimeouts.contains(ticket))
        store.applyMutation(.storageMutationResult(requestId: next, success: false, error: "access_denied"))
        XCTAssertEqual(store.requestTimeouts.pendingCount, 0)
        XCTAssertFalse(store.isMutating)
        XCTAssertNotNil(store.error)
    }

    func testClosingOneClientKeepsWaitButClosingLastResetsPendingState() async throws {
        let store = FileBrowserStore()
        let window = UUID(), panel = UUID()
        store.browserClientOpened(window)
        store.browserClientOpened(panel)
        let id = try listID(store.initialRequest())
        let ticket = store.requestTimeouts.register(requestID: id)
        store.browserClientClosed(window)
        XCTAssertTrue(store.requestTimeouts.contains(ticket))
        XCTAssertTrue(store.isLoading)
        store.browserClientClosed(panel)
        for _ in 0..<30 { await Task.yield() }
        XCTAssertEqual(store.requestTimeouts.pendingCount, 0)
        XCTAssertFalse(store.isLoading)
        store.apply(response(id, entries: [entry("late")]))
        XCTAssertTrue(store.entries.isEmpty)
        XCTAssertNil(store.error)
        XCTAssertNotNil(store.reloadRequest())
    }

    func testClientHandoffDoesNotCancelRequestStartedByNewView() async throws {
        let store = FileBrowserStore()
        let previous = UUID(), next = UUID()
        store.browserClientOpened(previous)
        let id = try listID(store.initialRequest())
        let ticket = store.requestTimeouts.register(requestID: id)
        store.browserClientClosed(previous)
        store.browserClientOpened(next)
        for _ in 0..<30 { await Task.yield() }
        XCTAssertTrue(store.requestTimeouts.contains(ticket))
        XCTAssertTrue(store.isLoading)
        store.invalidatePendingRequests()
    }

    func testAvailableTransportHandoffKeepsWaitAndFullDisconnectCancelsIt() throws {
        let store = FileBrowserStore()
        store.dataConnectionChanged(true)
        let id = try listID(store.initialRequest())
        let ticket = store.requestTimeouts.register(requestID: id)
        store.dataConnectionChanged(true)
        XCTAssertTrue(store.requestTimeouts.contains(ticket))
        store.dataConnectionChanged(false)
        XCTAssertFalse(store.requestTimeouts.contains(ticket))
        XCTAssertFalse(store.isLoading)
        XCTAssertNotNil(store.error)
        store.dataConnectionChanged(true)
        let nextID = try listID(store.initialRequest())
        let next = store.requestTimeouts.register(requestID: nextID)
        store.apply(response(id, entries: [entry("stale")]))
        XCTAssertTrue(store.requestTimeouts.contains(next))
        XCTAssertNil(store.error)
        store.apply(response(nextID))
        XCTAssertEqual(store.requestTimeouts.pendingCount, 0)
    }

    func testSessionInvalidationResetsMutationAndRejectsLateResponse() throws {
        let store = FileBrowserStore()
        let file = entry("file")
        let id = try listID(store.initialRequest())
        store.apply(response(id, entries: [file]))
        store.select(file)
        guard case let .storageMutationRequest(mutation, _, _, _, _) = store.deleteRequest() else {
            return XCTFail("Expected delete")
        }
        let old = store.requestTimeouts.register(requestID: mutation)
        store.invalidatePendingRequests()
        XCTAssertFalse(store.requestTimeouts.contains(old))
        XCTAssertFalse(store.isMutating)
        XCTAssertNil(store.applyMutation(.storageMutationResult(requestId: mutation, success: true, error: nil)))
        XCTAssertNotNil(store.deleteRequest())
    }

    private func listID(_ request: Message) throws -> String {
        guard case let .storageListRequest(id, _, _, _, _) = request else { throw ProbeError.wrongRequest }
        return id
    }

    private func response(_ id: String, offset: Int = 0, entries: [StorageEntry] = [], error: String? = nil) -> Message {
        .storageListResponse(requestId: id, directoryId: "", parentDirectoryId: "", directoryName: "Storage",
                             offset: offset, totalCount: entries.count, entries: entries, error: error)
    }

    private func entry(_ id: String, directory: Bool = false) -> StorageEntry {
        StorageEntry(entryId: id, name: id, mimeType: directory ? "application/x-directory" : "image/png",
                     sizeBytes: 1, modifiedAt: 1, isDirectory: directory)
    }

    private enum ProbeError: Error { case wrongRequest }
}
