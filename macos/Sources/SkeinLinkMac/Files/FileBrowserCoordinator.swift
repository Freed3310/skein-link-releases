import Foundation
import OSLog

@MainActor
protocol FileBrowserTransfers: AnyObject {
    func expectBrowserUpload(requestId: String, transferId: String, fileName: String,
                             sizeBytes: Int64, isDirectory: Bool, purpose: BrowserUploadPurpose)
    func cancelExpectedBrowserUpload(transferId: String)
    func offer(fileURL: URL, peerName: String, peerId: String?, mimeTypeOverride: String?,
               recordsHistory: Bool) async throws -> Message
    func bindStorageUpload(transferId: String, requestId: String, destinationDirectoryId: String) throws -> Message
    func failOffer(_ message: Message, error: String)
    func applyResult(transferId: String, success: Bool, error: String?)
}

extension FileTransferHTTPServer: FileBrowserTransfers {}

@MainActor
final class FileBrowserCoordinator {
    private var hasDataConnection = false
    private let store: FileBrowserStore
    private let transfers: FileBrowserTransfers
    private let currentLink: () -> PeerLink?
    private let peerName: () -> String
    private let onPreviewReady: (URL) -> Void
    private let previewSleep: (UInt64) async throws -> Void
    private let logger = Logger(subsystem: "com.skeinlink.mac", category: "FileBrowser")

    init(store: FileBrowserStore, transfers: FileBrowserTransfers,
         currentLink: @escaping () -> PeerLink?, peerName: @escaping () -> String,
         onPreviewReady: @escaping (URL) -> Void,
         previewSleep: @escaping (UInt64) async throws -> Void = { try await Task.sleep(nanoseconds: $0) }) {
        self.store = store
        self.transfers = transfers
        self.currentLink = currentLink
        self.peerName = peerName
        self.onPreviewReady = onPreviewReady
        self.previewSleep = previewSleep
    }

    func dataConnectionChanged(_ available: Bool) {
        let reconnected = available && !hasDataConnection
        hasDataConnection = available
        store.dataConnectionChanged(available)
        if reconnected, currentLink() != nil, let request = store.reconnectRequest() {
            sendFileBrowserList(request)
        }
    }
    func invalidatePendingRequests() { store.invalidatePendingRequests() }

    func previewReady(transferID: String, url: URL) {
        guard store.completePreview(transferID: transferID) else {
            try? FileManager.default.removeItem(at: url.deletingLastPathComponent())
            return
        }
        onPreviewReady(url)
    }

    func previewFailed(transferID: String, message: String) {
        store.failPreview(transferID: transferID, message: message)
    }

    @discardableResult
    func handle(_ message: Message) -> Bool {
        switch message {
        case let .storageListResponse(requestID, _, _, _, offset, totalCount, entries, responseError):
            logger.info(
                "response request=\(requestID, privacy: .public) offset=\(offset) entries=\(entries.count) total=\(totalCount) error=\(responseError ?? "none", privacy: .public)"
            )
            if let nextPage = store.apply(message) { sendFileBrowserList(nextPage) }
            for request in store.visibleThumbnailRequests() { sendFileBrowserAuxiliary(request) }
            if let sidebar = store.sidebarPreloadRequest() { sendFileBrowserList(sidebar) }
        case let .storageDownloadResult(_, transferId, success, _):
            if !success { transfers.cancelExpectedBrowserUpload(transferId: transferId) }
            store.applyDownloadResult(message)
        case .storageThumbnailResult:
            if let reload = store.thumbnailRecoveryRequest(for: message) {
                sendFileBrowserList(reload)
                break
            }
            if let next = store.applyThumbnail(message) { sendFileBrowserAuxiliary(next) }
        case .storageMutationResult:
            if let reload = store.applyMutation(message) { sendFileBrowserList(reload) }
        case let .storageUploadResult(_, transferID, success, error):
            transfers.applyResult(transferId: transferID, success: success, error: error)
            if success { reloadFileBrowser() }
        default: return false
        }
        return true
    }

    func uploadFilesToCurrentBrowserDirectory(_ urls: [URL]) {
        let destinationID = store.currentLocation.id
        guard !destinationID.isEmpty else {
            store.failDownload(message: String(localized: "Open a folder before uploading files"))
            return
        }
        Task {
            guard let connection = currentLink() else {
                store.failDownload(
                    message: String(localized: "File upload requires a data connection")
                )
                return
            }
            for url in urls where url.isFileURL {
                var offer: Message?
                do {
                    let prepared = try await transfers.offer(fileURL: url, peerName: peerName(), peerId: nil,
                                                             mimeTypeOverride: nil, recordsHistory: true)
                    offer = prepared
                    guard case let .fileOffer(transferID, _, _, _, _, _) = prepared else { continue }
                    let request = try transfers.bindStorageUpload(
                        transferId: transferID,
                        requestId: UUID().uuidString,
                        destinationDirectoryId: destinationID
                    )
                    try await connection.send(MessageCodec.encode(request))
                } catch {
                    let message = "Could not upload \(url.lastPathComponent): \(error.localizedDescription)"
                    if let offer { transfers.failOffer(offer, error: message) }
                    store.failDownload(message: message)
                }
            }
        }
    }

    func loadFileBrowserRoot() {
        sendFileBrowserList(store.initialRequest())
    }

    func resetFileBrowserToRoot() {
        sendFileBrowserList(store.filesSectionRequest())
    }

    func openFileBrowserDirectory(_ entry: StorageEntry) {
        guard let request = store.openRequest(entry) else { return }
        sendFileBrowserList(request)
    }

    func openFileBrowserSidebarEntry(_ entry: StorageEntry) {
        guard let request = store.sidebarRequest(entry) else { return }
        sendFileBrowserList(request)
    }

    func openFileBrowserPhotos() {
        guard let request = store.photoSectionRequest() else { return }
        sendFileBrowserList(request)
    }

    func refreshFileBrowserPhotos() {
        guard let request = store.refreshPhotoSectionRequest() else { return }
        sendFileBrowserList(request)
    }

    func selectFileBrowserMediaKind(_ kind: MediaKind) {
        guard let request = store.selectMediaKindRequest(kind) else { return }
        sendFileBrowserList(request)
    }

    func fileBrowserBack() {
        guard let request = store.backRequest() else { return }
        sendFileBrowserList(request)
    }

    func fileBrowserForward() {
        guard let request = store.forwardRequest() else { return }
        sendFileBrowserList(request)
    }

    func reloadFileBrowser() {
        guard let request = store.reloadRequest() else { return }
        sendFileBrowserList(request)
    }

    func loadMoreFileBrowser() {
        guard let request = store.nextPageRequest() else { return }
        sendFileBrowserList(request)
    }

    func recoverFileBrowser() {
        sendFileBrowserList(store.recoveryRequest())
    }

    func openFileBrowserBreadcrumb(_ index: Int) {
        guard let request = store.breadcrumbRequest(at: index) else { return }
        sendFileBrowserList(request)
    }

    func requestFileBrowserThumbnail(_ entry: StorageEntry) {
        guard let request = store.thumbnailRequest(for: entry) else { return }
        sendFileBrowserAuxiliary(request)
    }

    func copyFileBrowserSelection() {
        store.copySelection()
    }

    func pasteFileBrowserSelection() {
        guard let request = store.pasteRequest() else { return }
        sendFileBrowserMutation(request)
    }

    func duplicateFileBrowserSelection() {
        guard let request = store.duplicateRequest() else { return }
        sendFileBrowserMutation(request)
    }

    func deleteFileBrowserSelection() {
        guard let request = store.deleteRequest() else { return }
        sendFileBrowserMutation(request)
    }

    func renameFileBrowserSelection(to name: String) {
        guard let request = store.renameRequest(to: name) else { return }
        sendFileBrowserMutation(request)
    }

    func downloadFileBrowserEntry(_ entry: StorageEntry) {
        guard let activeConnection = currentLink() else {
            store.failDownload(message: String(localized: "File browser requires a data connection"))
            return
        }
        guard let download = store.beginDownload(entry) else { return }
        transfers.expectBrowserUpload(
            requestId: download.requestID,
            transferId: download.transferID,
            fileName: entry.name,
            sizeBytes: entry.sizeBytes,
            isDirectory: entry.isDirectory,
            purpose: .download
        )
        Task { [weak self] in
            do {
                try await activeConnection.send(MessageCodec.encode(download.message))
            } catch {
                await MainActor.run {
                    self?.transfers.cancelExpectedBrowserUpload(transferId: download.transferID)
                    self?.store.failDownload(
                        requestID: download.requestID,
                        transferID: download.transferID,
                        message: error.localizedDescription
                    )
                }
            }
        }
    }

    func previewFileBrowserEntry(_ entry: StorageEntry) {
        guard let activeConnection = currentLink() else {
            store.failPreview(message: String(localized: "File browser requires a data connection"))
            return
        }
        guard let preview = store.beginPreview(entry) else { return }
        transfers.expectBrowserUpload(
            requestId: preview.requestID,
            transferId: preview.transferID,
            fileName: entry.name,
            sizeBytes: entry.sizeBytes,
            isDirectory: false,
            purpose: .preview
        )
        let sleep = previewSleep
        Task { [weak self] in
            do {
                try await activeConnection.send(MessageCodec.encode(preview.message))
                try await sleep(60_000_000_000)
                await MainActor.run {
                    self?.transfers.cancelExpectedBrowserUpload(transferId: preview.transferID)
                    self?.store.failPreview(
                        requestID: preview.requestID,
                        transferID: preview.transferID,
                        message: String(localized: "Android did not return this file")
                    )
                }
            } catch {
                guard !(error is CancellationError) else { return }
                await MainActor.run {
                    self?.transfers.cancelExpectedBrowserUpload(transferId: preview.transferID)
                    self?.store.failPreview(
                        requestID: preview.requestID,
                        transferID: preview.transferID,
                        message: error.localizedDescription
                    )
                }
            }
        }
    }

    private func sendFileBrowserList(_ request: Message) {
        guard case let .storageListRequest(requestID, directoryID, offset, limit, _) = request else { return }
        guard let activeConnection = currentLink() else {
            store.failListRequest(
                requestID: requestID,
                String(localized: "File browser requires a data connection")
            )
            return
        }
        logger.info(
            "request request=\(requestID, privacy: .public) directory=\(directoryID, privacy: .private(mask: .hash)) offset=\(offset) limit=\(limit)"
        )
        store.requestTimeouts.send(
            requestID: requestID, timeoutNanoseconds: 30_000_000_000,
            operation: { try await activeConnection.send(MessageCodec.encode(request)) },
            onTimeout: { [weak self] in
                self?.store.failListRequest(
                    requestID: requestID, String(localized: "Android did not return this folder")
                )
            },
            onFailure: { [weak self] error in
                self?.store.failListRequest(requestID: requestID, error.localizedDescription)
            }
        )
    }

    private func sendFileBrowserMutation(_ request: Message) {
        guard case let .storageMutationRequest(requestID, action, _, _, _) = request else { return }
        guard let activeConnection = currentLink() else {
            store.failMutation(
                requestID: requestID,
                String(localized: "File browser requires a data connection")
            )
            return
        }
        let timeoutNanoseconds: UInt64 = action == "rename"
            ? 15_000_000_000
            : 600_000_000_000
        store.requestTimeouts.send(
            requestID: requestID, timeoutNanoseconds: timeoutNanoseconds,
            operation: { try await activeConnection.send(MessageCodec.encode(request)) },
            onTimeout: { [weak self] in
                self?.store.failMutation(
                    requestID: requestID, String(localized: "Android did not finish the file operation")
                )
            },
            onFailure: { [weak self] error in
                self?.store.failMutation(requestID: requestID, error.localizedDescription)
            }
        )
    }

    private func sendFileBrowserAuxiliary(_ request: Message) {
        guard case let .storageThumbnailRequest(requestID, _, _) = request else { return }
        guard let activeConnection = currentLink() else {
            var abandoned: Message? = request
            while case let .storageThumbnailRequest(id, _, _) = abandoned {
                abandoned = store.failThumbnail(requestID: id)
            }
            return
        }
        let fail: () -> Void = { [weak self] in
            guard let self else { return }
            if let next = self.store.failThumbnail(requestID: requestID) {
                self.sendFileBrowserAuxiliary(next)
            }
        }
        store.requestTimeouts.send(
            requestID: requestID, timeoutNanoseconds: 15_000_000_000,
            operation: { try await activeConnection.send(MessageCodec.encode(request)) },
            onTimeout: fail,
            onFailure: { _ in fail() }
        )
    }

}
