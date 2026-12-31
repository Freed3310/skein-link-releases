import CryptoKit
import Foundation

enum OutgoingFileOfferKind: String, Codable {
    case fileOffer
    case storageUpload
}

struct OutgoingFileOfferEntry: Codable, Equatable {
    let transferId: String
    let token: String
    let retainedPath: String
    let fileName: String
    let mimeType: String
    let sizeBytes: Int64
    let sha256: String
    let peerName: String
    var kind: OutgoingFileOfferKind
    var requestId: String?
    var destinationDirectoryId: String?
    let createdAt: Date
    var updatedAt: Date
    var peerId: String? = nil
    var userPaused: Bool? = nil
    var recordsHistory: Bool? = nil
    var failure: String? = nil
}

final class OutgoingFileOfferLedger: @unchecked Sendable {
    private static let formatVersion = 1

    private struct Document: Codable {
        let version: Int
        let entries: [OutgoingFileOfferEntry]
    }

    private let lock = NSLock()
    private let url: URL
    private let sourceRoot: URL
    private var entries: [String: OutgoingFileOfferEntry]

    init(url: URL? = nil, sourceRoot: URL? = nil) {
        let root = Self.applicationSupportRoot()
        let resolvedURL = url ?? root.appendingPathComponent("outgoing-file-offers.json")
        self.url = resolvedURL
        self.sourceRoot = sourceRoot ?? root.appendingPathComponent("outgoing-file-sources", isDirectory: true)
        self.entries = Self.load(url: resolvedURL)
        removeOrphanedSources()
    }

    func retain(
        fileURL: URL,
        transferId: String,
        token: String,
        fileName: String,
        mimeType: String,
        peerName: String,
        peerId: String? = nil,
        recordsHistory: Bool = true,
        checkCancelled: () throws -> Void = {}
    ) throws -> OutgoingFileOfferEntry {
        let directory = sourceRoot.appendingPathComponent(transferId, isDirectory: true)
        let retained = directory.appendingPathComponent(fileName)
        let temporary = directory.appendingPathComponent(".source.tmp")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        do {
            try checkCancelled()
            try? FileManager.default.removeItem(at: temporary)
            try Self.copySource(from: fileURL, to: temporary, checkCancelled: checkCancelled)
            let handle = try FileHandle(forWritingTo: temporary)
            try handle.synchronize()
            try handle.close()
            try FileManager.default.moveItem(at: temporary, to: retained)
            let size = try retained.resourceValues(forKeys: [.fileSizeKey]).fileSize
            let digest = try Self.sha256Hex(of: retained, checkCancelled: checkCancelled)
            try checkCancelled()
            let now = Date()
            let entry = OutgoingFileOfferEntry(
                transferId: transferId,
                token: token,
                retainedPath: retained.path,
                fileName: fileName,
                mimeType: mimeType,
                sizeBytes: Int64(size ?? 0),
                sha256: digest,
                peerName: peerName,
                kind: .fileOffer,
                requestId: nil,
                destinationDirectoryId: nil,
                createdAt: now,
                updatedAt: now,
                peerId: peerId,
                userPaused: false,
                recordsHistory: recordsHistory
            )
            try mutate { values in values[transferId] = entry }
            return entry
        } catch {
            try? FileManager.default.removeItem(at: directory)
            throw error
        }
    }

    func bindStorageUpload(
        transferId: String,
        requestId: String,
        destinationDirectoryId: String
    ) throws -> OutgoingFileOfferEntry {
        var updated: OutgoingFileOfferEntry?
        try mutate { values in
            guard var entry = values[transferId] else { throw FileTransferServerError.invalidRequest }
            entry.kind = .storageUpload
            entry.requestId = requestId
            entry.destinationDirectoryId = destinationDirectoryId
            entry.updatedAt = Date()
            values[transferId] = entry
            updated = entry
        }
        return try Self.requireEntry(updated)
    }

    func allEntries() -> [OutgoingFileOfferEntry] {
        lock.withLock { entries.values.sorted { $0.createdAt < $1.createdAt } }
    }

    func setPaused(transferId: String, paused: Bool) throws {
        try mutate { values in
            guard var entry = values[transferId] else { return }
            entry.userPaused = paused
            if !paused { entry.failure = nil }
            values[transferId] = entry
        }
    }

    func setFailure(transferId: String, error: String) throws {
        try mutate { values in
            guard var entry = values[transferId] else { return }
            entry.failure = String(error.prefix(160))
            entry.userPaused = true
            values[transferId] = entry
        }
    }

    @discardableResult
    func remove(transferId: String) -> Bool {
        var removed: OutgoingFileOfferEntry?
        do { try mutate { values in removed = values.removeValue(forKey: transferId) } }
        catch { return false } // Keep the source if its durable record could not be removed.
        guard let removed else { return true }
        let directory = URL(fileURLWithPath: removed.retainedPath).deletingLastPathComponent().standardizedFileURL
        guard directory.deletingLastPathComponent() == sourceRoot.standardizedFileURL else { return true }
        try? FileManager.default.removeItem(at: directory)
        return true
    }

    private func mutate(_ change: (inout [String: OutgoingFileOfferEntry]) throws -> Void) throws {
        try lock.withLock {
            var next = entries
            try change(&next)
            try Self.persist(next, to: url)
            entries = next
        }
    }

    private func removeOrphanedSources() {
        let directories = (try? FileManager.default.contentsOfDirectory(
            at: sourceRoot, includingPropertiesForKeys: [.isDirectoryKey]
        )) ?? []
        for directory in directories where entries[directory.lastPathComponent] == nil {
            guard UUID(uuidString: directory.lastPathComponent) != nil else { continue }
            try? FileManager.default.removeItem(at: directory)
        }
    }

    private static func copySource(from source: URL, to destination: URL, checkCancelled: () throws -> Void) throws {
        guard FileManager.default.createFile(atPath: destination.path, contents: nil) else {
            throw FileTransferServerError.invalidFile
        }
        let input = try FileHandle(forReadingFrom: source)
        defer { try? input.close() }
        let output = try FileHandle(forWritingTo: destination)
        defer { try? output.close() }
        while true {
            try checkCancelled()
            guard let data = try input.read(upToCount: 1024 * 1024), !data.isEmpty else { break }
            try output.write(contentsOf: data)
        }
        try output.synchronize()
    }

    private static func requireEntry(_ entry: OutgoingFileOfferEntry?) throws -> OutgoingFileOfferEntry {
        guard let entry else { throw FileTransferServerError.invalidRequest }
        return entry
    }

    private static func load(url: URL) -> [String: OutgoingFileOfferEntry] {
        guard
            let data = try? Data(contentsOf: url),
            let document = try? JSONDecoder().decode(Document.self, from: data),
            document.version == formatVersion
        else { return [:] }
        return Dictionary(uniqueKeysWithValues: document.entries.map { ($0.transferId, $0) })
    }

    private static func persist(
        _ values: [String: OutgoingFileOfferEntry],
        to url: URL
    ) throws {
        try FileManager.default.createDirectory(
            at: url.deletingLastPathComponent(),
            withIntermediateDirectories: true
        )
        let sorted = values.values.sorted { $0.transferId < $1.transferId }
        try JSONEncoder()
            .encode(Document(version: formatVersion, entries: sorted))
            .write(to: url, options: [.atomic])
    }

    private static func sha256Hex(of url: URL, checkCancelled: () throws -> Void) throws -> String {
        let handle = try FileHandle(forReadingFrom: url)
        defer { try? handle.close() }
        var hasher = SHA256()
        while let data = try handle.read(upToCount: 1024 * 1024), !data.isEmpty {
            try checkCancelled()
            hasher.update(data: data)
        }
        return hasher.finalize().map { String(format: "%02x", $0) }.joined()
    }

    private static func applicationSupportRoot() -> URL {
        let root = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? FileManager.default.temporaryDirectory
        return root.appendingPathComponent("SkeinLink", isDirectory: true)
    }
}
