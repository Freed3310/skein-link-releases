import Photos
import XCTest
@testable import SkeinLinkMac

final class MediaImportSettingsStoreTests: XCTestCase {
    func testDefaultDestinationAndNewModeCutoff() throws {
        let suite = "MediaImportSettingsStoreTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        defer { defaults.removePersistentDomain(forName: suite) }
        let store = MediaImportSettingsStore(defaults: defaults, defaultDirectory: directory)

        XCTAssertFalse(store.enabled)
        XCTAssertEqual(store.mode, .new)
        XCTAssertEqual(store.destinationURL, directory)
        store.setEnabled(true)
        XCTAssertGreaterThan(store.sinceMillis, 0)
        XCTAssertEqual(
            MediaImportSettingsStore(defaults: defaults, defaultDirectory: directory).sinceMillis,
            store.sinceMillis
        )
    }

    func testPhotosDestinationUsesPrivateStagingAndPersistsLocally() throws {
        let suite = "MediaImportSettingsStoreTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("Pictures")
        let staging = FileManager.default.temporaryDirectory.appendingPathComponent("PhotosPending")
        let store = MediaImportSettingsStore(
            defaults: defaults, defaultDirectory: folder, photosStagingDirectory: staging
        )

        store.setDestination(.photos)
        XCTAssertEqual(store.destinationURL, staging)
        XCTAssertEqual(
            MediaImportSettingsStore(defaults: defaults, defaultDirectory: folder, photosStagingDirectory: staging)
                .destination,
            .photos
        )
        store.setDestination(.folder)
        XCTAssertEqual(store.destinationURL, folder)
    }

    func testPhotosLibraryPackageCannotBeSelectedAsFolder() throws {
        let suite = "MediaImportSettingsStoreTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let folder = FileManager.default.temporaryDirectory.appendingPathComponent("Pictures")
        let store = MediaImportSettingsStore(defaults: defaults, defaultDirectory: folder)
        let package = folder.appendingPathComponent("Library.photoslibrary", isDirectory: true)

        XCTAssertThrowsError(try store.selectDirectory(package))
        XCTAssertThrowsError(try store.selectDirectory(package.appendingPathComponent("originals")))
        XCTAssertEqual(store.destinationURL, folder)

        defaults.set(package.path, forKey: "skeinlink.mediaImport.directoryPath")
        XCTAssertEqual(MediaImportSettingsStore(defaults: defaults, defaultDirectory: folder).destinationURL, folder)
    }

    func testMislabeledVideoIsRejectedBeforePhotoKitCanCopyIt() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: root) }
        let file = root.appendingPathComponent("camera.jpg")
        try Data([0, 0, 0, 28] + Array("ftypisom".utf8) + [0, 2, 0, 0]).write(to: file)
        XCTAssertThrowsError(try SystemPhotoLibraryImporter.validateResource(at: file, mimeType: "image/jpeg"))
        XCTAssertNoThrow(try SystemPhotoLibraryImporter.validateResource(at: file, mimeType: "video/mp4"))
        try Data([0xff, 0xd8, 0xff, 0xe0]).write(to: file)
        XCTAssertNoThrow(try SystemPhotoLibraryImporter.validateResource(at: file, mimeType: "image/jpeg"))
        XCTAssertThrowsError(try SystemPhotoLibraryImporter.validateResource(at: file, mimeType: "video/mp4"))
        try Data([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]).write(to: file)
        XCTAssertNoThrow(try SystemPhotoLibraryImporter.validateResource(at: file, mimeType: "image/png"))
        XCTAssertThrowsError(try SystemPhotoLibraryImporter.validateResource(at: file, mimeType: "video/mp4"))
        try Data([0, 0, 0, 24] + Array("ftypheic".utf8)).write(to: file)
        XCTAssertNoThrow(try SystemPhotoLibraryImporter.validateResource(at: file, mimeType: "image/heic"))
    }

    func testFailedReceiptIsScopedAndChangedSourceCanBeTriedAgain() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let file = root.appendingPathComponent("ledger.txt")
        let entry = StorageEntry(entryId: "file", name: "file.jpg", mimeType: "image/jpeg",
                                 sizeBytes: 100, modifiedAt: 1, isDirectory: false)
        try MediaImportLedger(url: file).recordFailure(entry, destination: root, peerID: "peer")
        let restored = MediaImportLedger(url: file)
        XCTAssertTrue(restored.hasFailures)
        XCTAssertTrue(restored.contains(entry, destination: root, peerID: "peer"))
        XCTAssertFalse(restored.contains(entry, destination: root, peerID: "other"))
        XCTAssertFalse(restored.contains(entry, destination: root.appendingPathComponent("other"), peerID: "peer"))
        let changed = StorageEntry(entryId: "file", name: "file.jpg", mimeType: "image/jpeg",
                                   sizeBytes: 100, modifiedAt: 2, isDirectory: false)
        XCTAssertFalse(restored.contains(changed, destination: root, peerID: "peer"))
    }

    func testPhotoKitResourceTypeMatchesMediaMIME() {
        XCTAssertEqual(SystemPhotoLibraryImporter.resourceType(for: "image/heic"), .photo)
        XCTAssertEqual(SystemPhotoLibraryImporter.resourceType(for: "video/mp4"), .video)
        XCTAssertNil(SystemPhotoLibraryImporter.resourceType(for: "application/pdf"))
    }

    func testPhotoPermissionErrorDistinguishesNotRequestedFromDenied() {
        XCTAssertNil(SystemPhotoLibraryImporter.accessError(for: .authorized))
        XCTAssertEqual(
            SystemPhotoLibraryImporter.accessError(for: .notDetermined)?.localizedDescription,
            SystemPhotoLibraryImportError.accessNotRequested.localizedDescription
        )
        XCTAssertEqual(
            SystemPhotoLibraryImporter.accessError(for: .denied)?.localizedDescription,
            SystemPhotoLibraryImportError.accessDenied.localizedDescription
        )
        XCTAssertEqual(
            SystemPhotoLibraryImporter.accessError(for: .restricted)?.localizedDescription,
            SystemPhotoLibraryImportError.accessRestricted.localizedDescription
        )
    }

    func testReceiptPreventsReimportOfSameVersionButNotModifiedVersion() throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: directory) }
        let ledgerURL = directory.appendingPathComponent("receipts.txt")
        let entry = StorageEntry(
            entryId: "photo-1", name: "photo.jpg", mimeType: "image/jpeg",
            sizeBytes: 7, modifiedAt: 100, isDirectory: false
        )
        let ledger = MediaImportLedger(url: ledgerURL)

        XCTAssertFalse(ledger.contains(entry, destination: directory, peerID: "phone-1"))
        try ledger.record(entry, destination: directory, peerID: "phone-1")
        XCTAssertTrue(MediaImportLedger(url: ledgerURL).contains(entry, destination: directory, peerID: "phone-1"))
        XCTAssertFalse(ledger.contains(entry, destination: directory, peerID: "phone-2"))
        XCTAssertFalse(ledger.contains(
            StorageEntry(entryId: "photo-1", name: "photo.jpg", mimeType: "image/jpeg",
                         sizeBytes: 8, modifiedAt: 101, isDirectory: false),
            destination: directory,
            peerID: "phone-1"
        ))
    }
}
