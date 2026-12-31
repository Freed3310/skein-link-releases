import XCTest
@testable import SkeinLinkMac

@MainActor
final class FileBrowserOrderingTests: XCTestCase {
    func testPagedOrderingMatchesPreviousPipelineForAllSortsWhileSearching() throws {
        for field in FileBrowserSortField.allCases {
            for ascending in [true, false] {
                let store = FileBrowserStore()
                if field != .name { store.setSort(field) }
                if !ascending { store.setSort(field) }
                var request = store.initialRequest()
                let values = (0..<753).map { index in
                    entry(index, name: ["photo-10", "photo-2", "Фото-3", "Été", "ete", "PHOTO-2"][index % 6],
                          directory: index % 11 == 0)
                }
                var loaded: [StorageEntry] = []
                for offset in stride(from: 0, to: values.count, by: 250) {
                    let page = Array(values[offset..<min(offset + 250, values.count)])
                    loaded += page
                    let next = try apply(store, request, page: page, total: values.count)
                    XCTAssertEqual(store.entries, loaded, "Raw arrival order must stay unchanged")
                    for query in ["", " PHoto- ", "фото", "é", "missing"] {
                        store.searchQuery = query
                        XCTAssertEqual(store.filteredEntries, previousPipeline(loaded, store: store))
                    }
                    store.searchQuery = ""
                    if offset == 0 { store.select(page[0]) }
                    XCTAssertEqual(store.selectedEntryIDs, [values[0].entryId])
                    if loaded.count < values.count {
                        request = try XCTUnwrap(next ?? store.nextPageRequest())
                    }
                }
                store.searchQuery = ""
                XCTAssertTrue(store.filteredEntries.prefix(while: \.isDirectory).count > 0)
                let first = try XCTUnwrap(store.filteredEntries.first)
                let last = try XCTUnwrap(store.filteredEntries.last)
                store.select(first)
                store.select(last, modifiers: .shift)
                XCTAssertEqual(store.selectedEntryIDs.count, values.count)
            }
        }
    }

    func testEqualKeysRetainArrivalOrderAcrossPagesAndSortChanges() throws {
        let store = FileBrowserStore()
        let values = (0..<253).map { entry($0, name: "same", uniform: true) }
        _ = try apply(store, store.initialRequest(), page: Array(values.prefix(250)), total: values.count)
        let next = try XCTUnwrap(store.nextPageRequest())
        store.setSort(.size)
        store.searchQuery = "same"
        _ = try apply(store, next, page: Array(values.suffix(3)), total: values.count)
        for field in FileBrowserSortField.allCases {
            store.setSort(field)
            XCTAssertEqual(store.filteredEntries, values)
            store.setSort(field)
            XCTAssertEqual(store.filteredEntries, values)
        }
    }

    func testNavigationReloadErrorsAndStalePagesKeepTheCorrectSnapshot() throws {
        let store = FileBrowserStore()
        let folder = entry(900, name: "Folder", directory: true)
        _ = try apply(store, store.initialRequest(), page: [folder], total: 1)
        let firstRequest = try XCTUnwrap(store.openRequest(folder))
        let values = (0..<251).map { entry($0, name: "photo-\(250 - $0)") }
        _ = try apply(store, firstRequest, page: Array(values.prefix(250)), total: values.count)
        let pageRequest = try XCTUnwrap(store.nextPageRequest())
        store.setSort(.name)
        store.searchQuery = "photo-2"
        _ = try apply(store, pageRequest, page: [values[250]], total: values.count)
        XCTAssertEqual(store.filteredEntries, previousPipeline(values, store: store))
        let reload = try XCTUnwrap(store.reloadRequest())
        let replacement = entry(999, name: "photo-20-new")
        _ = try apply(store, reload, page: [replacement], total: 1)
        _ = try apply(store, pageRequest, page: [entry(888, name: "stale")], total: 500)
        XCTAssertEqual(store.filteredEntries, [replacement])
        let back = try XCTUnwrap(store.backRequest())
        _ = try apply(store, back, page: [], total: 0, error: "access_denied")
        XCTAssertEqual(store.filteredEntries, [replacement], "A failed navigation keeps the visible folder")
        let successfulBack = try XCTUnwrap(store.backRequest())
        _ = try apply(store, successfulBack, page: [folder], total: 1)
        store.searchQuery = ""
        XCTAssertEqual(store.filteredEntries, [folder])
        let emptyReload = try XCTUnwrap(store.reloadRequest())
        _ = try apply(store, emptyReload, page: [], total: 0)
        XCTAssertTrue(store.filteredEntries.isEmpty)
    }

    func testMediaPagesKeepNewestFirstAcrossSearchKindAndColumnSortChanges() throws {
        let store = FileBrowserStore()
        let library = StorageEntry(entryId: "media:all", name: "Photos", mimeType: "application/x-directory",
                                   sizeBytes: 0, modifiedAt: 0, isDirectory: true)
        _ = try apply(store, store.initialRequest(), page: [library], total: 1)
        let values = (0..<253).map { entry($0, name: "photo-\(252 - $0)") }
        _ = try apply(store, XCTUnwrap(store.openRequest(library)), page: Array(values.prefix(250)), total: values.count)
        let next = try XCTUnwrap(store.nextPageRequest())
        store.mediaKind = .videos
        store.setSort(.size)
        store.setSort(.size)
        store.searchQuery = "photo-"
        _ = try apply(store, next, page: Array(values.suffix(3)), total: values.count)
        for kind in MediaKind.allCases {
            store.mediaKind = kind
            for query in ["photo-2", "", "missing"] {
                store.searchQuery = query
                XCTAssertEqual(store.filteredEntries, previousPipeline(values, store: store))
            }
        }
    }

    private func entry(_ index: Int, name: String, directory: Bool = false, uniform: Bool = false) -> StorageEntry {
        StorageEntry(entryId: "entry-\(index)", name: name,
                     mimeType: directory ? "application/x-directory" : (index % 2 == 0 ? "image/jpeg" : "video/mp4"),
                     sizeBytes: uniform ? 42 : Int64(index % 5), modifiedAt: uniform ? 42 : Int64(index % 7),
                     isDirectory: directory, takenAt: uniform ? 0 : Int64(index % 3))
    }

    private func apply(_ store: FileBrowserStore, _ request: Message, page: [StorageEntry], total: Int,
                       error: String? = nil) throws -> Message? {
        guard case let .storageListRequest(id, directory, offset, _, _) = request else {
            throw NSError(domain: "Expected list request", code: 1)
        }
        return store.apply(.storageListResponse(requestId: id, directoryId: directory, parentDirectoryId: "",
                                               directoryName: "", offset: offset, totalCount: total, entries: page, error: error))
    }

    private func previousPipeline(_ entries: [StorageEntry], store: FileBrowserStore) -> [StorageEntry] {
        let query = store.searchQuery.trimmingCharacters(in: .whitespacesAndNewlines)
        return entries.filter { entry in
            guard query.isEmpty || entry.name.localizedCaseInsensitiveContains(query) else { return false }
            guard store.isMediaDirectory, !store.isAlbumDirectory else { return true }
            switch store.mediaKind {
            case .all: return !entry.isDirectory
            case .photos: return !entry.isDirectory && entry.mimeType.hasPrefix("image/")
            case .videos: return !entry.isDirectory && entry.mimeType.hasPrefix("video/")
            case .albums: return entry.isDirectory
            }
        }.sorted { lhs, rhs in
            if lhs.isDirectory != rhs.isDirectory { return lhs.isDirectory }
            if store.isMediaDirectory {
                return lhs.captureDate == rhs.captureDate
                    ? lhs.name.localizedStandardCompare(rhs.name) == .orderedAscending : lhs.captureDate > rhs.captureDate
            }
            let result: ComparisonResult
            switch store.sortField {
            case .name: result = lhs.name.localizedStandardCompare(rhs.name)
            case .size: result = lhs.sizeBytes == rhs.sizeBytes ? lhs.name.localizedStandardCompare(rhs.name)
                : (lhs.sizeBytes < rhs.sizeBytes ? .orderedAscending : .orderedDescending)
            case .modified: result = lhs.modifiedAt == rhs.modifiedAt ? lhs.name.localizedStandardCompare(rhs.name)
                : (lhs.modifiedAt < rhs.modifiedAt ? .orderedAscending : .orderedDescending)
            }
            return store.sortAscending ? result == .orderedAscending : result == .orderedDescending
        }
    }
}
