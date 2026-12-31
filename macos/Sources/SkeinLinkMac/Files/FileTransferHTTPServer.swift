import Foundation
import CryptoKit
import Darwin
import os
import Network
import Security
import UniformTypeIdentifiers

let skeinLinkFileServerPort = 57_997
private let fileTransferChunkSize = 1024 * 1024
private let fileTransferProgressInterval: TimeInterval = 0.1
private let fileTransferCheckpointInterval: Int64 = 16 * 1024 * 1024

enum FileTransferServerError: Error, LocalizedError {
    case invalidFile
    case invalidRequest
    case listenerUnavailable
    case invalidFolderArchive

    var errorDescription: String? {
        switch self {
        case .invalidFile: return "The selected file is not readable"
        case .invalidRequest: return "Invalid file transfer request"
        case .listenerUnavailable: return "The file server is not available"
        case .invalidFolderArchive: return "The received folder archive is invalid"
        }
    }
}

private struct PendingDownload {
    let transferId: String
    let token: String
    let url: URL
    let fileName: String
    let mimeType: String
    let sizeBytes: Int64
    let sha256: String
}

private final class TransferControl {
    private let lock = NSLock()
    private var paused = false
    private var cancelled = false

    var isPaused: Bool { lock.withLock { paused } }
    var isCancelled: Bool { lock.withLock { cancelled } }
    func pause() { lock.withLock { paused = true } }
    func resume() { lock.withLock { paused = false } }
    func cancel() { lock.withLock { cancelled = true; paused = false } }
}

enum BrowserUploadPurpose: String, Codable {
    case download
    case preview
    case sync
    case mediaImport
}

private struct ExpectedBrowserUpload {
    let requestId: String
    let transferId: String
    let fileName: String
    let sizeBytes: Int64
    let isDirectory: Bool
    let purpose: BrowserUploadPurpose
    let createdAt: Date
}

private struct PartialUpload {
    let temporary: URL
    let destination: URL
    let fileName: String
    let mimeType: String
    let totalBytes: Int64
    let sha256: String
    let isFolderArchive: Bool
    let purpose: BrowserUploadPurpose
    let browserRequestId: String?
    let ownerGeneration: String
}

private struct CompletedUpload {
    let fileName: String
    let totalBytes: Int64
    let sha256: String
    let completedAt: Date
}

final class UploadReservationTable {
    private let lock = NSLock()
    private var owners: [String: UUID] = [:]

    func reserve(_ transferId: String) -> UUID? {
        lock.withLock {
            guard owners[transferId] == nil else { return nil }
            let owner = UUID()
            owners[transferId] = owner
            return owner
        }
    }

    func owns(_ transferId: String, owner: UUID) -> Bool {
        lock.withLock { owners[transferId] == owner }
    }

    func release(_ transferId: String, owner: UUID) {
        lock.withLock {
            if owners[transferId] == owner { owners.removeValue(forKey: transferId) }
        }
    }

    func cancel(_ transferId: String) {
        _ = lock.withLock { owners.removeValue(forKey: transferId) }
    }

    func clear() {
        lock.withLock { owners.removeAll() }
    }
}

private struct HTTPRequest {
    let method: String
    let path: String
    let headers: [String: String]
    let initialBody: Data
}

final class FileTransferHTTPServer {
    var onError: ((String) -> Void)?
    var onBrowserPreviewReady: ((String, URL) -> Void)?
    var onBrowserPreviewFailed: ((String, String) -> Void)?
    var onSyncFolderPackageReady: ((URL) throws -> Void)?
    var onMediaImportReady: ((String, URL) -> Void)?

    private let queue = DispatchQueue(label: "SkeinLinkMac.files")
    private let archiveQueue = DispatchQueue(label: "SkeinLinkMac.files.archive", qos: .utility)
    private let pendingLock = NSLock()
    private var pendingDownloads: [String: PendingDownload] = [:]
    private var expectedBrowserUploads: [String: ExpectedBrowserUpload] = [:]
    private var transferControls: [String: TransferControl] = [:]
    private var transferConnections: [String: NWConnection] = [:]
    private var transferTemporaryFiles: [String: URL] = [:]
    private var partialUploads: [String: PartialUpload] = [:]
    private var completedUploads: [String: CompletedUpload] = [:]
    private var cancelledTransferIds = Set<String>()
    private let uploadReservations = UploadReservationTable()
    private let uploadLedger: FileTransferLedger
    private let outgoingLedger: OutgoingFileOfferLedger
    private var listener: NWListener?
    private let logger = Logger(subsystem: "com.skeinlink.mac", category: "FileTransfer")
    private weak var store: FileTransferStore?
    private let storageSettings: FileStorageSettingsStore
    private let mediaImportSettings: MediaImportSettingsStore
    private let peerNameProvider: () -> String
    @MainActor private var retryingOutgoing: Set<String> = []

    @MainActor
    init(
        store: FileTransferStore,
        storageSettings: FileStorageSettingsStore,
        mediaImportSettings: MediaImportSettingsStore = MediaImportSettingsStore(),
        uploadLedger: FileTransferLedger = FileTransferLedger(),
        outgoingLedger: OutgoingFileOfferLedger = OutgoingFileOfferLedger(),
        peerNameProvider: @escaping () -> String
    ) {
        self.store = store
        self.storageSettings = storageSettings
        self.mediaImportSettings = mediaImportSettings
        self.uploadLedger = uploadLedger
        self.outgoingLedger = outgoingLedger
        self.peerNameProvider = peerNameProvider
        restoreUploadLedger()
        restoreOutgoingLedger()
    }

    @MainActor
    private func restoreOutgoingLedger() {
        for entry in outgoingLedger.allEntries() {
            if let item = store?.items.first(where: { $0.id == entry.transferId }),
               item.state == .cancelled || item.state == .completed {
                outgoingLedger.remove(transferId: entry.transferId)
                store?.releaseSource(id: entry.transferId)
                continue
            }
            let source = URL(fileURLWithPath: entry.retainedPath)
            guard
                !entry.transferId.isEmpty,
                !entry.token.isEmpty,
                entry.fileName == Self.sanitizeFileName(entry.fileName),
                entry.sizeBytes >= 0,
                Self.isSHA256(entry.sha256),
                (try? Self.sha256Hex(of: source)) == entry.sha256
            else {
                store?.fail(id: entry.transferId, error: "Retained upload source is missing or changed")
                store?.releaseSource(id: entry.transferId)
                outgoingLedger.remove(transferId: entry.transferId)
                continue
            }
            pendingDownloads[entry.token] = PendingDownload(
                transferId: entry.transferId,
                token: entry.token,
                url: source,
                fileName: entry.fileName,
                mimeType: entry.mimeType,
                sizeBytes: entry.sizeBytes,
                sha256: entry.sha256
            )
            let control = TransferControl()
            if entry.userPaused == true { control.pause() }
            transferControls[entry.transferId] = control
            if entry.recordsHistory != false {
                    store?.begin(FileTransferItem(
                        id: entry.transferId, fileName: entry.fileName, mimeType: entry.mimeType,
                        sizeBytes: entry.sizeBytes, direction: .sent, peerName: entry.peerName,
                        progress: 0, state: entry.failure != nil ? .failed : (entry.userPaused == true ? .paused : .waiting),
                        timestamp: entry.createdAt, error: entry.failure,
                        localPath: entry.retainedPath, retainedBytes: entry.sizeBytes
                    ))
            }
        }
    }

    private func restoreUploadLedger() {
        for entry in uploadLedger.allEntries() {
            guard
                !entry.transferId.isEmpty,
                entry.transferId.count <= 128,
                entry.fileName == Self.sanitizeFileName(entry.fileName),
                entry.totalBytes >= 0,
                Self.isSHA256(entry.sha256),
                let purpose = BrowserUploadPurpose(rawValue: entry.purpose)
            else {
                uploadLedger.remove(transferId: entry.transferId)
                continue
            }
            switch entry.state {
            case .partial:
                guard let partial = restorePartialUpload(entry, purpose: purpose) else {
                    uploadLedger.remove(transferId: entry.transferId)
                    continue
                }
                partialUploads[entry.transferId] = partial
            case .publishing:
                if purpose != .sync { recoverPublishingUpload(entry, purpose: purpose) }
            case .completed:
                completedUploads[entry.transferId] = CompletedUpload(
                    fileName: entry.fileName,
                    totalBytes: entry.totalBytes,
                    sha256: entry.sha256,
                    completedAt: entry.updatedAt
                )
            case .failed, .cancelled:
                continue
            }
        }
    }

    func replayPendingSyncPackages() {
        let entries = uploadLedger.allEntries()
            .filter { $0.state == .publishing && $0.purpose == BrowserUploadPurpose.sync.rawValue }
        archiveQueue.async { [weak self] in
            entries.forEach { self?.recoverPublishingUpload($0, purpose: .sync) }
        }
    }

    private func restorePartialUpload(
        _ entry: FileTransferLedgerEntry,
        purpose: BrowserUploadPurpose
    ) -> PartialUpload? {
        let temporary = URL(fileURLWithPath: entry.temporaryPath)
        let destination = URL(fileURLWithPath: entry.destinationPath)
        guard
            entry.confirmedOffset >= 0,
            entry.confirmedOffset <= entry.totalBytes,
            Self.isSHA256(entry.prefixSHA256),
            let size = try? temporary.resourceValues(forKeys: [.fileSizeKey]).fileSize,
            Int64(size) >= entry.confirmedOffset
        else { return nil }
        do {
            if Int64(size) != entry.confirmedOffset {
                let handle = try FileHandle(forWritingTo: temporary)
                try handle.truncate(atOffset: UInt64(entry.confirmedOffset))
                try handle.synchronize()
                try handle.close()
            }
            guard try Self.sha256Hex(of: temporary, byteCount: entry.confirmedOffset) == entry.prefixSHA256 else {
                return nil
            }
        } catch {
            return nil
        }
        return PartialUpload(
            temporary: temporary,
            destination: destination,
            fileName: entry.fileName,
            mimeType: entry.mimeType,
            totalBytes: entry.totalBytes,
            sha256: entry.sha256,
            isFolderArchive: entry.isFolderArchive,
            purpose: purpose,
            browserRequestId: entry.browserRequestId,
            ownerGeneration: entry.ownerGeneration
        )
    }

    private func recoverPublishingUpload(
        _ entry: FileTransferLedgerEntry,
        purpose: BrowserUploadPurpose
    ) {
        let temporary = URL(fileURLWithPath: entry.temporaryPath)
        let destination = URL(fileURLWithPath: entry.destinationPath)
        do {
            if FileManager.default.fileExists(atPath: destination.path) {
                if !entry.isFolderArchive {
                    guard try Self.sha256Hex(of: destination) == entry.sha256 else {
                        throw FileTransferServerError.invalidFile
                    }
                }
            } else {
                guard
                    let size = try temporary.resourceValues(forKeys: [.fileSizeKey]).fileSize,
                    Int64(size) == entry.totalBytes,
                    try Self.sha256Hex(of: temporary) == entry.sha256
                else {
                    throw FileTransferServerError.invalidFile
                }
                if entry.isFolderArchive {
                    try Self.extractFolderArchive(temporary, to: destination)
                } else {
                    try FileManager.default.moveItem(at: temporary, to: destination)
                }
            }
            if purpose == .sync {
                guard let onSyncFolderPackageReady else { throw FileTransferServerError.invalidRequest }
                try onSyncFolderPackageReady(destination)
            }
            try uploadLedger.complete(transferId: entry.transferId)
            pendingLock.withLock {
                completedUploads[entry.transferId] = CompletedUpload(
                    fileName: entry.fileName,
                    totalBytes: entry.totalBytes,
                    sha256: entry.sha256,
                    completedAt: Date()
                )
            }
            if purpose == .preview {
                onBrowserPreviewReady?(entry.transferId, destination)
            } else if purpose == .mediaImport {
                onMediaImportReady?(entry.transferId, destination)
            }
        } catch {
            if purpose == .sync, error is CancellationError {
                discardSupersededSyncPublication(transferId: entry.transferId, temporary: temporary, destination: destination)
            } else if purpose == .sync, Self.isRetriableSyncPublicationError(error) {
                onError?(error.localizedDescription)
            } else {
                if purpose == .sync { try? FileManager.default.removeItem(at: destination) }
                uploadLedger.terminate(
                    transferId: entry.transferId,
                    state: .failed,
                    result: error.localizedDescription
                )
            }
        }
    }

    @MainActor
    func start(
        identity: SecIdentity,
        enrollmentStore: EnrollmentStore,
        serviceName: String
    ) throws {
        guard listener == nil else { return }
        restoreOutgoingLedger()
        guard let secIdentity = sec_identity_create(identity) else {
            throw MacIdentityError.noIdentityInImportResult
        }
        let tlsOptions = NWProtocolTLS.Options()
        let securityOptions = tlsOptions.securityProtocolOptions
        sec_protocol_options_set_local_identity(securityOptions, secIdentity)
        sec_protocol_options_set_peer_authentication_required(securityOptions, true)
        sec_protocol_options_set_verify_block(securityOptions, { _, trust, complete in
            guard let fingerprint = Self.peerFingerprint(from: trust) else {
                complete(false)
                return
            }
            complete(enrollmentStore.allowsFeature(fingerprint))
        }, queue)

        let tcpOptions = NWProtocolTCP.Options()
        tcpOptions.noDelay = true
        let parameters = NWParameters(tls: tlsOptions, tcp: tcpOptions)
        parameters.includePeerToPeer = false
        guard let port = NWEndpoint.Port(rawValue: UInt16(skeinLinkFileServerPort)) else {
            throw FileTransferServerError.listenerUnavailable
        }
        let listener = try NWListener(using: parameters, on: port)
        listener.service = NWListener.Service(name: "\(serviceName)-files", type: "_skeinlink._tcp")
        listener.newConnectionHandler = { [weak self] connection in self?.accept(connection) }
        listener.stateUpdateHandler = { [weak self, weak listener] state in
            if case let .failed(error) = state, self?.listener === listener {
                self?.listener = nil
                self?.onError?("File transfer server stopped: \(error.localizedDescription)")
            }
        }
        self.listener = listener
        logger.notice("File server listening on port \(port.rawValue, privacy: .public)")
        listener.start(queue: queue)
    }

    func stop() {
        listener?.cancel()
        listener = nil
        let cleanup = pendingLock.withLock { () -> ([NWConnection], [URL]) in
            let connections = Array(transferConnections.values)
            let temporaryFiles: [URL] = []
            pendingDownloads.removeAll()
            expectedBrowserUploads.removeAll()
            transferControls.removeAll()
            transferConnections.removeAll()
            transferTemporaryFiles.removeAll()
            cancelledTransferIds.removeAll()
            return (connections, temporaryFiles)
        }
        cleanup.0.forEach { $0.cancel() }
        uploadReservations.clear()
        cleanup.1.forEach { try? FileManager.default.removeItem(at: $0) }
    }

    @MainActor
    func pause(transferId: String) {
        do { try outgoingLedger.setPaused(transferId: transferId, paused: true) }
        catch { Task { @MainActor in self.onError?(error.localizedDescription) }; return }
        pendingLock.withLock { transferControls[transferId]?.pause() }
        store?.pause(id: transferId)
    }

    @MainActor
    func resume(transferId: String) async {
        if let entry = outgoingLedger.allEntries().first(where: { $0.transferId == transferId }), entry.failure != nil {
            guard retryingOutgoing.insert(transferId).inserted else { return }
            defer { retryingOutgoing.remove(transferId) }
            do {
                _ = try await offer(fileURL: URL(fileURLWithPath: entry.retainedPath), peerName: entry.peerName,
                                    peerId: entry.peerId, mimeTypeOverride: entry.mimeType)
                cancel(transferId: transferId)
            } catch { onError?(error.localizedDescription) }
            return
        }
        do { try outgoingLedger.setPaused(transferId: transferId, paused: false) }
        catch { Task { @MainActor in self.onError?(error.localizedDescription) }; return }
        pendingLock.withLock { transferControls[transferId]?.resume() }
        store?.resume(id: transferId)
        if outgoingLedger.allEntries().contains(where: { $0.transferId == transferId }) {
            store?.waiting(id: transferId)
        }
    }

    func cancel(transferId: String) {
        uploadReservations.cancel(transferId)
        let result = pendingLock.withLock { () -> (NWConnection?, URL?) in
            transferControls[transferId]?.cancel()
            cancelledTransferIds.insert(transferId)
            pendingDownloads = pendingDownloads.filter { $0.value.transferId != transferId }
            let partial = partialUploads.removeValue(forKey: transferId)?.temporary
            return (transferConnections.removeValue(forKey: transferId), partial ?? transferTemporaryFiles.removeValue(forKey: transferId))
        }
        result.0?.cancel()
        if let temporary = result.1 { try? FileManager.default.removeItem(at: temporary) }
        uploadLedger.terminate(transferId: transferId, state: .cancelled, result: "cancelled")
        outgoingLedger.remove(transferId: transferId)
        Task { @MainActor in
            self.store?.cancel(id: transferId)
            self.store?.releaseSource(id: transferId)
        }
    }

    @MainActor
    func clearFinishedHistory() {
        guard let store else { return }
        let ids = Set(store.items.filter { !$0.state.isUnfinished }.map(\.id))
        let removed = Set(ids.filter { outgoingLedger.remove(transferId: $0) })
        let connections = pendingLock.withLock { () -> [NWConnection] in
            pendingDownloads = pendingDownloads.filter { !removed.contains($0.value.transferId) }
            return removed.compactMap { id in
                transferControls.removeValue(forKey: id)?.cancel()
                return transferConnections.removeValue(forKey: id)
            }
        }
        connections.forEach { $0.cancel() }
        store.clearFinished(ids: removed)
    }

    func discardPendingOutgoing() {
        let entries = outgoingLedger.allEntries()
        let connections = pendingLock.withLock { () -> [NWConnection] in
            let active = Array(transferConnections.values)
            transferControls.values.forEach { $0.cancel() }
            pendingDownloads.removeAll()
            transferControls.removeAll()
            transferConnections.removeAll()
            return active
        }
        connections.forEach { $0.cancel() }
        entries.forEach { outgoingLedger.remove(transferId: $0.transferId) }
        Task { @MainActor in
            for entry in entries {
                self.store?.cancel(id: entry.transferId)
                self.store?.releaseSource(id: entry.transferId)
            }
        }
    }

    func interruptActiveTransfers() {
        let connections = pendingLock.withLock { Array(transferConnections.values) }
        connections.forEach { $0.cancel() }
    }

    func expectBrowserUpload(
        requestId: String,
        transferId: String,
        fileName: String,
        sizeBytes: Int64,
        isDirectory: Bool,
        purpose: BrowserUploadPurpose = .download
    ) {
        let expected = ExpectedBrowserUpload(
            requestId: requestId,
            transferId: transferId,
            fileName: Self.sanitizeFileName(fileName),
            sizeBytes: sizeBytes,
            isDirectory: isDirectory,
            purpose: purpose,
            createdAt: Date()
        )
        pendingLock.withLock {
            let cutoff = Date().addingTimeInterval(-600)
            expectedBrowserUploads = expectedBrowserUploads.filter { $0.value.createdAt >= cutoff }
            expectedBrowserUploads[transferId] = expected
        }
    }

    func cancelExpectedBrowserUpload(transferId: String) {
        pendingLock.withLock { _ = expectedBrowserUploads.removeValue(forKey: transferId) }
    }

    func browserUploadLastActivity(transferId: String) -> Date? {
        uploadLedger.entry(for: transferId)?.updatedAt
    }

    func stage(fileURL: URL) throws -> (token: String, fileName: String, mimeType: String, sizeBytes: Int64) {
        let values = try fileURL.resourceValues(forKeys: [.isRegularFileKey, .fileSizeKey, .contentTypeKey])
        guard values.isRegularFile == true, let fileSize = values.fileSize, fileSize >= 0 else {
            throw FileTransferServerError.invalidFile
        }
        let token = UUID().uuidString
        let fileName = Self.sanitizeFileName(fileURL.lastPathComponent)
        let mimeType = values.contentType?.preferredMIMEType ?? "application/octet-stream"
        let pending = PendingDownload(
            transferId: UUID().uuidString,
            token: token,
            url: fileURL,
            fileName: fileName,
            mimeType: mimeType,
            sizeBytes: Int64(fileSize),
            sha256: try Self.sha256Hex(of: fileURL)
        )
        pendingLock.withLock {
            pendingDownloads[token] = pending
        }
        return (token, fileName, mimeType, Int64(fileSize))
    }

    @MainActor
    func offer(
        fileURL: URL,
        peerName: String,
        peerId: String? = nil,
        mimeTypeOverride: String? = nil,
        recordsHistory: Bool = true
    ) async throws -> Message {
        let accessed = fileURL.startAccessingSecurityScopedResource()
        defer { if accessed { fileURL.stopAccessingSecurityScopedResource() } }
        let values = try fileURL.resourceValues(forKeys: [.isRegularFileKey, .fileSizeKey, .contentTypeKey])
        guard values.isRegularFile == true, let fileSize = values.fileSize, fileSize >= 0 else {
            throw FileTransferServerError.invalidFile
        }
        let transferId = UUID().uuidString
        let token = UUID().uuidString
        let fileName = Self.sanitizeFileName(fileURL.lastPathComponent)
        let mimeType = mimeTypeOverride ?? values.contentType?.preferredMIMEType ?? "application/octet-stream"
        let ledger = outgoingLedger
        let control = TransferControl()
        pendingLock.withLock { transferControls[transferId] = control }
        if recordsHistory {
            store?.begin(FileTransferItem(
                id: transferId, fileName: fileName, mimeType: mimeType, sizeBytes: Int64(fileSize),
                direction: .sent, peerName: peerName, progress: 0, state: .preparing,
                timestamp: Date(), localPath: fileURL.path
            ))
        }
        let durable: OutgoingFileOfferEntry
        do {
            durable = try await Task.detached(priority: .utility) {
                try ledger.retain(
                    fileURL: fileURL,
                    transferId: transferId,
                    token: token,
                    fileName: fileName,
                    mimeType: mimeType,
                    peerName: peerName,
                    peerId: peerId,
                    recordsHistory: recordsHistory,
                    checkCancelled: { if control.isCancelled { throw CancellationError() } }
                )
            }.value
            if control.isCancelled {
                outgoingLedger.remove(transferId: transferId)
                throw CancellationError()
            }
        } catch {
            pendingLock.withLock { _ = transferControls.removeValue(forKey: transferId) }
            store?.fail(id: transferId, error: error.localizedDescription)
            throw error
        }
        let pending = PendingDownload(
            transferId: durable.transferId,
            token: durable.token,
            url: URL(fileURLWithPath: durable.retainedPath),
            fileName: durable.fileName,
            mimeType: durable.mimeType,
            sizeBytes: durable.sizeBytes,
            sha256: durable.sha256
        )
        pendingLock.withLock {
            pendingDownloads[token] = pending
            transferControls[transferId] = control
        }
        if recordsHistory {
            store?.begin(
                FileTransferItem(
                    id: transferId,
                    fileName: fileName,
                    mimeType: mimeType,
                    sizeBytes: durable.sizeBytes,
                    direction: .sent,
                    peerName: peerName,
                    progress: 0,
                    state: .waiting,
                    timestamp: Date(),
                    error: nil,
                    localPath: fileURL.path,
                    retainedBytes: durable.sizeBytes
                )
            )
        }
        return .fileOffer(
            transferId: transferId,
            fileName: fileName,
            mimeType: mimeType,
            sizeBytes: durable.sizeBytes,
            downloadToken: token,
            serverPort: skeinLinkFileServerPort
        )
    }

    @MainActor
    func applyResult(
        transferId: String,
        success: Bool,
        error: String?
    ) {
        let cancelled = pendingLock.withLock { cancelledTransferIds.remove(transferId) != nil }
        if cancelled || error == "cancelled" {
            store?.cancel(id: transferId)
        } else if success {
            store?.complete(id: transferId)
        } else {
            let reason = error ?? "Android could not save the file"
            store?.fail(id: transferId, error: reason)
            if outgoingLedger.allEntries().contains(where: { $0.transferId == transferId && $0.recordsHistory != false }) {
                do { try outgoingLedger.setFailure(transferId: transferId, error: reason) }
                catch { onError?(error.localizedDescription) }
                pendingLock.withLock { transferControls[transferId]?.pause() }
                return
            }
        }
        pendingLock.withLock {
            pendingDownloads = pendingDownloads.filter { $0.value.transferId != transferId }
            transferControls.removeValue(forKey: transferId)
            transferConnections.removeValue(forKey: transferId)
        }
        outgoingLedger.remove(transferId: transferId)
        store?.releaseSource(id: transferId)
    }

    func bindStorageUpload(
        transferId: String,
        requestId: String,
        destinationDirectoryId: String
    ) throws -> Message {
        let entry = try outgoingLedger.bindStorageUpload(
            transferId: transferId,
            requestId: requestId,
            destinationDirectoryId: destinationDirectoryId
        )
        guard let message = Self.message(for: entry) else {
            throw FileTransferServerError.invalidRequest
        }
        return message
    }

    func pendingOfferMessages(peerId: String? = nil) -> [Message] {
        outgoingLedger.allEntries().filter {
            $0.userPaused != true && ($0.peerId == nil || $0.peerId == peerId)
        }.compactMap(Self.message(for:))
    }

    @MainActor
    func failOffer(
        _ message: Message,
        error: String
    ) {
        guard case let .fileOffer(transferId, _, _, _, _, _) = message else { return }
        store?.waiting(id: transferId)
    }

    private func accept(_ connection: NWConnection) {
        logger.info("Incoming file connection from \(String(describing: connection.endpoint), privacy: .public)")
        connection.stateUpdateHandler = { [weak self, weak connection] state in
            guard let self, let connection else { return }
            switch state {
            case .ready:
                self.receiveHeaders(connection, buffer: Data())
            case let .failed(error):
                self.logger.error("File connection failed: \(String(describing: error), privacy: .public)")
                connection.cancel()
            case .cancelled:
                connection.cancel()
            default:
                break
            }
        }
        connection.start(queue: queue)
    }

    private func receiveHeaders(
        _ connection: NWConnection,
        buffer: Data
    ) {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 32 * 1024) { [weak self] data, _, complete, error in
            guard let self else { return }
            if error != nil || complete && data == nil {
                connection.cancel()
                return
            }
            var next = buffer
            if let data { next.append(data) }
            guard next.count <= 64 * 1024 else {
                self.respond(connection, status: "431 Request Header Fields Too Large")
                return
            }
            if let request = self.parseRequest(next) {
                self.route(request, connection: connection)
            } else {
                self.receiveHeaders(connection, buffer: next)
            }
        }
    }

    private func parseRequest(_ data: Data) -> HTTPRequest? {
        let separator = Data("\r\n\r\n".utf8)
        guard let range = data.range(of: separator) else { return nil }
        guard let headerText = String(data: data[..<range.lowerBound], encoding: .utf8) else { return nil }
        let lines = headerText.components(separatedBy: "\r\n")
        guard let requestLine = lines.first else { return nil }
        let requestParts = requestLine.split(separator: " ")
        guard requestParts.count == 3 else { return nil }
        var headers: [String: String] = [:]
        for line in lines.dropFirst() {
            guard let colon = line.firstIndex(of: ":") else { continue }
            headers[String(line[..<colon]).lowercased()] = String(line[line.index(after: colon)...]).trimmingCharacters(in: .whitespaces)
        }
        return HTTPRequest(
            method: String(requestParts[0]),
            path: String(requestParts[1]),
            headers: headers,
            initialBody: Data(data[range.upperBound...])
        )
    }

    private func route(
        _ request: HTTPRequest,
        connection: NWConnection
    ) {
        let prefix = "/v1/files/"
        guard request.path.hasPrefix(prefix) else {
            respond(connection, status: "404 Not Found")
            return
        }
        let token = String(request.path.dropFirst(prefix.count))
        guard !token.isEmpty, !token.contains("/"), !token.contains("?") else {
            respond(connection, status: "400 Bad Request")
            return
        }
        switch request.method {
        case "GET": serve(request, token: token, connection: connection)
        case "HEAD": reportUploadOffset(request, transferId: token, connection: connection)
        case "POST": receiveUpload(request, transferId: token, connection: connection)
        default: respond(connection, status: "405 Method Not Allowed")
        }
    }

    private func serve(
        _ request: HTTPRequest,
        token: String,
        connection: NWConnection
    ) {
        guard let pending = pendingLock.withLock({ pendingDownloads[token] }) else {
            respond(connection, status: "404 Not Found")
            return
        }
        guard let handle = try? FileHandle(forReadingFrom: pending.url) else {
            respond(connection, status: "410 Gone")
            return
        }
        let offset = Self.rangeStart(request.headers["range"]) ?? 0
        guard offset >= 0, offset <= pending.sizeBytes else {
            try? handle.close()
            respond(connection, status: "416 Range Not Satisfiable")
            return
        }
        do {
            try handle.seek(toOffset: UInt64(offset))
        } catch {
            try? handle.close()
            respond(connection, status: "500 Internal Server Error")
            return
        }
        guard
            let digest = try? Self.sha256Hex(of: pending.url),
            digest == pending.sha256,
            let prefixDigest = try? Self.sha256Hex(of: pending.url, byteCount: offset)
        else {
            try? handle.close()
            respond(connection, status: "410 Gone")
            return
        }
        pendingLock.withLock { transferConnections[pending.transferId] = connection }
        let control = pendingLock.withLock { transferControls[pending.transferId] }
        Task { @MainActor in
            if control?.isPaused != true { self.store?.activate(id: pending.transferId) }
        }
        let status = offset > 0 ? "206 Partial Content" : "200 OK"
        let contentRange = offset > 0 ? "Content-Range: bytes \(offset)-\(pending.sizeBytes - 1)/\(pending.sizeBytes)\r\n" : ""
        let header = Data(
            "HTTP/1.1 \(status)\r\nContent-Type: \(pending.mimeType)\r\nContent-Length: \(pending.sizeBytes - offset)\r\nX-Skein-SHA256: \(digest)\r\nX-Skein-Prefix-SHA256: \(prefixDigest)\r\n\(contentRange)Connection: close\r\n\r\n".utf8
        )
        connection.send(content: header, completion: .contentProcessed { [weak self] error in
            guard error == nil, let self else {
                try? handle.close()
                connection.cancel()
                return
            }
            self.sendFile(pending, handle: handle, sent: offset, lastProgressAt: 0, connection: connection)
        })
    }

    private static func message(for entry: OutgoingFileOfferEntry) -> Message? {
        switch entry.kind {
        case .fileOffer:
            return .fileOffer(
                transferId: entry.transferId,
                fileName: entry.fileName,
                mimeType: entry.mimeType,
                sizeBytes: entry.sizeBytes,
                downloadToken: entry.token,
                serverPort: skeinLinkFileServerPort
            )
        case .storageUpload:
            guard let requestId = entry.requestId,
                  let destinationDirectoryId = entry.destinationDirectoryId else { return nil }
            return .storageUploadRequest(
                requestId: requestId,
                transferId: entry.transferId,
                destinationDirectoryId: destinationDirectoryId,
                fileName: entry.fileName,
                mimeType: entry.mimeType,
                sizeBytes: entry.sizeBytes,
                downloadToken: entry.token,
                serverPort: skeinLinkFileServerPort
            )
        }
    }

    private func sendFile(
        _ pending: PendingDownload,
        handle: FileHandle,
        sent: Int64,
        lastProgressAt: TimeInterval,
        connection: NWConnection,
        prefetched: Data? = nil
    ) {
        var nextChunk: Data?
        let control = pendingLock.withLock { transferControls[pending.transferId] }
        if control?.isCancelled == true {
            try? handle.close()
            connection.cancel()
            finish(transferId: pending.transferId, connection: connection)
            return
        }
        if control?.isPaused == true {
            queue.asyncAfter(deadline: .now() + 0.1) { [weak self] in
                self?.sendFile(
                    pending,
                    handle: handle,
                    sent: sent,
                    lastProgressAt: lastProgressAt,
                    connection: connection,
                    prefetched: prefetched
                )
            }
            return
        }
        do {
            let remaining = pending.sizeBytes - sent
            if remaining == 0 {
                try handle.close()
                closeDownload(connection, transferId: pending.transferId)
                return
            }
            guard remaining > 0 else {
                throw FileTransferServerError.invalidFile
            }
            let data = try prefetched ?? handle.read(upToCount: Int(min(remaining, Int64(fileTransferChunkSize)))) ?? Data()
            guard !data.isEmpty else {
                throw FileTransferServerError.invalidFile
            }
            connection.send(content: data, completion: .contentProcessed { [weak self] error in
                guard let self, error == nil else {
                    try? handle.close()
                    connection.cancel()
                    self?.finish(transferId: pending.transferId, connection: connection)
                    Task { @MainActor in self?.store?.waiting(id: pending.transferId) }
                    return
                }
                let totalSent = sent + Int64(data.count)
                let now = ProcessInfo.processInfo.systemUptime
                let shouldReport =
                    totalSent == pending.sizeBytes || now - lastProgressAt >= fileTransferProgressInterval
                if shouldReport {
                    Task { @MainActor in
                        self.store?.progress(id: pending.transferId, value: Double(totalSent) / Double(max(pending.sizeBytes, 1)))
                    }
                }
                self.sendFile(
                    pending,
                    handle: handle,
                    sent: totalSent,
                    lastProgressAt: shouldReport ? now : lastProgressAt,
                    connection: connection,
                    prefetched: nextChunk
                )
            })
            let readAhead = pending.sizeBytes - sent - Int64(data.count)
            nextChunk = readAhead > 0
                ? try? handle.read(upToCount: Int(min(readAhead, Int64(fileTransferChunkSize))))
                : nil
        } catch {
            try? handle.close()
            connection.cancel()
            finish(transferId: pending.transferId, connection: connection)
            Task { @MainActor in
                self.applyResult(transferId: pending.transferId, success: false, error: error.localizedDescription)
            }
        }
    }

    private func reportUploadOffset(
        _ request: HTTPRequest,
        transferId: String,
        connection: NWConnection
    ) {
        guard
            !transferId.isEmpty,
            transferId.count <= 128,
            let encodedName = request.headers["x-skein-filename"],
            let decodedName = Self.decodeBase64URL(encodedName),
            let rawName = String(data: decodedName, encoding: .utf8),
            let totalText = request.headers["x-skein-total-length"],
            let total = Int64(totalText),
            total >= 0,
            let sha256 = request.headers["x-skein-sha256"],
            Self.isSHA256(sha256)
        else {
            respond(connection, status: "400 Bad Request")
            return
        }
        let fileName = Self.sanitizeFileName(rawName)
        if retrySyncPublicationForCheckpoint(
            transferId: transferId, fileName: fileName, totalBytes: total, sha256: sha256,
            completion: { [weak self] stillPublishing in
                guard let self else { return }
                if stillPublishing { self.respond(connection, status: "503 Service Unavailable") }
                else { self.reportUploadOffset(request, transferId: transferId, connection: connection) }
            }
        ) { return }
        let persisted = uploadLedger.entry(for: transferId)
        let checkpoint = pendingLock.withLock { () -> (offset: Int64, url: URL?, digest: String?, completed: Bool)? in
            if let completed = completedUploads[transferId] {
                return completed.fileName == fileName && completed.totalBytes == total && completed.sha256 == sha256
                    ? (total, nil, completed.sha256, true)
                    : nil
            }
            guard let partial = partialUploads[transferId] else {
                return persisted == nil ? (0, nil, nil, false) : nil
            }
            guard
                partial.fileName == fileName,
                partial.totalBytes == total,
                partial.sha256 == sha256,
                let persisted,
                persisted.state == .partial,
                persisted.confirmedOffset >= 0,
                persisted.confirmedOffset <= total
            else { return nil }
            return (persisted.confirmedOffset, partial.temporary, persisted.prefixSHA256, false)
        }
        guard let checkpoint, checkpoint.offset >= 0, checkpoint.offset <= total else {
            respond(connection, status: "409 Conflict")
            return
        }
        let prefixDigest: String
        if let digest = checkpoint.digest {
            prefixDigest = digest
        } else if let url = checkpoint.url {
            guard let digest = try? Self.sha256Hex(of: url, byteCount: checkpoint.offset) else {
                respond(connection, status: "409 Conflict")
                return
            }
            prefixDigest = digest
        } else {
            prefixDigest = Self.emptySHA256
        }
        respond(
            connection,
            status: "200 OK",
            headers: [
                "X-Skein-Offset": String(checkpoint.offset),
                "X-Skein-Prefix-SHA256": prefixDigest,
                "X-Skein-Completed": checkpoint.completed ? "true" : "false"
            ]
        )
    }

    @discardableResult
    func retrySyncPublicationForCheckpoint(
        transferId: String,
        fileName: String,
        totalBytes: Int64,
        sha256: String,
        completion: @escaping (_ stillPublishing: Bool) -> Void
    ) -> Bool {
        guard let entry = uploadLedger.entry(for: transferId),
              entry.state == .publishing, entry.purpose == BrowserUploadPurpose.sync.rawValue,
              entry.fileName == fileName, entry.totalBytes == totalBytes, entry.sha256 == sha256 else { return false }
        archiveQueue.async { [weak self] in
            guard let self else { return }
            guard let owner = self.uploadReservations.reserve(transferId) else {
                completion(true)
                return
            }
            if let current = self.uploadLedger.entry(for: transferId), current.state == .publishing {
                self.recoverPublishingUpload(current, purpose: .sync)
            }
            self.uploadReservations.release(transferId, owner: owner)
            completion(self.uploadLedger.entry(for: transferId)?.state == .publishing)
        }
        return true
    }

    private func receiveUpload(
        _ request: HTTPRequest,
        transferId: String,
        connection: NWConnection
    ) {
        guard
            !transferId.isEmpty,
            transferId.count <= 128,
            let lengthText = request.headers["content-length"],
            let contentLength = Int64(lengthText),
            contentLength >= 0,
            let offsetText = request.headers["x-skein-offset"],
            let offset = Int64(offsetText),
            offset >= 0,
            let totalText = request.headers["x-skein-total-length"],
            let totalBytes = Int64(totalText),
            totalBytes >= offset,
            contentLength == totalBytes - offset,
            let sha256 = request.headers["x-skein-sha256"],
            Self.isSHA256(sha256),
            let encodedName = request.headers["x-skein-filename"],
            let decodedName = Self.decodeBase64URL(encodedName),
            let rawName = String(data: decodedName, encoding: .utf8)
        else {
            respond(connection, status: "400 Bad Request")
            return
        }
        let fileName = Self.sanitizeFileName(rawName)
        let mimeType = request.headers["content-type"] ?? "application/octet-stream"
        if let completed = pendingLock.withLock({ completedUploads[transferId] }) {
            let matches = completed.fileName == fileName && completed.totalBytes == totalBytes && completed.sha256 == sha256
            respond(connection, status: matches ? "201 Created" : "409 Conflict")
            return
        }
        let browserRequestId = request.headers["x-skein-browser-request-id"]
        let isFolderArchive = request.headers["x-skein-browser-folder"] == "1"
        guard let owner = uploadReservations.reserve(transferId) else {
            respond(connection, status: "423 Locked")
            return
        }
        let existingPartial = pendingLock.withLock { partialUploads[transferId] }
        let existingLedgerEntry = uploadLedger.entry(for: transferId)
        let expectedBrowserUpload = pendingLock.withLock { expectedBrowserUploads[transferId] }
        if browserRequestId != nil || expectedBrowserUpload != nil || isFolderArchive {
            guard
                let browserRequestId,
                (expectedBrowserUpload?.requestId == browserRequestId ||
                    existingPartial?.browserRequestId == browserRequestId),
                (expectedBrowserUpload?.fileName ?? existingPartial?.fileName) == fileName,
                (expectedBrowserUpload?.isDirectory ?? existingPartial?.isFolderArchive) == isFolderArchive,
                (expectedBrowserUpload?.purpose == .preview ||
                    expectedBrowserUpload?.isDirectory == true ||
                    expectedBrowserUpload?.sizeBytes == totalBytes ||
                    existingPartial?.totalBytes == totalBytes),
                (!isFolderArchive || mimeType == "application/x-skein-folder+zip")
            else {
                uploadReservations.release(transferId, owner: owner)
                respond(connection, status: "409 Conflict")
                return
            }
            pendingLock.withLock { _ = expectedBrowserUploads.removeValue(forKey: transferId) }
        }
        let looksLikeSync = mimeType == skeinLinkSyncPackageMIME || fileName.hasSuffix(skeinLinkSyncPackageExtension)
        guard !looksLikeSync ||
                (mimeType == skeinLinkSyncPackageMIME && fileName.hasSuffix(skeinLinkSyncPackageExtension) &&
                    browserRequestId == nil && !isFolderArchive) else {
            uploadReservations.release(transferId, owner: owner)
            respond(connection, status: "409 Conflict")
            return
        }
        let uploadPurpose =
            existingPartial?.purpose ?? expectedBrowserUpload?.purpose ??
            (looksLikeSync ? .sync : .download)
        let destination: URL
        let temporary: URL
        let partial: PartialUpload
        do {
            if let existingPartial {
                guard
                    existingPartial.fileName == fileName,
                    existingPartial.mimeType == mimeType,
                    existingPartial.totalBytes == totalBytes,
                    existingPartial.sha256 == sha256,
                    existingPartial.isFolderArchive == isFolderArchive,
                    existingLedgerEntry?.state == .partial,
                    existingLedgerEntry?.confirmedOffset == offset,
                    (try existingPartial.temporary.resourceValues(forKeys: [.fileSizeKey]).fileSize).map(Int64.init) == offset
                else {
                    uploadReservations.release(transferId, owner: owner)
                    respond(connection, status: "409 Conflict")
                    return
                }
                destination = existingPartial.destination
                temporary = existingPartial.temporary
                try uploadLedger.claim(transferId: transferId, ownerGeneration: owner.uuidString)
                partial = PartialUpload(
                    temporary: existingPartial.temporary,
                    destination: existingPartial.destination,
                    fileName: existingPartial.fileName,
                    mimeType: existingPartial.mimeType,
                    totalBytes: existingPartial.totalBytes,
                    sha256: existingPartial.sha256,
                    isFolderArchive: existingPartial.isFolderArchive,
                    purpose: existingPartial.purpose,
                    browserRequestId: existingPartial.browserRequestId,
                    ownerGeneration: owner.uuidString
                )
            } else {
                guard offset == 0, existingLedgerEntry == nil else {
                    uploadReservations.release(transferId, owner: owner)
                    respond(connection, status: "409 Conflict")
                    return
                }
                destination = try destinationURL(
                    fileName: fileName,
                    isDirectory: isFolderArchive,
                    purpose: uploadPurpose
                )
                temporary = destination.deletingLastPathComponent()
                    .appendingPathComponent(".\(transferId).skeinpart")
                if FileManager.default.fileExists(atPath: temporary.path) {
                    try FileManager.default.removeItem(at: temporary)
                }
                partial = PartialUpload(
                    temporary: temporary,
                    destination: destination,
                    fileName: fileName,
                    mimeType: mimeType,
                    totalBytes: totalBytes,
                    sha256: sha256,
                    isFolderArchive: isFolderArchive,
                    purpose: uploadPurpose,
                    browserRequestId: browserRequestId,
                    ownerGeneration: owner.uuidString
                )
            }
            try FileManager.default.createDirectory(at: destination.deletingLastPathComponent(), withIntermediateDirectories: true)
            if !FileManager.default.fileExists(atPath: temporary.path) {
                FileManager.default.createFile(atPath: temporary.path, contents: nil)
            }
            if existingPartial == nil {
                let now = Date()
                try uploadLedger.begin(
                    FileTransferLedgerEntry(
                        transferId: transferId,
                        fileName: fileName,
                        mimeType: mimeType,
                        totalBytes: totalBytes,
                        sha256: sha256,
                        temporaryPath: temporary.path,
                        destinationPath: destination.path,
                        isFolderArchive: isFolderArchive,
                        purpose: uploadPurpose.rawValue,
                        browserRequestId: browserRequestId,
                        ownerGeneration: owner.uuidString,
                        confirmedOffset: 0,
                        prefixSHA256: Self.emptySHA256,
                        state: .partial,
                        terminalResult: nil,
                        createdAt: now,
                        updatedAt: now
                    )
                )
            }
            let handle = try FileHandle(forWritingTo: temporary)
            try handle.seekToEnd()
            let hasher = try Self.sha256Hasher(of: temporary, byteCount: offset)
            guard uploadReservations.owns(transferId, owner: owner) else {
                try? handle.close()
                connection.cancel()
                return
            }
            pendingLock.withLock {
                transferControls[transferId] = TransferControl()
                transferConnections[transferId] = connection
                transferTemporaryFiles[transferId] = temporary
                partialUploads[transferId] = partial
            }
            Task { @MainActor [weak self] in
                guard let self else {
                    try? handle.close()
                    try? FileManager.default.removeItem(at: temporary)
                    connection.cancel()
                    return
                }
                guard self.uploadReservations.owns(transferId, owner: owner) else {
                    try? handle.close()
                    connection.cancel()
                    return
                }
                if uploadPurpose == .download {
                    self.store?.begin(
                        FileTransferItem(
                            id: transferId,
                            fileName: fileName,
                            mimeType: mimeType,
                            sizeBytes: totalBytes,
                            direction: .received,
                            peerName: self.peerNameProvider(),
                            progress: totalBytes > 0 ? Double(offset) / Double(totalBytes) : 0,
                            state: .inProgress,
                            timestamp: Date(),
                            error: nil,
                            localPath: destination.path
                        )
                    )
                }
                self.queue.async { [weak self] in
                    self?.receiveBody(
                        request.initialBody,
                        remaining: contentLength,
                        total: totalBytes,
                        receivedBeforeRequest: offset,
                        transferId: transferId,
                        handle: handle,
                        temporary: temporary,
                        destination: destination,
                        isFolderArchive: isFolderArchive,
                        purpose: uploadPurpose,
                        connection: connection,
                        owner: owner,
                        hasher: hasher,
                        lastCheckpointOffset: offset
                    )
                }
            }
        } catch {
            uploadReservations.release(transferId, owner: owner)
            uploadLedger.terminate(
                transferId: transferId,
                state: .failed,
                result: error.localizedDescription
            )
            respond(connection, status: "500 Internal Server Error")
            reportUploadFailure(error, transferId: transferId, purpose: uploadPurpose)
        }
    }

    private func receiveBody(
        _ data: Data,
        remaining: Int64,
        total: Int64,
        receivedBeforeRequest: Int64,
        transferId: String,
        handle: FileHandle,
        temporary: URL,
        destination: URL,
        isFolderArchive: Bool,
        purpose: BrowserUploadPurpose,
        connection: NWConnection,
        owner: UUID,
        hasher: SHA256,
        lastCheckpointOffset: Int64,
        lastProgressAt: TimeInterval = 0
    ) {
        guard uploadReservations.owns(transferId, owner: owner) else {
            try? handle.close()
            connection.cancel()
            return
        }
        let control = pendingLock.withLock { transferControls[transferId] }
        if control?.isCancelled == true {
            failUpload(
                FileTransferServerError.invalidRequest,
                transferId: transferId,
                handle: handle,
                temporary: temporary,
                purpose: purpose,
                connection: connection,
                owner: owner
            )
            return
        }
        if control?.isPaused == true {
            queue.asyncAfter(deadline: .now() + 0.1) { [weak self] in
                self?.receiveBody(data, remaining: remaining, total: total,
                    receivedBeforeRequest: receivedBeforeRequest, transferId: transferId, handle: handle,
                    temporary: temporary, destination: destination, isFolderArchive: isFolderArchive,
                    purpose: purpose, connection: connection, owner: owner, hasher: hasher,
                    lastCheckpointOffset: lastCheckpointOffset, lastProgressAt: lastProgressAt)
            }
            return
        }
        let acceptedCount = min(Int64(data.count), remaining)
        var nextHasher = hasher
        if acceptedCount > 0 {
            do {
                let accepted = data.prefix(Int(acceptedCount))
                try handle.write(contentsOf: accepted)
                nextHasher.update(data: accepted)
            } catch {
                failUpload(
                    error,
                    transferId: transferId,
                    handle: handle,
                    temporary: temporary,
                    purpose: purpose,
                    connection: connection,
                    owner: owner
                )
                return
            }
        }
        let nextRemaining = remaining - acceptedCount
        let received = receivedBeforeRequest + (total - receivedBeforeRequest - nextRemaining)
        var nextCheckpointOffset = lastCheckpointOffset
        if received == total || received - lastCheckpointOffset >= fileTransferCheckpointInterval {
            do {
                try handle.synchronize()
                let checkpointHasher = nextHasher
                let prefixSHA256 = Self.hex(checkpointHasher.finalize())
                try uploadLedger.checkpoint(
                    transferId: transferId,
                    offset: received,
                    prefixSHA256: prefixSHA256
                )
                nextCheckpointOffset = received
            } catch {
                failUpload(
                    error,
                    transferId: transferId,
                    handle: handle,
                    temporary: temporary,
                    purpose: purpose,
                    connection: connection,
                    owner: owner
                )
                return
            }
        }
        let now = ProcessInfo.processInfo.systemUptime
        let shouldReportProgress =
            purpose == .download &&
            (nextRemaining == 0 || now - lastProgressAt >= fileTransferProgressInterval)
        if shouldReportProgress {
            Task { @MainActor in
                guard self.uploadReservations.owns(transferId, owner: owner) else { return }
                self.store?.progress(id: transferId, value: Double(received) / Double(max(total, 1)))
            }
        }
        if nextRemaining == 0 {
            do {
                guard uploadReservations.owns(transferId, owner: owner) else { return }
                try handle.synchronize()
                try handle.close()
                guard
                    let partial = pendingLock.withLock({ partialUploads[transferId] }),
                    try Self.sha256Hex(of: temporary) == partial.sha256
                else {
                    throw FileTransferServerError.invalidFile
                }
                let publish: () -> Void = { [weak self] in
                    guard let self else { return }
                    self.publishVerifiedUpload(
                        transferId: transferId,
                        total: total,
                        partial: partial,
                        handle: handle,
                        temporary: temporary,
                        destination: destination,
                        isFolderArchive: isFolderArchive,
                        purpose: purpose,
                        connection: connection,
                        owner: owner
                    )
                }
                if isFolderArchive {
                    archiveQueue.async(execute: publish)
                } else {
                    publish()
                }
            } catch {
                failUpload(
                    error,
                    transferId: transferId,
                    handle: handle,
                    temporary: temporary,
                    purpose: purpose,
                    connection: connection,
                    owner: owner
                )
            }
            return
        }
        connection.receive(minimumIncompleteLength: 1, maximumLength: Int(min(nextRemaining, Int64(fileTransferChunkSize)))) {
            [weak self] content, _, complete, error in
            guard let self else { return }
            guard error == nil, let content, !content.isEmpty, !complete || !content.isEmpty else {
                self.suspendUpload(
                    transferId: transferId,
                    handle: handle,
                    connection: connection,
                    owner: owner,
                    confirmedOffset: received,
                    hasher: nextHasher
                )
                return
            }
            self.receiveBody(
                content,
                remaining: nextRemaining,
                total: total,
                receivedBeforeRequest: receivedBeforeRequest,
                transferId: transferId,
                handle: handle,
                temporary: temporary,
                destination: destination,
                isFolderArchive: isFolderArchive,
                purpose: purpose,
                connection: connection,
                owner: owner,
                hasher: nextHasher,
                lastCheckpointOffset: nextCheckpointOffset,
                lastProgressAt: shouldReportProgress ? now : lastProgressAt
            )
        }
    }

    private func publishVerifiedUpload(
        transferId: String,
        total: Int64,
        partial: PartialUpload,
        handle: FileHandle,
        temporary: URL,
        destination: URL,
        isFolderArchive: Bool,
        purpose: BrowserUploadPurpose,
        connection: NWConnection,
        owner: UUID
    ) {
        guard uploadReservations.owns(transferId, owner: owner) else { return }
        do {
            try uploadLedger.markPublishing(transferId: transferId)
            if isFolderArchive {
                try Self.extractFolderArchive(temporary, to: destination) { [weak self] in
                    self?.uploadReservations.owns(transferId, owner: owner) == true
                }
            } else {
                try FileManager.default.moveItem(at: temporary, to: destination)
            }
            if purpose == .sync {
                guard let onSyncFolderPackageReady else { throw FileTransferServerError.invalidRequest }
                try onSyncFolderPackageReady(destination)
            }
            try uploadLedger.complete(transferId: transferId)
            guard uploadReservations.owns(transferId, owner: owner) else { return }
            pendingLock.withLock {
                partialUploads.removeValue(forKey: transferId)
                completedUploads[transferId] = CompletedUpload(
                    fileName: partial.fileName,
                    totalBytes: total,
                    sha256: partial.sha256,
                    completedAt: Date()
                )
            }
            respond(connection, status: "201 Created")
            Task { @MainActor in
                guard self.uploadReservations.owns(transferId, owner: owner) else { return }
                if purpose == .preview {
                    self.onBrowserPreviewReady?(transferId, destination)
                } else if purpose == .mediaImport {
                    self.onMediaImportReady?(transferId, destination)
                } else if purpose == .download {
                    self.store?.complete(id: transferId)
                }
                self.finish(transferId: transferId, owner: owner)
            }
        } catch {
            if purpose == .sync, error is CancellationError {
                discardSupersededSyncPublication(transferId: transferId, temporary: temporary, destination: destination)
                respond(connection, status: "503 Service Unavailable")
                finish(transferId: transferId, owner: owner)
                return
            }
            if let entry = uploadLedger.entry(for: transferId), entry.state == .publishing,
               !(purpose == .sync && error is CancellationError) {
                recoverPublishingUpload(entry, purpose: purpose)
                if uploadLedger.entry(for: transferId)?.state == .completed {
                    respond(connection, status: "201 Created")
                    Task { @MainActor in
                        if purpose == .download {
                            self.store?.complete(id: transferId)
                        }
                        self.finish(transferId: transferId, owner: owner)
                    }
                    return
                }
            }
            if purpose == .sync, Self.isRetriableSyncPublicationError(error) {
                respond(connection, status: "503 Service Unavailable")
                Task { @MainActor in
                    self.onError?(error.localizedDescription)
                    self.finish(transferId: transferId, owner: owner)
                }
                return
            }
            if purpose == .sync { try? FileManager.default.removeItem(at: destination) }
            failUpload(
                error,
                transferId: transferId,
                handle: handle,
                temporary: temporary,
                purpose: purpose,
                connection: connection,
                owner: owner
            )
        }
    }

    private func suspendUpload(
        transferId: String,
        handle: FileHandle,
        connection: NWConnection,
        owner: UUID,
        confirmedOffset: Int64,
        hasher: SHA256
    ) {
        guard uploadReservations.owns(transferId, owner: owner) else { return }
        do {
            try handle.synchronize()
            let checkpointHasher = hasher
            try uploadLedger.checkpoint(
                transferId: transferId,
                offset: confirmedOffset,
                prefixSHA256: Self.hex(checkpointHasher.finalize())
            )
            try handle.close()
        } catch {
            try? handle.close()
            uploadLedger.terminate(
                transferId: transferId,
                state: .failed,
                result: error.localizedDescription
            )
        }
        connection.cancel()
        pendingLock.withLock {
            transferConnections.removeValue(forKey: transferId)
            transferControls.removeValue(forKey: transferId)
            transferTemporaryFiles.removeValue(forKey: transferId)
        }
        uploadReservations.release(transferId, owner: owner)
        Task { @MainActor in self.store?.pause(id: transferId) }
    }

    private func failUpload(
        _ error: Error,
        transferId: String,
        handle: FileHandle,
        temporary: URL,
        purpose: BrowserUploadPurpose,
        connection: NWConnection,
        owner: UUID
    ) {
        guard uploadReservations.owns(transferId, owner: owner) else {
            try? handle.close()
            connection.cancel()
            return
        }
        try? handle.close()
        try? FileManager.default.removeItem(at: temporary)
        pendingLock.withLock { _ = partialUploads.removeValue(forKey: transferId) }
        uploadLedger.terminate(
            transferId: transferId,
            state: .failed,
            result: error.localizedDescription
        )
        reportUploadFailure(error, transferId: transferId, purpose: purpose)
        respond(connection, status: "500 Internal Server Error")
        finish(transferId: transferId, owner: owner)
    }

    private func finish(transferId: String, owner: UUID) {
        guard uploadReservations.owns(transferId, owner: owner) else { return }
        pendingLock.withLock {
            transferConnections.removeValue(forKey: transferId)
            transferControls.removeValue(forKey: transferId)
            transferTemporaryFiles.removeValue(forKey: transferId)
        }
        uploadReservations.release(transferId, owner: owner)
    }

    private func finish(transferId: String, connection: NWConnection) {
        pendingLock.withLock {
            guard transferConnections[transferId] === connection else { return }
            transferConnections.removeValue(forKey: transferId)
            if !pendingDownloads.values.contains(where: { $0.transferId == transferId }) {
                transferControls.removeValue(forKey: transferId)
            }
            transferTemporaryFiles.removeValue(forKey: transferId)
        }
    }

    private func closeDownload(_ connection: NWConnection, transferId: String) {
        connection.send(content: nil, contentContext: .finalMessage, isComplete: true, completion: .contentProcessed { [weak self] error in
            guard let self, error == nil else {
                connection.cancel()
                self?.finish(transferId: transferId, connection: connection)
                return
            }
            let timeout = DispatchWorkItem { [weak self] in
                connection.cancel()
                self?.finish(transferId: transferId, connection: connection)
            }
            self.queue.asyncAfter(deadline: .now() + 30, execute: timeout)
            connection.receive(minimumIncompleteLength: 1, maximumLength: 1) { [weak self] _, _, _, _ in
                timeout.cancel()
                connection.cancel()
                self?.finish(transferId: transferId, connection: connection)
            }
        })
    }

    private func reportUploadFailure(
        _ error: Error,
        transferId: String,
        purpose: BrowserUploadPurpose
    ) {
        Task { @MainActor in
            if purpose == .preview {
                self.onBrowserPreviewFailed?(transferId, error.localizedDescription)
            } else if purpose == .download {
                self.store?.fail(id: transferId, error: error.localizedDescription)
            }
        }
    }

    private func respond(
        _ connection: NWConnection,
        status: String,
        headers: [String: String] = [:]
    ) {
        let fields = headers.map { "\($0.key): \($0.value)\r\n" }.joined()
        let data = Data("HTTP/1.1 \(status)\r\n\(fields)Content-Length: 0\r\nConnection: close\r\n\r\n".utf8)
        connection.send(content: data, contentContext: .finalMessage, isComplete: true, completion: .contentProcessed { _ in
            connection.cancel()
        })
    }

    private static func peerFingerprint(from trust: sec_trust_t) -> [UInt8]? {
        let secTrust = sec_trust_copy_ref(trust).takeRetainedValue()
        guard
            let chain = SecTrustCopyCertificateChain(secTrust) as? [SecCertificate],
            let leaf = chain.first
        else { return nil }
        return sha256Fingerprint(derCertificate: SecCertificateCopyData(leaf) as Data)
    }

    private static func decodeBase64URL(_ value: String) -> Data? {
        var base64 = value.replacingOccurrences(of: "-", with: "+").replacingOccurrences(of: "_", with: "/")
        base64.append(String(repeating: "=", count: (4 - base64.count % 4) % 4))
        return Data(base64Encoded: base64)
    }

    static func rangeStart(_ value: String?) -> Int64? {
        guard let value, value.hasPrefix("bytes="), value.hasSuffix("-") else { return nil }
        return Int64(value.dropFirst("bytes=".count).dropLast())
    }

    static func isSHA256(_ value: String) -> Bool {
        value.count == 64 && value.allSatisfy { $0.isHexDigit }
    }

    static let emptySHA256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"

    private static func sha256Hasher(of url: URL, byteCount: Int64) throws -> SHA256 {
        guard byteCount >= 0 else { throw FileTransferServerError.invalidFile }
        let handle = try FileHandle(forReadingFrom: url)
        defer { try? handle.close() }
        var hasher = SHA256()
        var remaining = byteCount
        while remaining > 0 {
            let requested = Int(min(remaining, Int64(fileTransferChunkSize)))
            guard let data = try handle.read(upToCount: requested), !data.isEmpty else {
                throw FileTransferServerError.invalidFile
            }
            hasher.update(data: data)
            remaining -= Int64(data.count)
        }
        return hasher
    }

    private static func hex<D: Sequence>(_ digest: D) -> String where D.Element == UInt8 {
        digest.map { String(format: "%02x", $0) }.joined()
    }

    static func sha256Hex(of url: URL, byteCount: Int64? = nil) throws -> String {
        if let byteCount, byteCount < 0 { throw FileTransferServerError.invalidFile }
        let handle = try FileHandle(forReadingFrom: url)
        defer { try? handle.close() }
        var hasher = SHA256()
        var remaining = byteCount
        while remaining.map({ $0 > 0 }) ?? true {
            let requested = remaining.map { Int(min($0, Int64(fileTransferChunkSize))) }
                ?? fileTransferChunkSize
            guard let data = try handle.read(upToCount: requested), !data.isEmpty else { break }
            hasher.update(data: data)
            if let remainingBytes = remaining { remaining = remainingBytes - Int64(data.count) }
        }
        if let remaining, remaining != 0 { throw FileTransferServerError.invalidFile }
        return hex(hasher.finalize())
    }

    private static func sanitizeFileName(_ value: String) -> String {
        let separators = CharacterSet(charactersIn: "/\\")
        let last = value.components(separatedBy: separators).last ?? value
        let filtered = last.unicodeScalars.filter { !CharacterSet.controlCharacters.contains($0) }
        let clean = String(String.UnicodeScalarView(filtered)).trimmingCharacters(in: .whitespacesAndNewlines)
        return clean.isEmpty ? "File" : String(clean.prefix(240))
    }

    private func discardSupersededSyncPublication(transferId: String, temporary: URL, destination: URL) {
        try? FileManager.default.removeItem(at: temporary)
        try? FileManager.default.removeItem(at: destination)
        pendingLock.withLock { _ = partialUploads.removeValue(forKey: transferId) }
        uploadLedger.remove(transferId: transferId)
    }

    private static func isRetriableSyncPublicationError(_ error: Error) -> Bool {
        if error is CancellationError { return false }
        guard let syncError = error as? SyncFolderError else { return true }
        switch syncError {
        case .directoryUnavailable:
            return true
        case .invalidPackage, .invalidPath, .tooManyFiles, .packageTooLarge, .zipFailed:
            return false
        }
    }

    private func uniqueDownloadURL(fileName: String, isDirectory: Bool = false) throws -> URL {
        let downloads = try storageSettings.destinationDirectory()
        let original = downloads.appendingPathComponent(fileName)
        guard FileManager.default.fileExists(atPath: original.path) else { return original }
        if isDirectory {
            for index in 1...999 {
                let candidate = downloads.appendingPathComponent("\(fileName) (\(index))")
                if !FileManager.default.fileExists(atPath: candidate.path) { return candidate }
            }
            return downloads.appendingPathComponent("\(UUID().uuidString)-\(fileName)")
        }
        let extensionName = original.pathExtension
        let stem = original.deletingPathExtension().lastPathComponent
        for index in 1...999 {
            let candidateName = extensionName.isEmpty ? "\(stem) (\(index))" : "\(stem) (\(index)).\(extensionName)"
            let candidate = downloads.appendingPathComponent(candidateName)
            if !FileManager.default.fileExists(atPath: candidate.path) { return candidate }
        }
        return downloads.appendingPathComponent("\(UUID().uuidString)-\(fileName)")
    }

    private func destinationURL(
        fileName: String,
        isDirectory: Bool,
        purpose: BrowserUploadPurpose
    ) throws -> URL {
        if purpose == .download {
            return try uniqueDownloadURL(fileName: fileName, isDirectory: isDirectory)
        }
        if purpose == .mediaImport {
            guard !isDirectory else { throw FileTransferServerError.invalidRequest }
            let directory = mediaImportSettings.destinationURL
            var isDirectoryFlag: ObjCBool = false
            guard FileManager.default.fileExists(atPath: directory.path, isDirectory: &isDirectoryFlag),
                  isDirectoryFlag.boolValue else { throw FileStorageSettingsError.directoryUnavailable }
            let original = directory.appendingPathComponent(fileName)
            if !FileManager.default.fileExists(atPath: original.path) { return original }
            let stem = original.deletingPathExtension().lastPathComponent
            let ext = original.pathExtension
            for index in 1...999 {
                let name = ext.isEmpty ? "\(stem) (\(index))" : "\(stem) (\(index)).\(ext)"
                let candidate = directory.appendingPathComponent(name)
                if !FileManager.default.fileExists(atPath: candidate.path) { return candidate }
            }
            return directory.appendingPathComponent("\(UUID().uuidString)-\(fileName)")
        }
        if purpose == .sync {
            guard !isDirectory else { throw FileTransferServerError.invalidRequest }
            return FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
                .appendingPathComponent("Skein Link", isDirectory: true)
                .appendingPathComponent("IncomingSync", isDirectory: true)
                .appendingPathComponent(fileName)
        }
        guard !isDirectory else { throw FileTransferServerError.invalidRequest }
        return FileManager.default.temporaryDirectory
            .appendingPathComponent("SkeinLinkPreviews", isDirectory: true)
            .appendingPathComponent(UUID().uuidString, isDirectory: true)
            .appendingPathComponent(fileName)
    }

    static func extractFolderArchive(
        _ archive: URL,
        to destination: URL,
        limits: ZipArchiveLimits = ZipArchiveLimits(),
        timeout: TimeInterval = 120,
        shouldContinue: () -> Bool = { true }
    ) throws {
        let fileManager = FileManager.default
        try SafeZipArchive.validate(archive, limits: limits)
        let staging = destination.deletingLastPathComponent()
            .appendingPathComponent(".\(UUID().uuidString).skeinextract", isDirectory: true)
        do {
            try fileManager.createDirectory(at: staging, withIntermediateDirectories: false)
            let process = Process()
            process.executableURL = URL(fileURLWithPath: "/bin/sh")
            process.arguments = [
                "-c",
                "ulimit -t 120; ulimit -f 41943040; exec /usr/bin/ditto -x -k \"$ARCHIVE\" \"$STAGING\""
            ]
            process.environment = ["ARCHIVE": archive.path, "STAGING": staging.path]
            process.standardOutput = FileHandle.nullDevice
            process.standardError = FileHandle.nullDevice
            let completed = DispatchSemaphore(value: 0)
            process.terminationHandler = { _ in completed.signal() }
            try process.run()
            if completed.wait(timeout: .now() + timeout) == .timedOut {
                process.terminate()
                if completed.wait(timeout: .now() + 2) == .timedOut {
                    kill(process.processIdentifier, SIGKILL)
                    _ = completed.wait(timeout: .now() + 2)
                }
                throw FileTransferServerError.invalidFolderArchive
            }
            guard process.terminationReason == .exit, process.terminationStatus == 0 else {
                throw FileTransferServerError.invalidFolderArchive
            }

            let keys: [URLResourceKey] = [.isSymbolicLinkKey, .isRegularFileKey, .isDirectoryKey, .fileSizeKey]
            guard let enumerator = fileManager.enumerator(
                at: staging,
                includingPropertiesForKeys: keys,
                options: [],
                errorHandler: { _, _ in false }
            ) else {
                throw FileTransferServerError.invalidFolderArchive
            }
            let stagingPrefix = staging.standardizedFileURL.path + "/"
            var expandedBytes: UInt64 = 0
            for case let item as URL in enumerator {
                let values = try item.resourceValues(forKeys: Set(keys))
                let itemPath = item.standardizedFileURL.path
                guard
                    itemPath.hasPrefix(stagingPrefix),
                    values.isSymbolicLink != true,
                    values.isRegularFile == true || values.isDirectory == true
                else {
                    throw FileTransferServerError.invalidFolderArchive
                }
                if let size = values.fileSize, size > 0 {
                    let (next, overflow) = expandedBytes.addingReportingOverflow(UInt64(size))
                    guard !overflow, next <= limits.maximumExpandedBytes else {
                        throw FileTransferServerError.invalidFolderArchive
                    }
                    expandedBytes = next
                }
            }
            guard shouldContinue() else { throw FileTransferServerError.invalidRequest }
            try fileManager.moveItem(at: staging, to: destination)
            try fileManager.removeItem(at: archive)
        } catch {
            try? fileManager.removeItem(at: staging)
            try? fileManager.removeItem(at: archive)
            throw error
        }
    }
}
