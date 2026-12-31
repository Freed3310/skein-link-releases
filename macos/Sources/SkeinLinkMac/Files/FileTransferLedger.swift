import Foundation

enum FileTransferLedgerState: String, Codable {
    case partial
    case publishing
    case completed
    case failed
    case cancelled
}

struct FileTransferLedgerEntry: Codable, Equatable {
    let transferId: String
    let fileName: String
    let mimeType: String
    let totalBytes: Int64
    let sha256: String
    let temporaryPath: String
    let destinationPath: String
    let isFolderArchive: Bool
    let purpose: String
    let browserRequestId: String?
    let ownerGeneration: String
    var confirmedOffset: Int64
    var prefixSHA256: String
    var state: FileTransferLedgerState
    var terminalResult: String?
    let createdAt: Date
    var updatedAt: Date
}

final class FileTransferLedger {
    private static let formatVersion = 1
    private static let maximumEntries = 256
    private static let retention: TimeInterval = 30 * 24 * 60 * 60

    private struct Document: Codable {
        let version: Int
        let entries: [FileTransferLedgerEntry]
    }

    private let lock = NSLock()
    private let url: URL
    private var entries: [String: FileTransferLedgerEntry]

    init(url: URL? = nil) {
        let resolvedURL = url ?? FileTransferLedger.defaultURL()
        self.url = resolvedURL
        self.entries = Self.load(url: resolvedURL)
        pruneAndPersist()
    }

    func entry(for transferId: String) -> FileTransferLedgerEntry? {
        lock.withLock { entries[transferId] }
    }

    func allEntries() -> [FileTransferLedgerEntry] {
        lock.withLock { Array(entries.values) }
    }

    func begin(_ entry: FileTransferLedgerEntry) throws {
        try mutate { values in
            if let existing = values[entry.transferId], existing != entry {
                throw FileTransferServerError.invalidRequest
            }
            values[entry.transferId] = entry
        }
    }

    func checkpoint(
        transferId: String,
        offset: Int64,
        prefixSHA256: String
    ) throws {
        try mutate { values in
            guard var entry = values[transferId], entry.state == .partial else {
                throw FileTransferServerError.invalidRequest
            }
            guard offset >= entry.confirmedOffset, offset <= entry.totalBytes else {
                throw FileTransferServerError.invalidRequest
            }
            entry.confirmedOffset = offset
            entry.prefixSHA256 = prefixSHA256
            entry.updatedAt = Date()
            values[transferId] = entry
        }
    }

    func claim(transferId: String, ownerGeneration: String) throws {
        try mutate { values in
            guard var entry = values[transferId], entry.state == .partial else {
                throw FileTransferServerError.invalidRequest
            }
            entry = FileTransferLedgerEntry(
                transferId: entry.transferId,
                fileName: entry.fileName,
                mimeType: entry.mimeType,
                totalBytes: entry.totalBytes,
                sha256: entry.sha256,
                temporaryPath: entry.temporaryPath,
                destinationPath: entry.destinationPath,
                isFolderArchive: entry.isFolderArchive,
                purpose: entry.purpose,
                browserRequestId: entry.browserRequestId,
                ownerGeneration: ownerGeneration,
                confirmedOffset: entry.confirmedOffset,
                prefixSHA256: entry.prefixSHA256,
                state: entry.state,
                terminalResult: entry.terminalResult,
                createdAt: entry.createdAt,
                updatedAt: Date()
            )
            values[transferId] = entry
        }
    }

    func markPublishing(transferId: String) throws {
        try mutate { values in
            guard var entry = values[transferId], entry.state == .partial,
                  entry.confirmedOffset == entry.totalBytes,
                  entry.prefixSHA256 == entry.sha256 else {
                throw FileTransferServerError.invalidRequest
            }
            entry.state = .publishing
            entry.updatedAt = Date()
            values[transferId] = entry
        }
    }

    func complete(transferId: String) throws {
        try mutate { values in
            guard var entry = values[transferId], entry.state == .publishing else {
                throw FileTransferServerError.invalidRequest
            }
            entry.confirmedOffset = entry.totalBytes
            entry.prefixSHA256 = entry.sha256
            entry.state = .completed
            entry.terminalResult = "201 Created"
            entry.updatedAt = Date()
            values[transferId] = entry
        }
    }

    func terminate(
        transferId: String,
        state: FileTransferLedgerState,
        result: String
    ) {
        precondition(state == .failed || state == .cancelled)
        try? mutate { values in
            guard var entry = values[transferId] else { return }
            guard entry.state == .partial || entry.state == .publishing else { return }
            entry.state = state
            entry.terminalResult = result
            entry.updatedAt = Date()
            values[transferId] = entry
        }
    }

    func remove(transferId: String) {
        try? mutate { values in values.removeValue(forKey: transferId) }
    }

    private func mutate(_ change: (inout [String: FileTransferLedgerEntry]) throws -> Void) throws {
        try lock.withLock {
            var next = entries
            try change(&next)
            try Self.persist(next, to: url)
            entries = next
        }
    }

    private func pruneAndPersist() {
        try? lock.withLock {
            let cutoff = Date().addingTimeInterval(-Self.retention)
            let retained = entries.values
                .filter { $0.updatedAt >= cutoff }
                .sorted { $0.updatedAt > $1.updatedAt }
                .prefix(Self.maximumEntries)
            entries = Dictionary(uniqueKeysWithValues: retained.map { ($0.transferId, $0) })
            try Self.persist(entries, to: url)
        }
    }

    private static func load(url: URL) -> [String: FileTransferLedgerEntry] {
        guard
            let data = try? Data(contentsOf: url),
            let document = try? JSONDecoder().decode(Document.self, from: data),
            document.version == formatVersion
        else { return [:] }
        return Dictionary(uniqueKeysWithValues: document.entries.map { ($0.transferId, $0) })
    }

    private static func persist(
        _ values: [String: FileTransferLedgerEntry],
        to url: URL
    ) throws {
        try FileManager.default.createDirectory(
            at: url.deletingLastPathComponent(),
            withIntermediateDirectories: true
        )
        let sorted = values.values.sorted { $0.transferId < $1.transferId }
        let data = try JSONEncoder().encode(Document(version: formatVersion, entries: sorted))
        try data.write(to: url, options: [.atomic])
    }

    private static func defaultURL() -> URL {
        let root = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? FileManager.default.temporaryDirectory
        return root
            .appendingPathComponent("SkeinLink", isDirectory: true)
            .appendingPathComponent("incoming-transfer-ledger.json")
    }
}
