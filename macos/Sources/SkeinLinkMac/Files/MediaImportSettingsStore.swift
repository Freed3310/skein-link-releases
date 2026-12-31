import Combine
import CryptoKit
import Foundation

enum MediaImportMode: String, CaseIterable {
    case all
    case new
}

enum MediaImportDestination: String, CaseIterable {
    case folder
    case photos
}

enum MediaImportDestinationError: LocalizedError {
    case photoLibraryPackage

    var errorDescription: String? {
        String(localized: "Choose a folder outside the Photos Library package")
    }
}

final class MediaImportSettingsStore: ObservableObject {
    @Published private(set) var enabled: Bool
    @Published private(set) var mode: MediaImportMode
    @Published private(set) var sinceMillis: Int64
    @Published private(set) var destination: MediaImportDestination
    @Published private(set) var selectedDirectoryPath: String?
    @Published var lastError: String?
    @Published var isImporting = false
    @Published var importedCount = 0

    private let defaults: UserDefaults
    private let defaultDirectory: URL
    private let photosStagingDirectory: URL
    private let prefix = "skeinlink.mediaImport."

    init(defaults: UserDefaults = .standard, defaultDirectory: URL? = nil, photosStagingDirectory: URL? = nil) {
        self.defaults = defaults
        self.defaultDirectory = defaultDirectory ?? FileManager.default.urls(for: .picturesDirectory, in: .userDomainMask)[0]
        self.photosStagingDirectory = photosStagingDirectory ?? FileManager.default
            .urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("Skein Link/MediaImport/PhotosPending", isDirectory: true)
        enabled = defaults.bool(forKey: prefix + "enabled")
        mode = MediaImportMode(rawValue: defaults.string(forKey: prefix + "mode") ?? "new") ?? .new
        sinceMillis = Int64(defaults.object(forKey: prefix + "sinceMillis") as? Int ?? 0)
        destination = MediaImportDestination(rawValue: defaults.string(forKey: prefix + "destination") ?? "folder") ?? .folder
        let savedPath = defaults.string(forKey: prefix + "directoryPath")
        selectedDirectoryPath = savedPath.flatMap {
            Self.isInsidePhotoLibrary(URL(fileURLWithPath: $0, isDirectory: true)) ? nil : $0
        }
    }

    var destinationURL: URL {
        switch destination {
        case .folder: selectedDirectoryPath.map { URL(fileURLWithPath: $0, isDirectory: true) } ?? defaultDirectory
        case .photos: photosStagingDirectory
        }
    }

    var displayPath: String { selectedDirectoryPath ?? defaultDirectory.path }

    func setEnabled(_ value: Bool) {
        if value && !enabled && mode == .new { sinceMillis = Self.nowMillis() }
        enabled = value
        persist()
    }

    func setMode(_ value: MediaImportMode) {
        if value == .new && mode != value { sinceMillis = Self.nowMillis() }
        mode = value
        persist()
    }

    func setDestination(_ value: MediaImportDestination) {
        destination = value
        defaults.set(value.rawValue, forKey: prefix + "destination")
    }

    func selectDirectory(_ url: URL) throws {
        guard !Self.isInsidePhotoLibrary(url) else { throw MediaImportDestinationError.photoLibraryPackage }
        selectedDirectoryPath = url.standardizedFileURL.path
        defaults.set(selectedDirectoryPath, forKey: prefix + "directoryPath")
    }

    private static func isInsidePhotoLibrary(_ url: URL) -> Bool {
        url.resolvingSymlinksInPath().standardizedFileURL.pathComponents.contains {
            $0.lowercased().hasSuffix(".photoslibrary")
        }
    }

    func applyRemote(enabled: Bool, mode: MediaImportMode, sinceMillis: Int64) {
        self.enabled = enabled
        self.mode = mode
        self.sinceMillis = max(0, sinceMillis)
        persist()
    }

    private func persist() {
        defaults.set(enabled, forKey: prefix + "enabled")
        defaults.set(mode.rawValue, forKey: prefix + "mode")
        defaults.set(sinceMillis, forKey: prefix + "sinceMillis")
    }

    private static func nowMillis() -> Int64 { Int64(Date().timeIntervalSince1970 * 1_000) }
}

final class MediaImportLedger {
    private let url: URL
    private var imported = Set<String>()

    init(url: URL? = nil) {
        self.url = url ?? FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
            .appendingPathComponent("Skein Link/MediaImport/imported.txt")
        if let data = try? String(contentsOf: self.url, encoding: .utf8) {
            imported = Set(data.split(separator: "\n").map(String.init))
        }
    }

    func contains(_ entry: StorageEntry, destination: URL, peerID: String) -> Bool {
        let value = key(for: entry, destination: destination, peerID: peerID)
        return imported.contains(value) || imported.contains("failed:" + value)
    }

    var hasFailures: Bool { imported.contains { $0.hasPrefix("failed:") } }

    func recordFailure(_ entry: StorageEntry, destination: URL, peerID: String) throws {
        try append("failed:" + key(for: entry, destination: destination, peerID: peerID))
    }

    func record(_ entry: StorageEntry, destination: URL, peerID: String) throws {
        try append(key(for: entry, destination: destination, peerID: peerID))
    }

    private func append(_ value: String) throws {
        guard !imported.contains(value) else { return }
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        let line = Data((value + "\n").utf8)
        if FileManager.default.fileExists(atPath: url.path) {
            let handle = try FileHandle(forWritingTo: url)
            defer { try? handle.close() }
            try handle.seekToEnd()
            try handle.write(contentsOf: line)
            try handle.synchronize()
        } else {
            try line.write(to: url, options: .atomic)
        }
        imported.insert(value)
    }

    private func key(for entry: StorageEntry, destination: URL, peerID: String) -> String {
        let input = "\(peerID)|\(destination.standardizedFileURL.path)|\(entry.entryId)|\(entry.sizeBytes)|\(entry.modifiedAt)"
        return SHA256.hash(data: Data(input.utf8)).map { String(format: "%02x", $0) }.joined()
    }
}
