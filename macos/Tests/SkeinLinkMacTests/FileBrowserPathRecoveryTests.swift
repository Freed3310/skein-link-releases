import XCTest
@testable import SkeinLinkMac

@MainActor
final class FileBrowserPathRecoveryTests: XCTestCase {
    func testStaleDirectoryReplaysParentsAndReplacesIDsWithoutChangingSearch() throws {
        let store = try seed()
        store.searchQuery = "needle"
        let root = try recover(store)
        let volume = try reply(store, root, entries: [dir("new-volume", "Volume")])
        XCTAssertEqual(directory(volume), "new-volume")
        let folder = try reply(store, volume, entries: [dir("new-folder", "Folder")])
        XCTAssertEqual(directory(folder), "new-folder")
        XCTAssertTrue(store.isLoading)
        let file = StorageEntry(entryId: "file", name: "needle.txt", mimeType: "text/plain", sizeBytes: 3, modifiedAt: 0, isDirectory: false)
        XCTAssertNil(store.apply(response(folder, entries: [file])))
        XCTAssertEqual(store.locations.map(\.id), ["", "new-volume", "new-folder"])
        XCTAssertEqual(store.filteredEntries.map(\.entryId), ["file"])
        XCTAssertEqual(store.searchQuery, "needle")
        XCTAssertTrue(store.selectedEntryIDs.isEmpty)
        XCTAssertNil(store.error)
        XCTAssertFalse(store.isLoading)
        let back = try XCTUnwrap(store.backRequest())
        store.apply(response(back))
        XCTAssertEqual(directory(try XCTUnwrap(store.forwardRequest())), "new-folder")
        store.invalidatePendingRequests()
    }

    func testExactIDOnLaterPageBeatsSameNameAndCompletesOldTimers() throws {
        let store = try seed()
        let root = try recover(store)
        let ticket = store.requestTimeouts.register(requestID: try id(root))
        let next = try reply(store, root, entries: [dir("other", "Volume")], total: 251)
        XCTAssertEqual(directory(next), "")
        XCTAssertEqual(offset(next), 250)
        XCTAssertFalse(store.requestTimeouts.contains(ticket))
        let volume = try reply(store, next, entries: [dir("volume", "Renamed volume")], total: 251)
        XCTAssertEqual(directory(volume), "volume")
        let folder = try reply(store, volume, entries: [dir("folder", "Folder")])
        store.apply(response(folder))
        XCTAssertEqual(store.locations[1].name, "Renamed volume")
        XCTAssertEqual(store.requestTimeouts.pendingCount, 0)
    }

    func testMissingOrAmbiguousChildFallsBackToResolvedParent() throws {
        for children in [[], [dir("one", "Folder"), dir("two", "Folder")]] {
            let store = try seed()
            let root = try recover(store)
            let volume = try reply(store, root, entries: [dir("volume", "Volume")])
            let fallback = try reply(store, volume, entries: children)
            XCTAssertEqual(directory(fallback), "volume")
            store.apply(response(fallback, entries: children))
            XCTAssertEqual(store.locations.map(\.id), ["", "volume"])
            XCTAssertFalse(store.isLoading)
            XCTAssertNil(store.error)
        }
    }

    func testAccessDeniedAndSecondLossDoNotLoop() throws {
        let denied = try seed()
        let reload = try XCTUnwrap(denied.reloadRequest())
        XCTAssertNil(denied.apply(response(reload, error: "access_denied")))
        XCTAssertFalse(denied.isLoading)
        XCTAssertNotNil(denied.error)
        let store = try seed()
        let root = try recover(store)
        let volume = try reply(store, root, entries: [dir("volume", "Volume")])
        let folder = try reply(store, volume, entries: [dir("folder", "Folder")])
        XCTAssertNil(store.apply(response(folder, error: "entry_not_found")))
        XCTAssertFalse(store.isLoading)
        XCTAssertNotNil(store.error)
    }

    func testNewNavigationDisconnectAndTimeoutCancelRecovery() throws {
        for mode in 0..<3 {
            let store = try seed()
            store.dataConnectionChanged(true)
            let root = try recover(store)
            let old = try id(root)
            store.requestTimeouts.register(requestID: old)
            if mode == 0 {
                let current = store.initialRequest()
                XCTAssertNil(store.apply(response(root, entries: [dir("stale", "Volume")])))
                store.apply(response(current))
                XCTAssertEqual(store.currentLocation.id, "")
            } else {
                if mode == 1 { store.dataConnectionChanged(false) }
                else { store.failListRequest(requestID: old, "timeout") }
                XCTAssertNil(store.apply(response(root, entries: [dir("stale", "Volume")])))
            }
            XCTAssertEqual(store.requestTimeouts.pendingCount, 0)
            XCTAssertFalse(store.isLoading)
            XCTAssertFalse(store.locations.contains { $0.id == "stale" })
        }
    }

    func testEmptyIntermediatePageDoesNotAssumeNameCandidateIsUnique() throws {
        let store = try seed()
        let root = try recover(store)
        let page = try reply(store, root, entries: [dir("candidate", "Volume")], total: 501)
        let fallback = try reply(store, page, entries: [], total: 501)
        XCTAssertEqual(directory(fallback), "")
        store.apply(response(fallback))
        XCTAssertEqual(store.currentLocation.id, "")
        XCTAssertFalse(store.isLoading)
    }

    func testHistoryMoveReplacesRecoveredPathAndLaterRepliesCannotCommit() throws {
        let store = try seed()
        let back = try XCTUnwrap(store.backRequest())
        let root = try XCTUnwrap(store.apply(response(back, error: "entry_not_found")))
        let volume = try reply(store, root, entries: [dir("new-volume", "Volume")])
        store.apply(response(volume))
        XCTAssertEqual(store.currentLocation.id, "new-volume")
        let forward = try XCTUnwrap(store.forwardRequest())
        store.apply(response(forward))
        XCTAssertEqual(directory(try XCTUnwrap(store.backRequest())), "new-volume")
        store.invalidatePendingRequests()
        XCTAssertNil(store.apply(response(volume, entries: [dir("late", "Late")])))
        XCTAssertEqual(store.requestTimeouts.pendingCount, 0)
    }

    private func seed() throws -> FileBrowserStore {
        let store = FileBrowserStore()
        let volume = dir("volume", "Volume"), folder = dir("folder", "Folder")
        store.apply(response(store.initialRequest(), entries: [volume]))
        store.apply(response(try XCTUnwrap(store.openRequest(volume)), entries: [folder]))
        store.apply(response(try XCTUnwrap(store.openRequest(folder))))
        return store
    }

    private func recover(_ store: FileBrowserStore) throws -> Message {
        let stale = try XCTUnwrap(store.reloadRequest())
        let ticket = store.requestTimeouts.register(requestID: try id(stale))
        let root = try XCTUnwrap(store.apply(response(stale, error: "entry_not_found")))
        XCTAssertEqual(directory(root), "")
        XCTAssertFalse(store.requestTimeouts.contains(ticket))
        return root
    }

    private func reply(_ store: FileBrowserStore, _ request: Message, entries: [StorageEntry], total: Int? = nil) throws -> Message {
        try XCTUnwrap(store.apply(response(request, entries: entries, total: total)))
    }

    private func response(_ request: Message, entries: [StorageEntry] = [], total: Int? = nil, error: String? = nil) -> Message {
        guard case let .storageListRequest(id, directory, offset, _, _) = request else { fatalError("Expected list") }
        return .storageListResponse(requestId: id, directoryId: directory, parentDirectoryId: "", directoryName: "",
                                    offset: offset, totalCount: total ?? entries.count, entries: entries, error: error)
    }
    private func dir(_ id: String, _ name: String) -> StorageEntry {
        StorageEntry(entryId: id, name: name, mimeType: "application/x-directory", sizeBytes: 0, modifiedAt: 0, isDirectory: true)
    }
    private func id(_ request: Message) throws -> String {
        guard case let .storageListRequest(id, _, _, _, _) = request else { throw ProbeError.wrongRequest }
        return id
    }
    private func directory(_ request: Message) -> String {
        guard case let .storageListRequest(_, directory, _, _, _) = request else { return "not-list" }
        return directory
    }
    private func offset(_ request: Message) -> Int {
        guard case let .storageListRequest(_, _, offset, _, _) = request else { return -1 }
        return offset
    }
    private enum ProbeError: Error { case wrongRequest }
}
