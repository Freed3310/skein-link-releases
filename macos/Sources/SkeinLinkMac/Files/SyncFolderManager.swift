import Combine
import CryptoKit
import Darwin
import Foundation

let skeinLinkSyncPackageMIME = "application/x-skein-folder-sync"
let skeinLinkSyncPackageExtension = ".skeinsync"

private let syncTrashName = ".Skein Link Trash"
private let syncManifestName = "manifest.cbor"
private let syncMaximumEntries = 100
private let syncMaximumFiles = 10_000
private let syncMaximumDepth = 32
private let syncMaximumPathLength = 1_024
private let syncMaximumManifestBytes = 2 * 1_024 * 1_024
private let syncMaximumPackageBytes: Int64 = 2 * 1_024 * 1_024 * 1_024
private let syncTombstoneRetentionMilliseconds: Int64 = 30 * 24 * 60 * 60 * 1_000

enum SyncFolderError: Error, LocalizedError {
    case directoryUnavailable
    case invalidPackage
    case invalidPath
    case tooManyFiles
    case packageTooLarge
    case zipFailed

    var errorDescription: String? {
        switch self {
        case .directoryUnavailable: return String(localized: "The synchronized folder is unavailable")
        case .invalidPackage: return String(localized: "The synchronized folder package is invalid")
        case .invalidPath: return String(localized: "The synchronized folder contains an invalid path")
        case .tooManyFiles: return String(localized: "The synchronized folder contains too many files")
        case .packageTooLarge: return String(localized: "The synchronized folder batch is too large")
        case .zipFailed: return String(localized: "Could not create the synchronized folder package")
        }
    }
}

struct SyncFolderScanStatistics {
    var scans = 0
    var metadataInspections = 0
    var baselineReads = 0
    var pendingReads = 0
}

struct PreparedSyncFolderPackage {
    let url: URL
    let manifest: Message
}

final class SyncFolderManager: ObservableObject, @unchecked Sendable {
    @Published private(set) var isSyncing = false
    @Published private(set) var pendingChanges = 0
    @Published private(set) var lastSyncedAt: Date?
    @Published private(set) var lastError: String?

    private struct BaselineDocument: Codable {
        let entries: [SyncFolderEntry]
    }

    private struct PendingDocument: Codable {
        let transferId: String
        let entries: [SyncFolderEntry]
    }

    private struct PackageContents {
        let manifest: Message
        let extracted: URL
    }

    private let lock = NSRecursiveLock()
    private let snapshotLock = NSLock()
    private let worker = DispatchQueue(label: "com.skeinlink.sync-folder.io", qos: .utility)
    private let workerKey = DispatchSpecificKey<Bool>()
    private var snapshotGeneration: UInt64 = 0
    private var snapshotPendingID: String?
    private var operationGeneration: UInt64 = 0
    private let fileManager: FileManager
    private let replaceFile: (URL, URL) throws -> Void
    private let root: URL
    private let baselineURL: URL
    private let pendingURL: URL
    private let appliedURL: URL
    private let outgoingDirectory: URL
    private var cachedBaseline: [String: SyncFolderEntry]?
    private var cachedPending: PendingDocument?
    private var pendingLoaded = false
    private var boundDirectory: (path: String, volume: UInt64, file: UInt64)?
    private var scanStatistics = SyncFolderScanStatistics()

    var statistics: SyncFolderScanStatistics { lock.withLock { scanStatistics } }
    var currentFolderGeneration: UInt64 { snapshotLock.withLock { snapshotGeneration } }

    @discardableResult
    func invalidateFolder() -> UInt64 {
        snapshotLock.withLock {
            snapshotGeneration &+= 1
            snapshotPendingID = nil
            return snapshotGeneration
        }
    }

    func perform<Value>(
        generation: UInt64? = nil,
        _ operation: @escaping () throws -> Value
    ) async throws -> Value {
        let expected = generation ?? currentFolderGeneration
        let cancellation = SyncFolderWorkCancellation()
        return try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { continuation in
                worker.async {
                    do {
                        if cancellation.isCancelled { throw CancellationError() }
                        let value = try self.lock.withLock {
                            self.operationGeneration = expected
                            try self.checkGeneration(expected)
                            return try operation()
                        }
                        continuation.resume(returning: value)
                    } catch { continuation.resume(throwing: error) }
                }
            }
        } onCancel: { cancellation.cancel() }
    }

    func performBlocking<Value>(generation: UInt64, _ operation: () throws -> Value) throws -> Value {
        precondition(!Thread.isMainThread)
        return try worker.sync {
            try lock.withLock {
                operationGeneration = generation
                try checkGeneration(generation)
                return try operation()
            }
        }
    }

    func discardPreparedPackage(_ url: URL) {
        worker.async { try? self.fileManager.removeItem(at: url) }
    }

    private func beginOperation(_ generation: UInt64? = nil) throws {
        if let generation { operationGeneration = generation }
        else if DispatchQueue.getSpecific(key: workerKey) == nil { operationGeneration = currentFolderGeneration }
        try checkGeneration(operationGeneration)
    }

    private func checkGeneration(_ generation: UInt64) throws {
        if generation != currentFolderGeneration { throw CancellationError() }
    }

    func canReuseDirectory(_ directory: URL) -> Bool {
        lock.withLock {
            do { try validateDirectory(directory); return true }
            catch { return false }
        }
    }

    init(
        fileManager: FileManager = .default,
        rootURL: URL? = nil,
        loadImmediately: Bool = true,
        replaceFile: @escaping (URL, URL) throws -> Void = SyncFolderManager.atomicReplace
    ) {
        self.fileManager = fileManager
        self.replaceFile = replaceFile
        let applicationSupport = fileManager.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
        root = rootURL ?? applicationSupport
            .appendingPathComponent("Skein Link", isDirectory: true)
            .appendingPathComponent("SyncFolder", isDirectory: true)
        baselineURL = root.appendingPathComponent("baseline.json")
        pendingURL = root.appendingPathComponent("pending.json")
        appliedURL = root.appendingPathComponent("applied.json")
        outgoingDirectory = root.appendingPathComponent("outgoing", isDirectory: true)
        worker.setSpecific(key: workerKey, value: true)
        if loadImmediately {
            initializeStorage()
        } else {
            worker.async { self.initializeStorage() }
        }
    }

    private func initializeStorage() {
        lock.withLock {
            try? fileManager.createDirectory(at: outgoingDirectory, withIntermediateDirectories: true)
            publishStatus(pending: loadPending()?.entries.count ?? 0)
        }
    }

    var hasPendingOutgoing: Bool { pendingTransferId != nil }

    var pendingTransferId: String? { snapshotLock.withLock { snapshotPendingID } }

    @discardableResult
    func resetForFolderChange(expectedGeneration: UInt64? = nil) -> String? {
        let generation = expectedGeneration ?? invalidateFolder()
        return lock.withLock {
            guard generation == currentFolderGeneration else { return nil }
            operationGeneration = generation
            let pending = loadPending()?.transferId
            cachedBaseline = nil
            cachedPending = nil
            pendingLoaded = false
            boundDirectory = nil
            try? fileManager.removeItem(at: baselineURL)
            try? fileManager.removeItem(at: pendingURL)
            try? fileManager.removeItem(at: appliedURL)
            try? fileManager.removeItem(at: outgoingDirectory)
            try? fileManager.createDirectory(at: outgoingDirectory, withIntermediateDirectories: true)
            updatePendingSnapshot()
            publishStatus(syncing: false, pending: 0, error: nil)
            return pending
        }
    }

    func preparePackage(
        directory: URL,
        originDeviceId: String,
        expectedGeneration: UInt64? = nil
    ) throws -> PreparedSyncFolderPackage? {
        try lock.withLock {
            try beginOperation(expectedGeneration)
            guard loadPending() == nil else { return nil }
            publishStatus(syncing: true, error: nil)
            var baseline = loadBaseline()
            let current = try scan(directory, baseline: baseline).reduce(into: [String: SyncFolderEntry]()) { result, item in
                result[item.relativePath] = item
            }
            try checkGeneration(operationGeneration)
            var metadataChanged = false
            var changes: [(SyncFolderEntry, URL?)] = []
            for path in current.keys.sorted() {
                guard let item = current[path], baseline[path]?.sha256 != item.sha256 else { continue }
                changes.append((
                    SyncFolderEntry(
                        relativePath: item.relativePath,
                        sizeBytes: item.sizeBytes,
                        modifiedAt: item.modifiedAt,
                        sha256: item.sha256,
                        baseSha256: baseline[path]?.sha256,
                        versionId: UUID().uuidString,
                        deleted: false
                    ),
                    directory.appendingPathComponent(path)
                ))
            }
            for path in current.keys {
                guard let item = current[path], let previous = baseline[path], previous.sha256 == item.sha256,
                      (previous.sizeBytes != item.sizeBytes || previous.modifiedAt != item.modifiedAt) else { continue }
                baseline[path] = SyncFolderEntry(
                    relativePath: path,
                    sizeBytes: item.sizeBytes,
                    modifiedAt: item.modifiedAt,
                    sha256: previous.sha256,
                    baseSha256: previous.baseSha256,
                    versionId: previous.versionId,
                    deleted: false
                )
                metadataChanged = true
            }
            for path in baseline.keys.sorted() where current[path] == nil && baseline[path]?.deleted == false {
                guard let old = baseline[path] else { continue }
                changes.append((
                    SyncFolderEntry(
                        relativePath: path,
                        sizeBytes: 0,
                        modifiedAt: Self.nowMilliseconds,
                        sha256: nil,
                        baseSha256: old.sha256,
                        versionId: UUID().uuidString,
                        deleted: true
                    ),
                    nil
                ))
            }
            if metadataChanged { try persistBaseline(baseline) }
            guard !changes.isEmpty else {
                publishStatus(syncing: false, pending: 0, error: nil)
                return nil
            }
            let selected = Array(changes.prefix(syncMaximumEntries))
            let batchId = UUID().uuidString
            let manifest = Message.syncFolderBatch(
                batchId: batchId,
                originDeviceId: originDeviceId,
                createdAt: Self.nowMilliseconds,
                entries: selected.map(\.0)
            )
            let target = outgoingDirectory.appendingPathComponent("\(batchId)\(skeinLinkSyncPackageExtension)")
            do {
                try createPackage(manifest: manifest, sources: selected.map(\.1), at: target)
                try checkGeneration(operationGeneration)
                publishStatus(syncing: false, pending: selected.count, error: nil)
                return PreparedSyncFolderPackage(url: target, manifest: manifest)
            } catch {
                try? fileManager.removeItem(at: target)
                publishStatus(syncing: false, error: error.localizedDescription)
                throw error
            }
        }
    }

    func recordOutgoing(transferId: String, manifest: Message) throws {
        try lock.withLock {
            try beginOperation()
            guard case let .syncFolderBatch(_, _, _, entries) = manifest else {
                throw SyncFolderError.invalidPackage
            }
            let pending = PendingDocument(transferId: transferId, entries: entries)
            try persist(pending, to: pendingURL)
            cachedPending = pending
            pendingLoaded = true
            updatePendingSnapshot()
            publishStatus(syncing: false, pending: entries.count, error: nil)
        }
    }

    func applyResult(transferId: String, success: Bool, error: String?) {
        lock.withLock {
            guard (try? beginOperation()) != nil else { return }
            guard let pending = loadPending(), pending.transferId == transferId else { return }
            if success {
                var baseline = loadBaseline()
                apply(entries: pending.entries, to: &baseline)
                try? persistBaseline(baseline)
                publishStatus(syncing: false, pending: 0, syncedAt: Date(), error: nil)
            } else {
                publishStatus(syncing: false, pending: 0, error: error)
            }
            try? fileManager.removeItem(at: pendingURL)
            if !fileManager.fileExists(atPath: pendingURL.path) { cachedPending = nil }
            updatePendingSnapshot()
        }
    }

    func applyPackage(_ package: URL, to directory: URL, peerName: String) throws {
        try lock.withLock {
            try beginOperation()
            try validateDirectory(directory)
            publishStatus(syncing: true, error: nil)
            let contents = try readPackage(package)
            defer { try? fileManager.removeItem(at: contents.extracted) }
            guard case let .syncFolderBatch(batchId, _, _, entries) = contents.manifest else {
                throw SyncFolderError.invalidPackage
            }
            if loadApplied().contains(batchId) {
                publishStatus(syncing: false, error: nil)
                return
            }
            var baseline = loadBaseline()
            var payloadIndex = 0
            for entry in entries {
                try checkGeneration(operationGeneration)
                let payload: URL?
                if entry.deleted {
                    payload = nil
                } else {
                    payload = contents.extracted
                        .appendingPathComponent("payload", isDirectory: true)
                        .appendingPathComponent(String(payloadIndex))
                    payloadIndex += 1
                }
                if try apply(entry: entry, payload: payload, root: directory, peerName: peerName) {
                    apply(entries: [entry], to: &baseline)
                }
            }
            try checkGeneration(operationGeneration)
            try persistBaseline(baseline)
            var applied = loadApplied()
            applied.removeAll { $0 == batchId }
            applied.append(batchId)
            try persist(Array(applied.suffix(256)), to: appliedURL)
            publishStatus(syncing: false, syncedAt: Date(), error: nil)
        }
    }

    func report(_ error: Error) {
        publishStatus(syncing: false, error: error.localizedDescription, generation: currentFolderGeneration)
    }

    private func scan(_ directory: URL, baseline: [String: SyncFolderEntry]) throws -> [SyncFolderEntry] {
        try validateDirectory(directory)
        scanStatistics.scans += 1
        var result: [SyncFolderEntry] = []
        try scanDirectory(directory, prefix: "", depth: 0, baseline: baseline, result: &result)
        try validateDirectory(directory)
        return result
    }

    private func scanDirectory(
        _ directory: URL,
        prefix: String,
        depth: Int,
        baseline: [String: SyncFolderEntry],
        result: inout [SyncFolderEntry]
    ) throws {
        guard depth <= syncMaximumDepth else { throw SyncFolderError.invalidPath }
        for child in try fileManager.contentsOfDirectory(
            at: directory,
            includingPropertiesForKeys: [.isDirectoryKey, .isRegularFileKey, .isSymbolicLinkKey, .fileSizeKey, .contentModificationDateKey]
        ) {
            if prefix.isEmpty, child.lastPathComponent == syncTrashName { continue }
            let path = prefix.isEmpty ? child.lastPathComponent : "\(prefix)/\(child.lastPathComponent)"
            try Self.validate(path: path)
            scanStatistics.metadataInspections += 1
            let values = try child.resourceValues(
                forKeys: [.isDirectoryKey, .isRegularFileKey, .isSymbolicLinkKey, .fileSizeKey, .contentModificationDateKey]
            )
            guard values.isSymbolicLink != true else { throw SyncFolderError.invalidPath }
            if values.isDirectory == true {
                try scanDirectory(child, prefix: path, depth: depth + 1, baseline: baseline, result: &result)
            } else if values.isRegularFile == true {
                guard result.count < syncMaximumFiles else { throw SyncFolderError.tooManyFiles }
                let fileSize = Int64(values.fileSize ?? 0)
                let modifiedAt = Int64((values.contentModificationDate ?? .distantPast).timeIntervalSince1970 * 1_000)
                let previous = baseline[path]
                let digest: String
                if previous?.deleted == false, previous?.sizeBytes == fileSize,
                   previous?.modifiedAt == modifiedAt, let cached = previous?.sha256 {
                    digest = cached
                } else {
                    digest = try Self.sha256(child)
                }
                result.append(SyncFolderEntry(
                    relativePath: path,
                    sizeBytes: fileSize,
                    modifiedAt: modifiedAt,
                    sha256: digest,
                    baseSha256: nil,
                    versionId: "snapshot",
                    deleted: false
                ))
            }
        }
    }

    private func createPackage(manifest: Message, sources: [URL?], at target: URL) throws {
        let staging = root.appendingPathComponent(".\(UUID().uuidString).staging", isDirectory: true)
        let payload = staging.appendingPathComponent("payload", isDirectory: true)
        try fileManager.createDirectory(at: payload, withIntermediateDirectories: true)
        defer { try? fileManager.removeItem(at: staging) }
        try MessageCodec.encode(manifest).write(
            to: staging.appendingPathComponent(syncManifestName),
            options: .atomic
        )
        var payloadNames: [String] = []
        var index = 0
        for source in sources {
            guard let source else { continue }
            let name = String(index)
            try fileManager.copyItem(at: source, to: payload.appendingPathComponent(name))
            payloadNames.append("payload/\(name)")
            index += 1
        }
        try? fileManager.removeItem(at: target)
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/zip")
        process.currentDirectoryURL = staging
        process.arguments = ["-q", target.path, syncManifestName] + payloadNames
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        try process.run()
        process.waitUntilExit()
        guard process.terminationReason == .exit, process.terminationStatus == 0 else {
            throw SyncFolderError.zipFailed
        }
        let size = try target.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? 0
        guard size > 0, Int64(size) <= syncMaximumPackageBytes else { throw SyncFolderError.packageTooLarge }
        let checked = try readPackage(target)
        try? fileManager.removeItem(at: checked.extracted)
    }

    private func readPackage(_ package: URL) throws -> PackageContents {
        let size = try package.resourceValues(forKeys: [.isRegularFileKey, .fileSizeKey])
        guard size.isRegularFile == true, let bytes = size.fileSize, bytes > 0,
              Int64(bytes) <= syncMaximumPackageBytes else {
            throw SyncFolderError.invalidPackage
        }
        let archiveCopy = root.appendingPathComponent(".\(UUID().uuidString).skeinsync")
        let extracted = root.appendingPathComponent(".\(UUID().uuidString).extracted", isDirectory: true)
        do {
            try fileManager.copyItem(at: package, to: archiveCopy)
            try FileTransferHTTPServer.extractFolderArchive(
                archiveCopy,
                to: extracted,
                limits: ZipArchiveLimits(
                    maximumEntries: syncMaximumEntries + 1,
                    maximumDepth: 2,
                    maximumExpandedBytes: UInt64(syncMaximumPackageBytes) + UInt64(syncMaximumManifestBytes),
                    maximumEntryBytes: UInt64(syncMaximumPackageBytes),
                    maximumCompressionRatio: 1_000
                )
            )
            let manifestURL = extracted.appendingPathComponent(syncManifestName)
            let manifestSize = try manifestURL.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? 0
            guard manifestSize > 0, manifestSize <= syncMaximumManifestBytes else {
                throw SyncFolderError.invalidPackage
            }
            let manifest = try MessageCodec.decode(Data(contentsOf: manifestURL))
            guard case let .syncFolderBatch(_, _, _, entries) = manifest else {
                throw SyncFolderError.invalidPackage
            }
            try validate(entries: entries, manifest: manifest)
            let expected = Set([syncManifestName] + entries.indices.compactMap { index in
                let payloadIndex = entries[..<index].filter { !$0.deleted }.count
                return entries[index].deleted ? nil : "payload/\(payloadIndex)"
            })
            var actual = Set<String>()
            let prefix = extracted.standardizedFileURL.path + "/"
            guard let enumerator = fileManager.enumerator(
                at: extracted,
                includingPropertiesForKeys: [.isRegularFileKey, .isDirectoryKey],
                options: []
            ) else { throw SyncFolderError.invalidPackage }
            for case let item as URL in enumerator {
                let values = try item.resourceValues(forKeys: [.isRegularFileKey, .isDirectoryKey])
                guard item.standardizedFileURL.path.hasPrefix(prefix) else { throw SyncFolderError.invalidPackage }
                if values.isRegularFile == true {
                    actual.insert(String(item.standardizedFileURL.path.dropFirst(prefix.count)))
                }
            }
            guard actual == expected else { throw SyncFolderError.invalidPackage }
            var payloadIndex = 0
            for entry in entries where !entry.deleted {
                let payload = extracted.appendingPathComponent("payload/\(payloadIndex)")
                payloadIndex += 1
                let payloadSize = try payload.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? -1
                guard Int64(payloadSize) == entry.sizeBytes, try Self.sha256(payload) == entry.sha256 else {
                    throw SyncFolderError.invalidPackage
                }
            }
            return PackageContents(manifest: manifest, extracted: extracted)
        } catch {
            try? fileManager.removeItem(at: archiveCopy)
            try? fileManager.removeItem(at: extracted)
            throw error
        }
    }

    private func validate(entries: [SyncFolderEntry], manifest: Message) throws {
        guard case let .syncFolderBatch(batchId, originDeviceId, _, _) = manifest,
              Self.isToken(batchId),
              !originDeviceId.isEmpty, originDeviceId.count <= 256,
              !entries.isEmpty, entries.count <= syncMaximumEntries,
              Set(entries.map(\.relativePath)).count == entries.count else {
            throw SyncFolderError.invalidPackage
        }
        var totalPayloadBytes: Int64 = 0
        for entry in entries {
            try Self.validate(path: entry.relativePath)
            guard Self.isToken(entry.versionId),
                  entry.sizeBytes >= 0, entry.modifiedAt >= 0,
                  entry.deleted == (entry.sha256 == nil),
                  !entry.deleted || entry.sizeBytes == 0,
                  entry.sha256.map(Self.isSHA256) ?? true,
                  entry.baseSha256.map(Self.isSHA256) ?? true else {
                throw SyncFolderError.invalidPackage
            }
            if !entry.deleted {
                let (next, overflow) = totalPayloadBytes.addingReportingOverflow(entry.sizeBytes)
                guard !overflow, next <= syncMaximumPackageBytes else { throw SyncFolderError.packageTooLarge }
                totalPayloadBytes = next
            }
        }
    }

    private func apply(
        entry: SyncFolderEntry,
        payload: URL?,
        root: URL,
        peerName: String
    ) throws -> Bool {
        try Self.validate(path: entry.relativePath)
        var isDirectory: ObjCBool = false
        guard fileManager.fileExists(atPath: root.path, isDirectory: &isDirectory), isDirectory.boolValue else {
            throw SyncFolderError.directoryUnavailable
        }
        let target = root.appendingPathComponent(entry.relativePath)
        let parent = target.deletingLastPathComponent()
        try fileManager.createDirectory(at: parent, withIntermediateDirectories: true)
        let exists = fileManager.fileExists(atPath: target.path, isDirectory: &isDirectory)
        let currentHash = exists && !isDirectory.boolValue ? try Self.sha256(target) : nil
        if entry.deleted {
            guard exists else { return true }
            guard !isDirectory.boolValue, currentHash == entry.baseSha256 else { return false }
            try moveToTrash(target, relativePath: entry.relativePath, root: root)
            return true
        }
        guard let payload, let expected = entry.sha256 else { throw SyncFolderError.invalidPackage }
        if currentHash == expected { return true }
        if exists, isDirectory.boolValue { throw SyncFolderError.invalidPath }
        if exists, currentHash != entry.baseSha256, let currentHash {
            let incomingWins = expected > currentHash
            let losingHash = incomingWins ? currentHash : expected
            let conflict = try conflictURL(
                target: target, hash: losingHash, peerName: peerName, versionId: entry.versionId
            )
            if !incomingWins {
                try publishPayload(payload, to: conflict, hash: expected, size: entry.sizeBytes,
                                   modifiedAt: entry.modifiedAt, replacing: false)
                return false
            }
            let size = try target.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? -1
            try publishPayload(target, to: conflict, hash: currentHash, size: Int64(size),
                               modifiedAt: nil, replacing: false)
        }
        try publishPayload(payload, to: target, hash: expected, size: entry.sizeBytes,
                           modifiedAt: entry.modifiedAt, replacing: exists)
        return true
    }

    private func publishPayload(_ payload: URL, to target: URL, hash: String, size: Int64,
                                modifiedAt: Int64?, replacing: Bool) throws {
        if !replacing, fileManager.fileExists(atPath: target.path) {
            guard try Self.sha256(target) == hash else { throw SyncFolderError.invalidPath }
            return
        }
        let parent = target.deletingLastPathComponent()
        let temporary = parent.appendingPathComponent(".skein-\(UUID().uuidString).part")
        do {
            try fileManager.copyItem(at: payload, to: temporary)
            let actualSize = try temporary.resourceValues(forKeys: [.fileSizeKey]).fileSize ?? -1
            guard Int64(actualSize) == size, try Self.sha256(temporary) == hash else {
                throw SyncFolderError.invalidPackage
            }
            if replacing { try replaceFile(temporary, target) }
            else { try fileManager.moveItem(at: temporary, to: target) }
            if let modifiedAt {
                try? fileManager.setAttributes(
                    [.modificationDate: Date(timeIntervalSince1970: TimeInterval(modifiedAt) / 1_000)],
                    ofItemAtPath: target.path
                )
            }
        } catch {
            try? fileManager.removeItem(at: temporary)
            throw error
        }
    }

    private func conflictURL(target: URL, hash: String, peerName: String, versionId: String) throws -> URL {
        let parent = target.deletingLastPathComponent()
        let stable = parent.appendingPathComponent(Self.contentConflictName(target.lastPathComponent, hash: hash))
        func reusable(_ url: URL) throws -> Bool {
            var directory: ObjCBool = false
            guard fileManager.fileExists(atPath: url.path, isDirectory: &directory) else { return true }
            guard !directory.boolValue else { return false }
            return try Self.sha256(url) == hash
        }
        if try reusable(stable) { return stable }
        let fallback = parent.appendingPathComponent(Self.contentConflictName(
            target.lastPathComponent, hash: hash, hashLength: 64
        ))
        if try reusable(fallback) { return fallback }
        let ext = fallback.pathExtension
        let stem = fallback.deletingPathExtension().lastPathComponent
        for index in 2...999 {
            let name = ext.isEmpty ? "\(stem) (\(index))" : "\(stem) (\(index)).\(ext)"
            let candidate = parent.appendingPathComponent(name)
            if try reusable(candidate) { return candidate }
        }
        return uniqueURL(parent.appendingPathComponent(Self.conflictName(
            target.lastPathComponent, peerName: peerName, versionId: versionId
        )))
    }

    static func contentConflictName(_ name: String, hash: String, hashLength: Int = 16) -> String {
        let suffix = " (конфликт \(hash.prefix(hashLength)))"
        guard let dot = name.lastIndex(of: "."), dot != name.startIndex,
              name.index(after: dot) != name.endIndex else { return name + suffix }
        return "\(name[..<dot])\(suffix)\(name[dot...])"
    }

    private func moveToTrash(_ source: URL, relativePath: String, root: URL) throws {
        let formatter = ISO8601DateFormatter()
        let stamp = formatter.string(from: Date()).replacingOccurrences(of: ":", with: "-")
        let trash = root
            .appendingPathComponent(syncTrashName, isDirectory: true)
            .appendingPathComponent(stamp, isDirectory: true)
        let destination = uniqueURL(trash.appendingPathComponent(relativePath))
        try fileManager.createDirectory(at: destination.deletingLastPathComponent(), withIntermediateDirectories: true)
        try fileManager.moveItem(at: source, to: destination)
    }

    static func atomicReplace(_ source: URL, _ target: URL) throws {
        guard Darwin.rename(source.path, target.path) == 0 else {
            throw POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO)
        }
    }

    private func uniqueURL(_ requested: URL) -> URL {
        guard fileManager.fileExists(atPath: requested.path) else { return requested }
        let ext = requested.pathExtension
        let stem = requested.deletingPathExtension().lastPathComponent
        let parent = requested.deletingLastPathComponent()
        for index in 2...999 {
            let name = ext.isEmpty ? "\(stem) (\(index))" : "\(stem) (\(index)).\(ext)"
            let candidate = parent.appendingPathComponent(name)
            if !fileManager.fileExists(atPath: candidate.path) { return candidate }
        }
        return parent.appendingPathComponent("\(stem)-\(UUID().uuidString)\(ext.isEmpty ? "" : ".\(ext)")")
    }

    private func validateDirectory(_ directory: URL) throws {
        let attributes = try fileManager.attributesOfItem(atPath: directory.resolvingSymlinksInPath().path)
        scanStatistics.metadataInspections += 1
        guard attributes[.type] as? FileAttributeType == .typeDirectory,
              let volume = attributes[.systemNumber] as? NSNumber,
              let file = attributes[.systemFileNumber] as? NSNumber else {
            throw SyncFolderError.directoryUnavailable
        }
        let identity = (path: directory.standardizedFileURL.path, volume: volume.uint64Value, file: file.uint64Value)
        if let boundDirectory {
            guard boundDirectory.path == identity.path, boundDirectory.volume == identity.volume,
                  boundDirectory.file == identity.file else { throw SyncFolderError.directoryUnavailable }
        } else {
            boundDirectory = identity
        }
    }

    private func loadBaseline() -> [String: SyncFolderEntry] {
        if cachedBaseline == nil {
            scanStatistics.baselineReads += 1
            let document = (try? Data(contentsOf: baselineURL)).flatMap {
                try? JSONDecoder().decode(BaselineDocument.self, from: $0)
            }
            cachedBaseline = Dictionary(uniqueKeysWithValues: (document?.entries ?? []).map { ($0.relativePath, $0) })
        }
        let cutoff = Self.nowMilliseconds - syncTombstoneRetentionMilliseconds
        return (cachedBaseline ?? [:]).filter { !$0.value.deleted || $0.value.modifiedAt >= cutoff }
    }

    private func persistBaseline(_ entries: [String: SyncFolderEntry]) throws {
        try persist(BaselineDocument(entries: entries.values.sorted { $0.relativePath < $1.relativePath }), to: baselineURL)
        cachedBaseline = entries
    }

    private func loadPending() -> PendingDocument? {
        if !pendingLoaded {
            scanStatistics.pendingReads += 1
            cachedPending = (try? Data(contentsOf: pendingURL)).flatMap {
                try? JSONDecoder().decode(PendingDocument.self, from: $0)
            }
            pendingLoaded = true
        }
        updatePendingSnapshot()
        return cachedPending
    }

    private func updatePendingSnapshot() {
        snapshotLock.withLock {
            if operationGeneration == snapshotGeneration { snapshotPendingID = cachedPending?.transferId }
        }
    }

    private func loadApplied() -> [String] {
        guard let data = try? Data(contentsOf: appliedURL) else { return [] }
        return (try? JSONDecoder().decode([String].self, from: data)) ?? []
    }

    private func persist<T: Encodable>(_ value: T, to url: URL) throws {
        try fileManager.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try JSONEncoder().encode(value).write(to: url, options: [.atomic])
    }

    private func apply(entries: [SyncFolderEntry], to baseline: inout [String: SyncFolderEntry]) {
        for entry in entries {
            baseline[entry.relativePath] = entry
        }
    }

    private func publishStatus(
        syncing: Bool? = nil,
        pending: Int? = nil,
        syncedAt: Date? = nil,
        error: String? = nil,
        generation: UInt64? = nil
    ) {
        let expected = generation ?? operationGeneration
        DispatchQueue.main.async { [weak self] in
            guard let self, self.currentFolderGeneration == expected else { return }
            if let syncing { self.isSyncing = syncing }
            if let pending { self.pendingChanges = pending }
            if let syncedAt { self.lastSyncedAt = syncedAt }
            self.lastError = error
        }
    }

    private static func validate(path: String) throws {
        let parts = path.split(separator: "/", omittingEmptySubsequences: false)
        guard !path.isEmpty, path.utf16.count <= syncMaximumPathLength, !path.hasPrefix("/"),
              parts.first != Substring(syncTrashName),
              parts.count <= syncMaximumDepth,
              parts.allSatisfy({ !$0.isEmpty && $0 != "." && $0 != ".." && !$0.contains("\0") }) else {
            throw SyncFolderError.invalidPath
        }
    }

    private static func sha256(_ url: URL) throws -> String {
        let handle = try FileHandle(forReadingFrom: url)
        defer { try? handle.close() }
        var hasher = SHA256()
        while true {
            let data = try handle.read(upToCount: 1_024 * 1_024) ?? Data()
            if data.isEmpty { break }
            hasher.update(data: data)
        }
        return hasher.finalize().map { String(format: "%02x", $0) }.joined()
    }

    private static func isSHA256(_ value: String) -> Bool {
        value.count == 64 && value.allSatisfy { $0.isHexDigit && !$0.isUppercase }
    }

    private static func isToken(_ value: String) -> Bool {
        !value.isEmpty && value.count <= 128 && value.allSatisfy { $0.isASCII && ($0.isLetter || $0.isNumber || $0 == "-") }
    }

    private static func conflictName(_ name: String, peerName: String, versionId: String) -> String {
        let allowed = CharacterSet.alphanumerics.union(CharacterSet(charactersIn: " _-"))
        let sanitized = String(peerName.unicodeScalars.filter(allowed.contains).prefix(24))
        let suffix = " (конфликт \(sanitized) \(versionId.prefix(8)))"
        let url = URL(fileURLWithPath: name)
        let ext = url.pathExtension
        guard !ext.isEmpty else { return "\(name)\(suffix)" }
        return "\(url.deletingPathExtension().lastPathComponent)\(suffix).\(ext)"
    }

    private static var nowMilliseconds: Int64 {
        Int64(Date().timeIntervalSince1970 * 1_000)
    }
}

private final class SyncFolderWorkCancellation: @unchecked Sendable {
    private let lock = NSLock()
    private var cancelled = false
    var isCancelled: Bool { lock.withLock { cancelled } }
    func cancel() { lock.withLock { cancelled = true } }
}
