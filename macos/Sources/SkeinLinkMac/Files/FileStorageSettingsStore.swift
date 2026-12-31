import Combine
import Foundation

enum FileStorageSettingsError: Error, LocalizedError {
    case directoryUnavailable

    var errorDescription: String? {
        switch self {
        case .directoryUnavailable:
            return NSLocalizedString("The selected file destination is unavailable", comment: "")
        }
    }
}

final class FileStorageSettingsStore: ObservableObject {
    @Published private(set) var selectedDirectoryPath: String?
    @Published private(set) var createSkeinLinkFolder: Bool
    @Published private(set) var syncDirectoryPath: String?

    private let defaults: UserDefaults
    private let defaultDirectoryURL: URL
    private let pathKey = "skeinlink.fileStorage.directoryPath"
    private let createFolderKey = "skeinlink.fileStorage.createSkeinLinkFolder"
    private let syncDirectoryKey = "skeinlink.syncFolder.directoryPath"

    init(
        defaults: UserDefaults = .standard,
        defaultDirectoryURL: URL? = nil
    ) {
        self.defaults = defaults
        self.defaultDirectoryURL = defaultDirectoryURL
            ?? FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask)[0]
        selectedDirectoryPath = defaults.string(forKey: pathKey)
        createSkeinLinkFolder = defaults.object(forKey: createFolderKey) as? Bool ?? true
        syncDirectoryPath = defaults.string(forKey: syncDirectoryKey)
    }

    var displayPath: String {
        destinationURL.path
    }

    func selectDirectory(_ url: URL) {
        selectedDirectoryPath = url.standardizedFileURL.path
        defaults.set(selectedDirectoryPath, forKey: pathKey)
    }

    func useDefaultDirectory() {
        selectedDirectoryPath = nil
        defaults.removeObject(forKey: pathKey)
    }

    func setCreateSkeinLinkFolder(_ enabled: Bool) {
        createSkeinLinkFolder = enabled
        defaults.set(enabled, forKey: createFolderKey)
    }

    var syncDirectoryURL: URL? {
        syncDirectoryPath.map { URL(fileURLWithPath: $0, isDirectory: true) }
    }

    func selectSyncDirectory(_ url: URL) {
        syncDirectoryPath = url.standardizedFileURL.path
        defaults.set(syncDirectoryPath, forKey: syncDirectoryKey)
    }

    func disableSyncDirectory() {
        syncDirectoryPath = nil
        defaults.removeObject(forKey: syncDirectoryKey)
    }

    func destinationDirectory() throws -> URL {
        let base = baseDirectoryURL
        var isDirectory: ObjCBool = false
        guard FileManager.default.fileExists(atPath: base.path, isDirectory: &isDirectory), isDirectory.boolValue else {
            throw FileStorageSettingsError.directoryUnavailable
        }
        let destination = destinationURL
        if createSkeinLinkFolder {
            try FileManager.default.createDirectory(at: destination, withIntermediateDirectories: true)
        }
        return destination
    }

    private var baseDirectoryURL: URL {
        selectedDirectoryPath.map { URL(fileURLWithPath: $0, isDirectory: true) } ?? defaultDirectoryURL
    }

    private var destinationURL: URL {
        createSkeinLinkFolder
            ? baseDirectoryURL.appendingPathComponent("Skein Link", isDirectory: true)
            : baseDirectoryURL
    }
}

enum ScreenshotStorageSettingsError: Error, LocalizedError {
    case directoryUnavailable

    var errorDescription: String? {
        switch self {
        case .directoryUnavailable:
            return NSLocalizedString("The selected screenshot destination is unavailable", comment: "")
        }
    }
}

final class ScreenshotStorageSettingsStore: ObservableObject {
    @Published private(set) var selectedDirectoryPath: String?

    private let defaults: UserDefaults
    private let defaultDirectoryURL: URL
    private let pathKey = "skeinlink.screenshotStorage.directoryPath"

    init(
        defaults: UserDefaults = .standard,
        defaultDirectoryURL: URL? = nil
    ) {
        self.defaults = defaults
        self.defaultDirectoryURL = defaultDirectoryURL
            ?? FileManager.default.urls(for: .picturesDirectory, in: .userDomainMask)[0]
                .appendingPathComponent("Skein Link", isDirectory: true)
        selectedDirectoryPath = defaults.string(forKey: pathKey)
    }

    var displayPath: String {
        destinationURL.path
    }

    func selectDirectory(_ url: URL) {
        selectedDirectoryPath = url.standardizedFileURL.path
        defaults.set(selectedDirectoryPath, forKey: pathKey)
    }

    func useDefaultDirectory() {
        selectedDirectoryPath = nil
        defaults.removeObject(forKey: pathKey)
    }

    func destinationDirectory() throws -> URL {
        if selectedDirectoryPath == nil {
            try FileManager.default.createDirectory(at: destinationURL, withIntermediateDirectories: true)
        }
        var isDirectory: ObjCBool = false
        guard FileManager.default.fileExists(atPath: destinationURL.path, isDirectory: &isDirectory),
              isDirectory.boolValue else {
            throw ScreenshotStorageSettingsError.directoryUnavailable
        }
        return destinationURL
    }

    private var destinationURL: URL {
        selectedDirectoryPath.map { URL(fileURLWithPath: $0, isDirectory: true) }
            ?? defaultDirectoryURL
    }
}
