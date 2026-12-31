import AppKit
import Combine
import Foundation

struct FileBrowserLocation: Equatable, Identifiable {
    let id: String
    let name: String
}

enum FileBrowserSortField: String, CaseIterable {
    case name
    case size
    case modified
}

private let fileBrowserPageSize = 250
private let fileBrowserThumbnailConcurrency = 8

@MainActor
final class FileBrowserStore: ObservableObject {
    @Published private(set) var entries: [StorageEntry] = []
    @Published private(set) var rootEntries: [StorageEntry] = []
    @Published private(set) var shortcutEntries: [StorageEntry] = []
    @Published private(set) var selectedEntryIDs: Set<String> = []
    @Published var searchQuery = "" {
        didSet {
            if searchQuery != oldValue { refreshFilteredEntries() }
        }
    }
    @Published private(set) var filteredEntries: [StorageEntry] = []
    @Published private(set) var locations = [FileBrowserLocation(id: "", name: String(localized: "Storage"))]
    @Published private(set) var totalCount = 0
    @Published private(set) var isLoading = false
    @Published private(set) var error: String?
    @Published private(set) var activeDownloadTransferIDs: Set<String> = []
    @Published private(set) var lastDownloadedName: String?
    @Published private(set) var sortField: FileBrowserSortField = .name
    @Published private(set) var sortAscending = true
    private(set) var thumbnails: [String: NSImage] = [:]
    @Published private(set) var copiedEntryIDs: [String] = []
    @Published private(set) var isMutating = false
    @Published private(set) var isPreviewLoading = false
    @Published var mediaKind: MediaKind = .all {
        didSet {
            if mediaKind != oldValue { refreshFilteredEntries() }
        }
    }

    private var history = [[FileBrowserLocation(id: "", name: String(localized: "Storage"))]]
    private var historyIndex = 0
    private var sortedEntries: [StorageEntry] = []
    let requestTimeouts = FileBrowserRequestTimeouts()
    private var browserClients = Set<UUID>()
    private var browserClientGeneration: UInt64 = 0
    private var hasDataConnection = false
    private var pendingListRequestID: String? {
        didSet { if let oldValue, oldValue != pendingListRequestID { requestTimeouts.finish(requestID: oldValue) } }
    }
    private var pendingSidebarListRequestID: String? {
        didSet { if let oldValue, oldValue != pendingSidebarListRequestID { requestTimeouts.finish(requestID: oldValue) } }
    }
    private var shortcutRootEntry: StorageEntry?
    private var didStartSidebarPreload = false
    private var pendingPhotoOpen = false
    private var pendingAlbumsOpen = false
    private var pendingPath: [FileBrowserLocation]?
    private var pendingHistoryAction: HistoryAction?
    private var pathRecovery: FileBrowserPathRecovery?
    private var recoveryHistoryAction: HistoryAction?
    private var didRecoverPath = false
    private var pendingListOffset = 0
    private var pendingListLimit = fileBrowserPageSize
    private var nextPageOffset = 0
    private var pendingDownloadNames: [String: String] = [:]
    private var lastSelectedEntryID: String?
    private var pendingThumbnailRequests: [String: String] = [:] {
        didSet {
            for id in oldValue.keys where pendingThumbnailRequests[id] == nil {
                requestTimeouts.finish(requestID: id)
            }
        }
    }
    private var queuedThumbnails: [StorageEntry] = []
    private var didRecoverThumbnailIndex = false
    private var thumbnailOrder: [String] = []
    private var thumbnailStates: [String: WeakFileBrowserThumbnail] = [:]
    private var pendingMutationRequestID: String? {
        didSet { if let oldValue, oldValue != pendingMutationRequestID { requestTimeouts.finish(requestID: oldValue) } }
    }
    private var pendingPreviewRequestID: String?
    private var pendingPreviewTransferID: String?

    func browserClientOpened(_ id: UUID) {
        browserClientGeneration &+= 1
        browserClients.insert(id)
    }

    func browserClientClosed(_ id: UUID) {
        guard browserClients.remove(id) != nil else { return }
        browserClientGeneration &+= 1
        let generation = browserClientGeneration
        guard browserClients.isEmpty else { return }
        Task { [weak self] in
            await Task.yield()
            guard let self, self.browserClients.isEmpty, self.browserClientGeneration == generation else { return }
            self.invalidatePendingRequests()
        }
    }

    func dataConnectionChanged(_ available: Bool) {
        guard available != hasDataConnection else { return }
        hasDataConnection = available
        if !available {
            if isLoading || isMutating { error = String(localized: "File browser requires a data connection") }
            invalidatePendingRequests()
        }
    }

    func invalidatePendingRequests() {
        requestTimeouts.invalidate()
        pendingListRequestID = nil
        pendingSidebarListRequestID = nil
        pendingPath = nil
        pendingHistoryAction = nil
        pathRecovery = nil
        recoveryHistoryAction = nil
        didRecoverPath = false
        pendingPhotoOpen = false
        pendingAlbumsOpen = false
        didStartSidebarPreload = false
        queuedThumbnails.removeAll()
        pendingThumbnailRequests.removeAll()
        pendingMutationRequestID = nil
        isLoading = false
        isMutating = false
    }

    private enum HistoryAction {
        case push
        case move(Int)
        case replace
    }

    var currentLocation: FileBrowserLocation { locations.last! }
    var canGoBack: Bool { historyIndex > 0 }
    var canGoForward: Bool { historyIndex + 1 < history.count }
    var hasMore: Bool { nextPageOffset < totalCount }
    var selectedEntries: [StorageEntry] { entries.filter { selectedEntryIDs.contains($0.entryId) } }
    var selectedEntry: StorageEntry? { selectedEntries.count == 1 ? selectedEntries[0] : nil }
    var activeDownloadTransferID: String? { activeDownloadTransferIDs.first }

    func photoSectionRequest() -> Message? {
        mediaKind = .all
        pendingAlbumsOpen = false
        if currentLocation.id == "media:all" { return nil }
        if let mediaRoot = rootEntries.first(where: { $0.entryId == "media:all" }) {
            pendingPhotoOpen = false
            return rootEntryRequest(mediaRoot)
        }
        pendingPhotoOpen = true
        guard !isLoading else { return nil }
        return initialRequest()
    }
    func initialRequest() -> Message {
        listRequest(
            directoryID: "",
            proposedPath: [FileBrowserLocation(id: "", name: String(localized: "Storage"))],
            historyAction: .replace
        )
    }

    func refreshPhotoSectionRequest() -> Message? {
        guard !isLoading, !isMutating else { return nil }
        for state in thumbnailStates.values { state.value?.image = nil }
        thumbnails.removeAll()
        thumbnailOrder.removeAll()
        mediaKind = .all
        if currentLocation.id == "media:all" { return reloadRequest() }
        return photoSectionRequest()
    }

    func filesSectionRequest() -> Message {
        mediaKind = .all
        pendingPhotoOpen = false
        pendingAlbumsOpen = false
        return initialRequest()
    }

    func recoveryRequest() -> Message {
        listRequest(
            directoryID: "",
            proposedPath: [FileBrowserLocation(id: "", name: String(localized: "Storage"))],
            historyAction: currentLocation.id.isEmpty ? .replace : .push
        )
    }

    func openRequest(_ entry: StorageEntry) -> Message? {
        guard entry.isDirectory, !isLoading, !isMutating, entry.entryId != currentLocation.id else { return nil }
        if let existingIndex = locations.firstIndex(where: { $0.id == entry.entryId }) {
            return breadcrumbRequest(at: existingIndex)
        }
        let proposed = locations + [FileBrowserLocation(id: entry.entryId, name: entry.name)]
        return listRequest(directoryID: entry.entryId, proposedPath: proposed, historyAction: .push)
    }

    func sidebarRequest(_ entry: StorageEntry) -> Message? {
        if rootEntries.contains(where: { $0.entryId == entry.entryId }) {
            pendingAlbumsOpen = entry.entryId == "media:all" && mediaKind == .albums
            if pendingAlbumsOpen,
               currentLocation.id == "media:all",
               let albums = entries.first(where: { $0.entryId == "media:albums" }) {
                pendingAlbumsOpen = false
                return openRequest(albums)
            }
            let request = rootEntryRequest(entry)
            if request == nil { pendingAlbumsOpen = false }
            return request
        }
        pendingAlbumsOpen = false
        guard let root = shortcutRootEntry else { return openRequest(entry) }
        let proposed = [
            FileBrowserLocation(id: "", name: String(localized: "Storage")),
            FileBrowserLocation(id: root.entryId, name: root.name),
            FileBrowserLocation(id: entry.entryId, name: entry.name),
        ]
        guard !isLoading, !isMutating, entry.entryId != currentLocation.id else { return nil }
        return listRequest(directoryID: entry.entryId, proposedPath: proposed, historyAction: .push)
    }

    func breadcrumbRequest(at index: Int) -> Message? {
        guard locations.indices.contains(index), index < locations.count - 1, !isLoading, !isMutating else { return nil }
        let proposed = Array(locations.prefix(index + 1))
        return listRequest(directoryID: proposed.last!.id, proposedPath: proposed, historyAction: .push)
    }

    func backRequest() -> Message? {
        guard canGoBack, !isLoading, !isMutating else { return nil }
        let index = historyIndex - 1
        let path = history[index]
        return listRequest(directoryID: path.last!.id, proposedPath: path, historyAction: .move(index))
    }

    func forwardRequest() -> Message? {
        guard canGoForward, !isLoading, !isMutating else { return nil }
        let index = historyIndex + 1
        let path = history[index]
        return listRequest(directoryID: path.last!.id, proposedPath: path, historyAction: .move(index))
    }

    func reloadRequest() -> Message? {
        guard !isLoading, !isMutating else { return nil }
        return listRequest(directoryID: currentLocation.id, proposedPath: locations, historyAction: .replace)
    }

    func apply(_ response: Message) -> Message? {
        guard case let .storageListResponse(
            requestID, directoryID, _, directoryName, offset, responseTotal, responseEntries, responseError
        ) = response else { return nil }

        if requestID == pendingSidebarListRequestID {
            pendingSidebarListRequestID = nil
            guard responseError == nil, offset == 0 else {
                didStartSidebarPreload = false
                return nil
            }
            cacheShortcuts(from: responseEntries)
            return nil
        }

        guard requestID == pendingListRequestID else { return nil }
        guard offset == pendingListOffset else { return nil }

        if responseError == "entry_not_found", !didRecoverPath,
           let path = pendingPath ?? (pendingListOffset > 0 ? locations : nil), path.count > 1 {
            let action = pendingHistoryAction ?? .replace
            didRecoverPath = true
            pathRecovery = FileBrowserPathRecovery(path: path)
            recoveryHistoryAction = action
            pendingSidebarListRequestID = nil
            rootEntries = []
            shortcutEntries = []
            shortcutRootEntry = nil
            didStartSidebarPreload = false
            return pathRecoveryListRequest(directoryID: "", offset: 0)
        }
        guard responseError == nil else {
            pathRecovery = nil
            recoveryHistoryAction = nil
            pendingListRequestID = nil
            pendingPath = nil
            pendingHistoryAction = nil
            pendingAlbumsOpen = false
            isLoading = false
            error = Self.displayError(responseError)
            if offset == 0, entries.isEmpty { totalCount = 0 }
            return nil
        }
        if var recovery = pathRecovery {
            if directoryID.isEmpty {
                if offset == 0 { rootEntries = responseEntries.filter(\.isDirectory) }
                else { rootEntries.append(contentsOf: responseEntries.filter(\.isDirectory)) }
            }
            let step = recovery.consume(entries: responseEntries, offset: offset,
                                        total: responseTotal, limit: pendingListLimit)
            pathRecovery = recovery
            switch step {
            case let .list(directoryID, offset):
                return pathRecoveryListRequest(directoryID: directoryID, offset: offset)
            case let .finish(path):
                let action = recoveryHistoryAction ?? .replace
                pathRecovery = nil
                recoveryHistoryAction = nil
                return listRequest(directoryID: path.last!.id, proposedPath: path,
                                   historyAction: action, preservingRecovery: true)
            }
        }
        if offset == 0 {
            guard var proposedPath = pendingPath, let action = pendingHistoryAction else { return nil }
            if !directoryName.isEmpty, !proposedPath.last!.id.isEmpty {
                proposedPath[proposedPath.count - 1] = FileBrowserLocation(id: proposedPath.last!.id, name: directoryName)
            }
            commit(path: proposedPath, action: action)
            entries = responseEntries
            sortedEntries = responseEntries.sorted(by: entryPrecedes)
            selectedEntryIDs.removeAll()
            lastSelectedEntryID = nil
        } else {
            entries.append(contentsOf: responseEntries)
            mergeSortedPage(responseEntries)
        }
        totalCount = max(responseTotal, entries.count)
        nextPageOffset = min(totalCount, offset + pendingListLimit)
        refreshFilteredEntries()
        updateCachedLocations()
        error = nil
        pendingListRequestID = nil
        pendingPath = nil
        pendingHistoryAction = nil
        isLoading = false
        if pendingAlbumsOpen, currentLocation.id == "media:all" {
            pendingAlbumsOpen = false
            if let albums = entries.first(where: { $0.entryId == "media:albums" }) {
                return openRequest(albums)
            }
        }
        if pendingPhotoOpen,
           let mediaRoot = rootEntries.first(where: { $0.entryId == "media:all" }) {
            pendingPhotoOpen = false
            return rootEntryRequest(mediaRoot)
        }
        if isSearching, hasMore { return nextPageRequest() }
        return nil
    }

    func failListRequest(requestID: String? = nil, _ message: String) {
        if let requestID, pendingSidebarListRequestID == requestID {
            pendingSidebarListRequestID = nil
            didStartSidebarPreload = false
            return
        }
        if let requestID, pendingListRequestID != requestID { return }
        pendingListRequestID = nil
        pendingPath = nil
        pendingHistoryAction = nil
        pathRecovery = nil
        recoveryHistoryAction = nil
        isLoading = false
        pendingAlbumsOpen = false
        error = message
    }

    func sidebarPreloadRequest() -> Message? {
        guard pathRecovery == nil, !didStartSidebarPreload, shortcutEntries.isEmpty,
              pendingSidebarListRequestID == nil,
              let volume = rootEntries.first(where: { !$0.entryId.hasPrefix("media:") }) else { return nil }
        didStartSidebarPreload = true
        shortcutRootEntry = volume
        let requestID = UUID().uuidString
        pendingSidebarListRequestID = requestID
        return .storageListRequest(
            requestId: requestID,
            directoryId: volume.entryId,
            offset: 0,
            limit: fileBrowserPageSize
        )
    }

    func selectMediaKindRequest(_ kind: MediaKind) -> Message? {
        if kind == .albums {
            mediaKind = .albums
            guard !isAlbumDirectory,
                  let albums = entries.first(where: { $0.entryId == "media:albums" }) else { return nil }
            return openRequest(albums)
        }

        mediaKind = kind
        guard currentLocation.id != "media:all",
              let mediaRoot = rootEntries.first(where: { $0.entryId == "media:all" }) else { return nil }
        return rootEntryRequest(mediaRoot)
    }

    private func rootEntryRequest(_ entry: StorageEntry) -> Message? {
        guard entry.isDirectory, !isLoading, !isMutating, entry.entryId != currentLocation.id else { return nil }
        let proposed = [
            FileBrowserLocation(id: "", name: String(localized: "Storage")),
            FileBrowserLocation(id: entry.entryId, name: entry.name),
        ]
        return listRequest(directoryID: entry.entryId, proposedPath: proposed, historyAction: .push)
    }

    func nextPageRequest() -> Message? {
        guard hasMore, !isLoading, !isMutating else { return nil }
        pathRecovery = nil
        recoveryHistoryAction = nil
        didRecoverPath = false
        let requestID = UUID().uuidString
        pendingListRequestID = requestID
        pendingPath = nil
        pendingHistoryAction = nil
        pendingListOffset = nextPageOffset
        pendingListLimit = fileBrowserPageSize
        isLoading = true
        return .storageListRequest(
            requestId: requestID,
            directoryId: currentLocation.id,
            offset: nextPageOffset,
            limit: fileBrowserPageSize
        )
    }

    func select(_ entry: StorageEntry, modifiers: NSEvent.ModifierFlags = []) {
        if modifiers.contains(.shift), let anchor = lastSelectedEntryID,
           let anchorIndex = filteredEntries.firstIndex(where: { $0.entryId == anchor }),
           let entryIndex = filteredEntries.firstIndex(where: { $0.entryId == entry.entryId }) {
            let range = min(anchorIndex, entryIndex)...max(anchorIndex, entryIndex)
            selectedEntryIDs.formUnion(range.map { filteredEntries[$0].entryId })
        } else if modifiers.contains(.command) {
            if selectedEntryIDs.contains(entry.entryId) {
                selectedEntryIDs.remove(entry.entryId)
            } else {
                selectedEntryIDs.insert(entry.entryId)
            }
            lastSelectedEntryID = entry.entryId
        } else {
            selectedEntryIDs = [entry.entryId]
            lastSelectedEntryID = entry.entryId
        }
    }

    func clearSelection() {
        selectedEntryIDs.removeAll()
        lastSelectedEntryID = nil
    }

    func setSort(_ field: FileBrowserSortField) {
        if sortField == field {
            sortAscending.toggle()
        } else {
            sortField = field
            sortAscending = true
        }
        sortedEntries = entries.sorted(by: entryPrecedes)
        refreshFilteredEntries()
    }

    func thumbnail(for entryID: String) -> FileBrowserThumbnail {
        if thumbnails[entryID] != nil {
            thumbnailOrder.removeAll { $0 == entryID }
            thumbnailOrder.append(entryID)
        }
        if let state = thumbnailStates[entryID]?.value { return state }
        let state = FileBrowserThumbnail(image: thumbnails[entryID])
        if thumbnailStates.count >= fileBrowserPageSize {
            thumbnailStates = thumbnailStates.filter { $0.value.value != nil }
        }
        thumbnailStates[entryID] = WeakFileBrowserThumbnail(state)
        return state
    }

    func reconnectRequest() -> Message? {
        guard !browserClients.isEmpty else { return nil }
        return reloadRequest()
    }

    func thumbnailReconnectRequest() -> Message? {
        guard isMediaDirectory, !entries.isEmpty else { return nil }
        return reloadRequest()
    }

    func thumbnailRecoveryRequest(for response: Message) -> Message? {
        guard case let .storageThumbnailResult(requestID, entryID, _, _, error) = response,
              pendingThumbnailRequests[requestID] == entryID, error == "entry_not_found",
              !didRecoverThumbnailIndex,
              let request = thumbnailReconnectRequest() else { return nil }
        didRecoverThumbnailIndex = true
        return request
    }

    func visibleThumbnailRequests() -> [Message] {
        guard !isLoading else { return [] }
        return entries.compactMap { entry in
            guard thumbnailStates[entry.entryId]?.value != nil else { return nil }
            return thumbnailRequest(for: entry)
        }
    }

    func thumbnailRequest(for entry: StorageEntry) -> Message? {
        let supportsPreview = entry.mimeType.hasPrefix("image/") ||
            entry.mimeType.hasPrefix("video/") || entry.mimeType == "application/pdf"
        guard supportsPreview, !entry.isDirectory, thumbnails[entry.entryId] == nil,
              thumbnailStates[entry.entryId]?.value?.image == nil,
              !pendingThumbnailRequests.values.contains(entry.entryId),
              !queuedThumbnails.contains(where: { $0.entryId == entry.entryId }) else { return nil }
        if pendingThumbnailRequests.count >= fileBrowserThumbnailConcurrency {
            if queuedThumbnails.count < fileBrowserPageSize { queuedThumbnails.append(entry) }
            return nil
        }
        let requestID = UUID().uuidString
        pendingThumbnailRequests[requestID] = entry.entryId
        return .storageThumbnailRequest(requestId: requestID, entryId: entry.entryId, maxPixelSize: 256)
    }

    @discardableResult
    func applyThumbnail(_ response: Message) -> Message? {
        guard case let .storageThumbnailResult(requestID, entryID, data, _, _) = response,
              pendingThumbnailRequests[requestID] == entryID else { return nil }
        pendingThumbnailRequests.removeValue(forKey: requestID)
        if !data.isEmpty, let image = NSImage(data: data) {
            thumbnails[entryID] = image
            thumbnailStates[entryID]?.value?.image = image
            thumbnailOrder.removeAll { $0 == entryID }
            thumbnailOrder.append(entryID)
            while thumbnailOrder.count > 80 {
                thumbnails.removeValue(forKey: thumbnailOrder.removeFirst())
            }
        }
        return nextThumbnailRequest()
    }

    @discardableResult
    func failThumbnail(requestID: String) -> Message? {
        guard pendingThumbnailRequests.removeValue(forKey: requestID) != nil else { return nil }
        return nextThumbnailRequest()
    }

    private func nextThumbnailRequest() -> Message? {
        while !queuedThumbnails.isEmpty {
            let entry = queuedThumbnails.removeFirst()
            if let request = thumbnailRequest(for: entry) { return request }
        }
        return nil
    }

    func copySelection() {
        copiedEntryIDs = selectedEntries.map(\.entryId)
    }

    func pasteRequest() -> Message? {
        mutationRequest(action: "copy", entryIDs: copiedEntryIDs, destinationDirectoryID: currentLocation.id)
    }

    func duplicateRequest() -> Message? {
        mutationRequest(action: "duplicate", entryIDs: selectedEntries.map(\.entryId))
    }

    func deleteRequest() -> Message? {
        mutationRequest(action: "delete", entryIDs: selectedEntries.map(\.entryId))
    }

    func renameRequest(to name: String) -> Message? {
        guard let entry = selectedEntry else { return nil }
        return mutationRequest(action: "rename", entryIDs: [entry.entryId], newName: name)
    }

    func applyMutation(_ response: Message) -> Message? {
        guard case let .storageMutationResult(requestID, success, responseError) = response,
              requestID == pendingMutationRequestID else { return nil }
        pendingMutationRequestID = nil
        isMutating = false
        guard success else {
            error = Self.displayError(responseError)
            return nil
        }
        selectedEntryIDs.removeAll()
        for state in thumbnailStates.values { state.value?.image = nil }
        thumbnails.removeAll()
        thumbnailOrder.removeAll()
        return reloadRequest()
    }

    func failMutation(requestID: String? = nil, _ message: String) {
        if let requestID, pendingMutationRequestID != requestID { return }
        pendingMutationRequestID = nil
        isMutating = false
        error = message
    }

    func beginDownload(_ entry: StorageEntry) -> (message: Message, requestID: String, transferID: String)? {
        let requestID = UUID().uuidString
        let transferID = UUID().uuidString
        pendingDownloadNames[requestID] = entry.name
        activeDownloadTransferIDs.insert(transferID)
        error = nil
        return (
            .storageDownloadRequest(
                requestId: requestID,
                transferId: transferID,
                entryId: entry.entryId,
                previewOnly: false,
                silent: false
            ),
            requestID,
            transferID
        )
    }

    func beginPreview(_ entry: StorageEntry) -> (message: Message, requestID: String, transferID: String)? {
        guard !entry.isDirectory, !isPreviewLoading else { return nil }
        let requestID = UUID().uuidString
        let transferID = UUID().uuidString
        pendingPreviewRequestID = requestID
        pendingPreviewTransferID = transferID
        isPreviewLoading = true
        error = nil
        return (
            .storageDownloadRequest(
                requestId: requestID,
                transferId: transferID,
                entryId: entry.entryId,
                previewOnly: true,
                silent: false
            ),
            requestID,
            transferID
        )
    }

    func completePreview(transferID: String) -> Bool {
        guard pendingPreviewTransferID == transferID else { return false }
        pendingPreviewRequestID = nil
        pendingPreviewTransferID = nil
        isPreviewLoading = false
        return true
    }

    func failPreview(requestID: String? = nil, transferID: String? = nil, message: String) {
        if let requestID, pendingPreviewRequestID != requestID { return }
        if let transferID, pendingPreviewTransferID != transferID { return }
        pendingPreviewRequestID = nil
        pendingPreviewTransferID = nil
        isPreviewLoading = false
        error = message
    }

    func applyDownloadResult(_ response: Message) {
        guard case let .storageDownloadResult(requestID, transferID, success, responseError) = response else { return }
        if requestID == pendingPreviewRequestID, transferID == pendingPreviewTransferID {
            if !success {
                failPreview(requestID: requestID, transferID: transferID, message: Self.displayError(responseError))
            }
            return
        }
        guard let name = pendingDownloadNames.removeValue(forKey: requestID),
              activeDownloadTransferIDs.remove(transferID) != nil else { return }
        if success {
            lastDownloadedName = name
        } else {
            error = Self.displayError(responseError)
        }
    }

    func failDownload(requestID: String? = nil, transferID: String? = nil, message: String) {
        if let requestID { pendingDownloadNames.removeValue(forKey: requestID) }
        if let transferID { activeDownloadTransferIDs.remove(transferID) }
        error = message
    }

    private func listRequest(
        directoryID: String,
        proposedPath: [FileBrowserLocation],
        historyAction: HistoryAction,
        preservingRecovery: Bool = false
    ) -> Message {
        if !preservingRecovery {
            pathRecovery = nil
            recoveryHistoryAction = nil
            didRecoverPath = false
        }
        let requestID = UUID().uuidString
        pendingListRequestID = requestID
        pendingPath = proposedPath
        pendingHistoryAction = historyAction
        pendingListOffset = 0
        pendingListLimit = fileBrowserPageSize
        nextPageOffset = 0
        didRecoverThumbnailIndex = false
        pendingThumbnailRequests.removeAll()
        queuedThumbnails.removeAll()
        isLoading = true
        error = nil
        return .storageListRequest(
            requestId: requestID,
            directoryId: directoryID,
            offset: 0,
            limit: fileBrowserPageSize
        )
    }

    private func pathRecoveryListRequest(directoryID: String, offset: Int) -> Message {
        let requestID = UUID().uuidString
        pendingListRequestID = requestID
        pendingPath = nil
        pendingHistoryAction = nil
        pendingListOffset = offset
        pendingListLimit = fileBrowserPageSize
        pendingThumbnailRequests.removeAll()
        queuedThumbnails.removeAll()
        isLoading = true
        error = nil
        return .storageListRequest(requestId: requestID, directoryId: directoryID,
                                   offset: offset, limit: fileBrowserPageSize)
    }

    private func mutationRequest(
        action: String,
        entryIDs: [String],
        destinationDirectoryID: String = "",
        newName: String = ""
    ) -> Message? {
        guard !entryIDs.isEmpty, !isMutating, !isLoading else { return nil }
        let requestID = UUID().uuidString
        pendingMutationRequestID = requestID
        isMutating = true
        error = nil
        return .storageMutationRequest(
            requestId: requestID,
            action: action,
            entryIds: entryIDs,
            destinationDirectoryId: destinationDirectoryID,
            newName: newName
        )
    }

    private func commit(path: [FileBrowserLocation], action: HistoryAction) {
        locations = path
        switch action {
        case .push:
            history = Array(history.prefix(historyIndex + 1)) + [path]
            historyIndex = history.count - 1
        case let .move(index):
            historyIndex = index
            history[index] = path
        case .replace:
            history[historyIndex] = path
        }
    }

    private func updateCachedLocations() {
        if currentLocation.id.isEmpty {
            rootEntries = entries.filter(\.isDirectory)
        } else if locations.count == 2, !isMediaDirectory {
            shortcutRootEntry = rootEntries.first(where: { $0.entryId == currentLocation.id })
            cacheShortcuts(from: entries)
        }
    }

    private func cacheShortcuts(from candidates: [StorageEntry]) {
        let shortcutNames = Set(["download", "downloads", "dcim", "music", "documents", "pictures", "movies"])
        shortcutEntries = candidates.filter { $0.isDirectory && shortcutNames.contains($0.name.lowercased()) }
    }

    var isMediaDirectory: Bool { currentLocation.id.hasPrefix("media:") }
    var isAlbumDirectory: Bool {
        currentLocation.id == "media:albums" || currentLocation.id.hasPrefix("media:album:")
    }
    var isAlbumsIndex: Bool { currentLocation.id == "media:albums" }

    var selectedMediaKind: MediaKind { isAlbumDirectory ? .albums : mediaKind }

    private func matchesMediaKind(_ entry: StorageEntry) -> Bool {
        if isAlbumDirectory { return true }
        if entry.isDirectory { return mediaKind == .albums }
        switch mediaKind {
        case .all: return true
        case .photos: return entry.mimeType.hasPrefix("image/")
        case .videos: return entry.mimeType.hasPrefix("video/")
        case .albums: return entry.isDirectory
        }
    }

    private var isSearching: Bool {
        !searchQuery.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
    }

    private func refreshFilteredEntries() {
        let query = searchQuery.trimmingCharacters(in: .whitespacesAndNewlines)
        let searched = query.isEmpty ? sortedEntries : sortedEntries.filter { $0.name.localizedCaseInsensitiveContains(query) }
        let sliced = isMediaDirectory ? searched.filter(matchesMediaKind) : searched
        filteredEntries = sliced
    }

    private func mergeSortedPage(_ entries: [StorageEntry]) {
        let page = entries.sorted(by: entryPrecedes)
        var merged: [StorageEntry] = []
        merged.reserveCapacity(sortedEntries.count + page.count)
        var previousIndex = 0
        var pageIndex = 0
        while previousIndex < sortedEntries.count, pageIndex < page.count {
            if entryPrecedes(page[pageIndex], sortedEntries[previousIndex]) {
                merged.append(page[pageIndex])
                pageIndex += 1
            } else {
                merged.append(sortedEntries[previousIndex])
                previousIndex += 1
            }
        }
        merged.append(contentsOf: sortedEntries[previousIndex...])
        merged.append(contentsOf: page[pageIndex...])
        sortedEntries = merged
    }

    private func entryPrecedes(_ lhs: StorageEntry, _ rhs: StorageEntry) -> Bool {
        if lhs.isDirectory != rhs.isDirectory { return lhs.isDirectory }
        if isMediaDirectory {
            return lhs.captureDate == rhs.captureDate
                ? lhs.name.localizedStandardCompare(rhs.name) == .orderedAscending
                : lhs.captureDate > rhs.captureDate
        }
        let result: ComparisonResult
        switch sortField {
        case .name:
            result = lhs.name.localizedStandardCompare(rhs.name)
        case .size:
            result = lhs.sizeBytes == rhs.sizeBytes
                ? lhs.name.localizedStandardCompare(rhs.name)
                : (lhs.sizeBytes < rhs.sizeBytes ? .orderedAscending : .orderedDescending)
        case .modified:
            result = lhs.modifiedAt == rhs.modifiedAt
                ? lhs.name.localizedStandardCompare(rhs.name)
                : (lhs.modifiedAt < rhs.modifiedAt ? .orderedAscending : .orderedDescending)
        }
        return sortAscending ? result == .orderedAscending : result == .orderedDescending
    }

    private static func displayError(_ error: String?) -> String {
        switch error {
        case "permission_required": return String(localized: "Allow shared storage access in Skein Link settings on your Android")
        case "lan_required": return String(localized: "File browser requires a LAN connection")
        case "entry_not_found": return String(localized: "This file or folder is no longer available")
        case "access_denied": return String(localized: "Android denied access to this folder")
        case "not_a_directory": return String(localized: "This item is not a folder")
        case "not_a_readable_file": return String(localized: "This file is not readable")
        case "name_already_exists": return String(localized: "An item with this name already exists")
        case "invalid_name": return String(localized: "This name cannot be used")
        case "protected_entry": return String(localized: "This storage location cannot be changed")
        case "invalid_destination": return String(localized: "A folder cannot be copied into itself")
        case "operation_failed": return String(localized: "The file operation could not be completed")
        case "unsupported_operation": return String(localized: "This file operation is not supported")
        case _?: return String(localized: "The file operation could not be completed")
        case nil: return String(localized: "The file operation failed")
        }
    }
}

@MainActor
final class FileBrowserThumbnail: ObservableObject {
    @Published fileprivate(set) var image: NSImage?

    init(image: NSImage? = nil) { self.image = image }
}

private final class WeakFileBrowserThumbnail {
    weak var value: FileBrowserThumbnail?

    init(_ value: FileBrowserThumbnail) { self.value = value }
}

enum MediaKind: String, CaseIterable, Identifiable {
    case all
    case photos
    case videos
    case albums

    var id: String { rawValue }

    var title: String {
        switch self {
        case .all: return String(localized: "All")
        case .photos: return String(localized: "Photos")
        case .videos: return String(localized: "Videos")
        case .albums: return String(localized: "Albums")
        }
    }
}

extension StorageEntry {
    var captureDate: Int64 { takenAt > 0 ? takenAt : modifiedAt }

    var isVideo: Bool { mimeType.hasPrefix("video/") }
}

extension StorageEntry {
    var displayName: String {
        switch entryId {
        case "media:all": return String(localized: "Photos & Videos")
        case "media:albums": return String(localized: "Albums")
        default: return name
        }
    }
}
