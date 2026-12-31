import Foundation

@MainActor
protocol MediaImportTransfers: AnyObject {
    func expectBrowserUpload(requestId: String, transferId: String, fileName: String,
                             sizeBytes: Int64, isDirectory: Bool, purpose: BrowserUploadPurpose)
    func cancelExpectedBrowserUpload(transferId: String)
    func cancel(transferId: String)
    func browserUploadLastActivity(transferId: String) -> Date?
}

@MainActor
protocol MediaImportPhotoLibrary: AnyObject {
    var hasAddAccess: Bool { get }
    var accessError: SystemPhotoLibraryImportError? { get }
    func importFile(at url: URL, fileName: String, mimeType: String) async throws
}

extension FileTransferHTTPServer: MediaImportTransfers {}
extension SystemPhotoLibraryImporter: MediaImportPhotoLibrary {}

private struct PendingMediaImportList {
    let requestID: String
    let offset: Int
    let peerID: String
    let sentAt: Date
}

private struct PendingMediaImportDownload {
    let requestID: String
    let transferID: String
    let peerID: String
    let entry: StorageEntry
    let sentAt: Date
}

@MainActor
final class MediaImportCoordinator {
    private let mediaImportSettings: MediaImportSettingsStore
    private let mediaImportLedger: MediaImportLedger
    private let fileTransferServer: MediaImportTransfers
    private let systemPhotoLibraryImporter: MediaImportPhotoLibrary
    private let currentLink: () -> PeerLink?
    private let currentPeerID: () -> String?
    private let now: () -> Date
    private let sleep: (UInt64) async throws -> Void
    private var mediaImportTask: Task<Void, Never>?
    private var mediaImportControlLinkID: ObjectIdentifier?
    private var mediaImportScanPeerID: String?
    private var pendingMediaImportList: PendingMediaImportList?
    private var pendingMediaImportDownload: PendingMediaImportDownload?
    private var photoImportingTransferIDs = Set<String>()
    private var photoImportRetryAfter: Date?
    private var mediaImportQueue: [StorageEntry] = []
    private var mediaImportNextOffset = 0
    private var mediaImportHasMore = false

    init(settings: MediaImportSettingsStore, ledger: MediaImportLedger,
         transfers: MediaImportTransfers, photoLibrary: MediaImportPhotoLibrary,
         currentLink: @escaping () -> PeerLink?, currentPeerID: @escaping () -> String?,
         now: @escaping () -> Date = Date.init,
         sleep: @escaping (UInt64) async throws -> Void = { try await Task.sleep(nanoseconds: $0) }) {
        mediaImportSettings = settings
        mediaImportLedger = ledger
        fileTransferServer = transfers
        systemPhotoLibraryImporter = photoLibrary
        self.currentLink = currentLink
        self.currentPeerID = currentPeerID
        self.now = now
        self.sleep = sleep
    }

    func stop() {
        mediaImportTask?.cancel()
        mediaImportTask = nil
        mediaImportControlLinkID = nil
        resetMediaImportWork()
    }

    @discardableResult
    func handle(_ message: Message) -> Bool {
        switch message {
        case let .storageListResponse(id, _, _, _, offset, total, entries, error)
            where pendingMediaImportList?.requestID == id:
            handleMediaImportList(offset: offset, totalCount: total, entries: entries, error: error)
            return true
        case let .storageDownloadResult(_, transferID, success, error)
            where !success && pendingMediaImportDownload?.transferID == transferID:
            if error == "invalid_media_type", let pending = pendingMediaImportDownload {
                skipMediaImport(pending, directory: mediaImportSettings.destinationURL,
                                message: SystemPhotoLibraryImportError.mismatchedMedia.localizedDescription)
                return true
            }
            let transientFailure = error == "lan_required" ||
                error?.hasPrefix("UNREACHABLE:") == true || error?.hasPrefix("INTERRUPTED:") == true
            if transientFailure {
                mediaImportSettings.lastError = String(localized: "Photo transfer interrupted. It will resume when the connection is available.")
            } else {
                photoImportRetryAfter = .distantFuture
                failMediaImport(String(localized: "Could not import this photo or video"))
            }
            return true
        default: return false
        }
    }

    func resetMediaImportWork() {
        if let pendingMediaImportDownload {
            fileTransferServer.cancelExpectedBrowserUpload(transferId: pendingMediaImportDownload.transferID)
            fileTransferServer.cancel(transferId: pendingMediaImportDownload.transferID)
        }
        pendingMediaImportList = nil
        pendingMediaImportDownload = nil
        photoImportRetryAfter = nil
        mediaImportQueue.removeAll()
        mediaImportHasMore = false
        mediaImportScanPeerID = nil
        mediaImportSettings.isImporting = false
        mediaImportSettings.lastError = nil
    }

    func refreshMediaImportTask() {
        guard mediaImportSettings.enabled, let link = currentLink() else {
            mediaImportTask?.cancel()
            mediaImportTask = nil
            mediaImportControlLinkID = nil
            mediaImportSettings.isImporting = false
            if !mediaImportSettings.enabled { resetMediaImportWork() }
            return
        }
        let linkID = ObjectIdentifier(link)
        if mediaImportControlLinkID != linkID {
            mediaImportControlLinkID = linkID
            if let scanPeerID = mediaImportScanPeerID, scanPeerID != currentPeerID() {
                resetMediaImportWork()
            } else if let pending = pendingMediaImportDownload, pending.peerID != currentPeerID() {
                resetMediaImportWork()
            } else if let pending = pendingMediaImportList, pending.peerID != currentPeerID() {
                resetMediaImportWork()
            } else if let pending = pendingMediaImportDownload {
                pendingMediaImportDownload = PendingMediaImportDownload(
                    requestID: pending.requestID, transferID: pending.transferID,
                    peerID: pending.peerID,
                    entry: pending.entry, sentAt: now()
                )
                sendMediaImportDownload(pending)
            } else if let pending = pendingMediaImportList {
                pendingMediaImportList = nil
                requestMediaImportPage(offset: pending.offset)
            }
        }
        guard mediaImportTask == nil else { return }
        let sleep = self.sleep
        mediaImportTask = Task { [weak self] in
            while !Task.isCancelled {
                self?.tickMediaImport()
                do { try await sleep(30_000_000_000) }
                catch { break }
            }
        }
    }

    func tickMediaImport() {
        guard mediaImportSettings.enabled, currentLink() != nil else { return }
        if let photoImportRetryAfter, now() < photoImportRetryAfter { return }
        photoImportRetryAfter = nil
        if let pending = pendingMediaImportDownload {
            if photoImportingTransferIDs.contains(pending.transferID) { return }
            let lastActivity = max(
                fileTransferServer.browserUploadLastActivity(transferId: pending.transferID) ?? pending.sentAt,
                pending.sentAt
            )
            guard now().timeIntervalSince(lastActivity) > 600 else { return }
            pendingMediaImportDownload = PendingMediaImportDownload(
                requestID: pending.requestID, transferID: pending.transferID,
                peerID: pending.peerID,
                entry: pending.entry, sentAt: now()
            )
            sendMediaImportDownload(pending)
            return
        }
        if let pending = pendingMediaImportList {
            guard now().timeIntervalSince(pending.sentAt) > 40 else { return }
            pendingMediaImportList = nil
            requestMediaImportPage(offset: pending.offset)
            return
        }
        guard mediaImportQueue.isEmpty else { advanceMediaImport(); return }
        mediaImportNextOffset = 0
        mediaImportHasMore = false
        requestMediaImportPage(offset: 0)
    }

    private func requestMediaImportPage(offset: Int) {
        guard let link = currentLink(), mediaImportSettings.enabled,
              let peerID = currentPeerID() else { return }
        if mediaImportSettings.destination == .photos {
            guard systemPhotoLibraryImporter.hasAddAccess else {
                failMediaImport(systemPhotoLibraryImporter.accessError?.localizedDescription ??
                    SystemPhotoLibraryImportError.accessDenied.localizedDescription)
                return
            }
            do {
                try FileManager.default.createDirectory(
                    at: mediaImportSettings.destinationURL, withIntermediateDirectories: true
                )
            } catch {
                failMediaImport(error.localizedDescription)
                return
            }
        }
        var isDirectory: ObjCBool = false
        guard FileManager.default.fileExists(atPath: mediaImportSettings.destinationURL.path, isDirectory: &isDirectory),
              isDirectory.boolValue else {
            failMediaImport(String(localized: "The photo and video destination is unavailable"))
            return
        }
        let requestID = UUID().uuidString
        mediaImportScanPeerID = peerID
        pendingMediaImportList = PendingMediaImportList(
            requestID: requestID, offset: offset, peerID: peerID, sentAt: now()
        )
        mediaImportSettings.isImporting = true
        let since = mediaImportSettings.mode == .all ? 0 : mediaImportSettings.sinceMillis
        let message = Message.storageListRequest(
            requestId: requestID, directoryId: "media:all", offset: offset,
            limit: 100, mediaSyncSince: since
        )
        Task { [weak self] in
            do { try await link.send(MessageCodec.encode(message)) }
            catch {
                guard self?.pendingMediaImportList?.requestID == requestID else { return }
                self?.failMediaImport(error.localizedDescription)
            }
        }
    }

    private func handleMediaImportList(
        offset: Int, totalCount: Int, entries: [StorageEntry], error: String?
    ) {
        guard let pending = pendingMediaImportList, pending.offset == offset else { return }
        guard pending.peerID == currentPeerID() else {
            resetMediaImportWork()
            return
        }
        pendingMediaImportList = nil
        guard error == nil else {
            failMediaImport(error == "permission_required" || error == "access_denied"
                ? String(localized: "Android photo and video access is required")
                : error!)
            return
        }
        guard let peerID = currentPeerID() else {
            failMediaImport(String(localized: "Android is not paired"))
            return
        }
        let destination = mediaImportSettings.destinationURL
        if mediaImportLedger.hasFailures, mediaImportSettings.lastError == nil {
            mediaImportSettings.lastError = String(localized: "Some files could not be imported. They will not be downloaded again automatically.")
        }
        let since = mediaImportSettings.mode == .all ? 0 : mediaImportSettings.sinceMillis
        mediaImportQueue = entries.filter { entry in
            !entry.isDirectory &&
                (entry.mimeType.hasPrefix("image/") || entry.mimeType.hasPrefix("video/")) &&
                (since == 0 || entry.addedAt > since) &&
                !mediaImportLedger.contains(entry, destination: destination, peerID: peerID)
        }
        mediaImportNextOffset = offset + 100
        mediaImportHasMore = mediaImportNextOffset < totalCount
        advanceMediaImport()
    }

    private func advanceMediaImport() {
        guard mediaImportSettings.enabled, currentLink() != nil,
              pendingMediaImportDownload == nil else { return }
        if let scanPeerID = mediaImportScanPeerID, scanPeerID != currentPeerID() {
            resetMediaImportWork()
            return
        }
        if let peerID = currentPeerID() {
            mediaImportQueue.removeAll {
                mediaImportLedger.contains($0, destination: mediaImportSettings.destinationURL, peerID: peerID)
            }
        }
        if !mediaImportQueue.isEmpty {
            guard let peerID = currentPeerID() else {
                failMediaImport(String(localized: "Android is not paired"))
                return
            }
            let entry = mediaImportQueue.removeFirst()
            let pending = PendingMediaImportDownload(
                requestID: UUID().uuidString, transferID: UUID().uuidString,
                peerID: peerID,
                entry: entry, sentAt: now()
            )
            pendingMediaImportDownload = pending
            sendMediaImportDownload(pending)
        } else if mediaImportHasMore {
            requestMediaImportPage(offset: mediaImportNextOffset)
        } else {
            mediaImportSettings.isImporting = false
            if !mediaImportLedger.hasFailures { mediaImportSettings.lastError = nil }
        }
    }

    private func sendMediaImportDownload(_ pending: PendingMediaImportDownload) {
        guard pending.peerID == currentPeerID() else {
            resetMediaImportWork()
            return
        }
        guard let link = currentLink() else { return }
        fileTransferServer.expectBrowserUpload(
            requestId: pending.requestID, transferId: pending.transferID,
            fileName: pending.entry.name, sizeBytes: pending.entry.sizeBytes,
            isDirectory: false, purpose: .mediaImport
        )
        let message = Message.storageDownloadRequest(
            requestId: pending.requestID, transferId: pending.transferID,
            entryId: pending.entry.entryId, previewOnly: false, silent: true
        )
        Task { [weak self] in
            do { try await link.send(MessageCodec.encode(message)) }
            catch {
                guard self?.pendingMediaImportDownload?.transferID == pending.transferID else { return }
                self?.failMediaImport(error.localizedDescription)
            }
        }
    }

    func finishMediaImport(transferID: String, destination: URL) {
        guard let pending = pendingMediaImportDownload, pending.transferID == transferID else { return }
        if mediaImportSettings.destination == .photos {
            guard photoImportingTransferIDs.insert(transferID).inserted else { return }
            Task { [weak self] in
                guard let self else { return }
                do {
                    try await systemPhotoLibraryImporter.importFile(
                        at: destination, fileName: pending.entry.name, mimeType: pending.entry.mimeType
                    )
                } catch {
                    photoImportingTransferIDs.remove(transferID)
                    skipMediaImport(pending, directory: destination.deletingLastPathComponent(),
                                    message: error.localizedDescription)
                    return
                }
                do {
                    try mediaImportLedger.record(
                        pending.entry, destination: destination.deletingLastPathComponent(), peerID: pending.peerID
                    )
                    try? FileManager.default.removeItem(at: destination)
                    photoImportingTransferIDs.remove(transferID)
                    guard pendingMediaImportDownload?.transferID == transferID else { return }
                    pendingMediaImportDownload = nil
                    mediaImportSettings.importedCount += 1
                    advanceMediaImport()
                } catch {
                    photoImportingTransferIDs.remove(transferID)
                    if pendingMediaImportDownload?.transferID == transferID {
                        failMediaImport(error.localizedDescription)
                    }
                }
            }
            return
        }
        do {
            try mediaImportLedger.record(
                pending.entry,
                destination: destination.deletingLastPathComponent(),
                peerID: pending.peerID
            )
            pendingMediaImportDownload = nil
            mediaImportSettings.importedCount += 1
            advanceMediaImport()
        } catch {
            failMediaImport(error.localizedDescription)
        }
    }

    private func failMediaImport(_ message: String) {
        mediaImportSettings.lastError = message
        pendingMediaImportList = nil
        if let pendingMediaImportDownload {
            fileTransferServer.cancelExpectedBrowserUpload(transferId: pendingMediaImportDownload.transferID)
        }
        pendingMediaImportDownload = nil
        mediaImportQueue.removeAll()
        mediaImportHasMore = false
        mediaImportSettings.isImporting = false
    }

    private func skipMediaImport(_ pending: PendingMediaImportDownload, directory: URL, message: String) {
        do {
            try mediaImportLedger.recordFailure(pending.entry, destination: directory, peerID: pending.peerID)
        } catch {
            photoImportRetryAfter = .distantFuture
            failMediaImport(error.localizedDescription)
            return
        }
        guard pendingMediaImportDownload?.transferID == pending.transferID else { return }
        fileTransferServer.cancelExpectedBrowserUpload(transferId: pending.transferID)
        pendingMediaImportDownload = nil
        mediaImportSettings.lastError = String(localized: "Some files could not be imported. They will not be downloaded again automatically.") + " " + message
        advanceMediaImport()
    }

}
