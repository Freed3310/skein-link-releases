import XCTest
@testable import SkeinLinkMac

final class FileStorageSettingsStoreTests: XCTestCase {
    func testDestinationUsesConfiguredBaseAndOptionalSubfolder() throws {
        let suiteName = "FileStorageSettingsStoreTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suiteName))
        let temporary = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: temporary, withIntermediateDirectories: true)
        defer {
            defaults.removePersistentDomain(forName: suiteName)
            try? FileManager.default.removeItem(at: temporary)
        }
        let store = FileStorageSettingsStore(defaults: defaults, defaultDirectoryURL: temporary)

        XCTAssertEqual(try store.destinationDirectory(), temporary.appendingPathComponent("Skein Link"))
        store.setCreateSkeinLinkFolder(false)
        XCTAssertEqual(try store.destinationDirectory(), temporary)

        let custom = temporary.appendingPathComponent("Custom", isDirectory: true)
        try FileManager.default.createDirectory(at: custom, withIntermediateDirectories: true)
        store.selectDirectory(custom)
        XCTAssertEqual(try store.destinationDirectory(), custom)
        XCTAssertEqual(store.displayPath, custom.path)
    }

    func testScreenshotDestinationUsesConfiguredDirectoryWithoutAddingASubfolder() throws {
        let suiteName = "ScreenshotStorageSettingsStoreTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suiteName))
        let temporary = FileManager.default.temporaryDirectory.appendingPathComponent(
            UUID().uuidString,
            isDirectory: true
        )
        try FileManager.default.createDirectory(at: temporary, withIntermediateDirectories: true)
        defer {
            defaults.removePersistentDomain(forName: suiteName)
            try? FileManager.default.removeItem(at: temporary)
        }
        let store = ScreenshotStorageSettingsStore(defaults: defaults, defaultDirectoryURL: temporary)

        XCTAssertEqual(try store.destinationDirectory(), temporary)
        let custom = temporary.appendingPathComponent("Screenshots", isDirectory: true)
        try FileManager.default.createDirectory(at: custom, withIntermediateDirectories: true)
        store.selectDirectory(custom)
        XCTAssertEqual(try store.destinationDirectory(), custom)
        XCTAssertEqual(store.displayPath, custom.path)
    }
}
