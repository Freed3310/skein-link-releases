import AppKit
import Combine
import CryptoKit
import XCTest
@testable import SkeinLinkMac

final class ClipboardHistoryPinTests: XCTestCase {
    @MainActor
    private func withStore(_ body: (ClipboardHistoryStore, UserDefaults, URL) async throws -> Void) async throws {
        let suite = "skeinlink-history-pin-test-" + UUID().uuidString
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer {
            defaults.removePersistentDomain(forName: suite)
            try? FileManager.default.removeItem(at: directory)
        }
        let store = ClipboardHistoryStore(defaults: defaults, imageDirectory: directory)
        await store.waitForPendingOperations()
        store.limit = 10
        await store.waitForPendingOperations()
        try await body(store, defaults, directory)
        await store.waitForPendingOperations()
    }

    private func image(_ red: UInt8 = 255) throws -> Data {
        let bitmap = try XCTUnwrap(NSBitmapImageRep(
            bitmapDataPlanes: nil, pixelsWide: 2, pixelsHigh: 2,
            bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false,
            colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0
        ))
        let pixels = try XCTUnwrap(bitmap.bitmapData)
        for y in 0..<2 {
            for x in 0..<2 {
                let offset = y * bitmap.bytesPerRow + x * 4
                pixels[offset] = red
                pixels[offset + 1] = 0
                pixels[offset + 2] = 255 - red
                pixels[offset + 3] = 255
            }
        }
        return try XCTUnwrap(bitmap.representation(using: .png, properties: [:]))
    }

    @MainActor
    func testReencodedImageUpdatesOnePinnedCardAndLegacyDuplicatesMerge() async throws {
        let first = try XCTUnwrap(Data(base64Encoded:
            "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAACXRFWHRlbmNvZGVyAGF9xS8qAAAAGUlEQVR4AQKMUali338GBgYGJhBxZEMgAwAozgQgFWC5DgAAAABJRU5ErkJggg=="))
        let second = try XCTUnwrap(Data(base64Encoded:
            "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAACXRFWHRlbmNvZGVyAGLkzH6QAAAAGklEQVR42mNUqtj3n4GBgYGJgYGB4ciGQAYAKM4EIGCVqwAAAAAASUVORK5CYII="))
        let different = try XCTUnwrap(Data(base64Encoded:
            "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEXRFWHRlbmNvZGVyAGRpZmZlcmVudLUQQlEAAAAaSURBVHjaY1Sq2PefgYGBgYmBgYHh6IZABgAo0gQhgF9DIQAAAABJRU5ErkJggg=="))
        XCTAssertNotEqual(first, second)
        XCTAssertEqual(ClipboardImageFingerprint.fromData(first), ClipboardImageFingerprint.fromData(second))
        XCTAssertNotEqual(ClipboardImageFingerprint.fromData(first), ClipboardImageFingerprint.fromData(different))
        try await withStore { _, defaults, directory in
            try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
            var old: [ClipboardHistoryEntry] = []
            for (index, bytes) in [first, second].enumerated() {
                let hash = SHA256.hash(data: bytes).map { String(format: "%02x", $0) }.joined()
                try bytes.write(to: directory.appendingPathComponent("\(hash).bin"))
                var entry = ClipboardHistoryEntry(
                    eventId: "old-\(index)", timestamp: Int64(index), source: index == 0 ? .local : .remote,
                    imagePreview: bytes, imageFileName: "\(hash).bin", imageMimeType: "image/png", imageDigest: hash
                )
                entry.pinnedAt = index == 0 ? 10 : nil
                old.append(entry)
            }
            defaults.set(try JSONEncoder().encode(old), forKey: "skeinlink.clipboardHistory.v1")
            let migrated = ClipboardHistoryStore(defaults: defaults, imageDirectory: directory)
            await migrated.waitForPendingOperations()
            XCTAssertEqual(migrated.entries.count, 1)
            let merged = try XCTUnwrap(migrated.entries.first)
            XCTAssertEqual(merged.eventId, "old-0")
            XCTAssertEqual(merged.source, .remote)
            XCTAssertEqual(merged.pinnedAt, 10)
            let asyncContent1 = await migrated.content(for: merged)
            XCTAssertEqual(asyncContent1, .image(data: second, mimeType: "image/png"))
            migrated.record(imageData: first, mimeType: "image/png", eventId: "recopy", timestamp: 2, source: .local)
            await migrated.waitForPendingOperations()
            XCTAssertEqual(migrated.entries.count, 1)
            XCTAssertEqual(migrated.entries.first?.eventId, "old-0")
            XCTAssertEqual(migrated.entries.first?.source, .local)
            XCTAssertEqual(migrated.entries.first?.pinnedAt, 10)
            migrated.record(imageData: different, mimeType: "image/png", eventId: "different", timestamp: 3, source: .remote)
            await migrated.waitForPendingOperations()
            XCTAssertEqual(migrated.entries.count, 2)
            await migrated.waitForPendingOperations()
            let restarted = ClipboardHistoryStore(defaults: defaults, imageDirectory: directory)
            await restarted.waitForPendingOperations()
            XCTAssertEqual(restarted.entries.count, 2)
        }
    }

    @MainActor
    func testPromotePublishesOneCompleteSnapshotAndKeepsPinsFirst() async throws {
        try await withStore { store, _, _ in
            store.record(text: "pin", eventId: "pin", timestamp: 1, source: .local)
            store.togglePin(try XCTUnwrap(store.entries.first))
            store.record(text: "older", eventId: "older", timestamp: 2, source: .local)
            store.record(text: "newer", eventId: "newer", timestamp: 3, source: .remote)
            var snapshots: [[String]] = []
            let observation = store.$entries.dropFirst().sink { snapshots.append($0.map(\.id)) }
            store.promote(try XCTUnwrap(store.entries.last))
            XCTAssertEqual(snapshots, [["pin", "older", "newer"]])
            XCTAssertEqual(store.entries.map(\.id), ["pin", "older", "newer"])
            withExtendedLifetime(observation) {}
        }
    }

    @MainActor
    func testRemoteNewContentAndRecopyAppearWithoutDuplicatingOrDisplacingPins() async throws {
        try await withStore { store, defaults, directory in
            store.record(text: "pin", eventId: "pin", timestamp: 1, source: .local)
            store.togglePin(try XCTUnwrap(store.entries.first))
            store.record(text: "older", eventId: "older", timestamp: 2, source: .local)
            store.record(text: "new from phone", eventId: "remote-new", timestamp: 3, source: .remote)
            XCTAssertEqual(store.entries.map(\.text), ["pin", "new from phone", "older"])
            var snapshots: [[String]] = []
            let observation = store.$entries.dropFirst().sink { snapshots.append($0.map(\.id)) }
            store.record(text: "older", eventId: "remote-recopy", timestamp: 4, source: .remote)
            XCTAssertEqual(snapshots, [["pin", "older", "remote-new"]])
            XCTAssertEqual(store.entries[1].source, .remote)
            XCTAssertEqual(store.entries[1].timestamp, 4)
            store.record(text: "pin", eventId: "remote-pin", timestamp: 5, source: .remote)
            await store.waitForPendingOperations()
            let restored = ClipboardHistoryStore(defaults: defaults, imageDirectory: directory)
            await restored.waitForPendingOperations()
            XCTAssertEqual(restored.entries.map(\.text), ["pin", "older", "new from phone"])
            XCTAssertTrue(restored.entries[0].isPinned)
            XCTAssertEqual(restored.entries[0].source, .remote)
            withExtendedLifetime(observation) {}
        }
    }

    @MainActor
    func testLatestPinIsFirstAndOrdinaryCopiesNeverDisplacePins() async throws {
        try await withStore { store, _, _ in
            store.record(text: "first", eventId: "first", timestamp: 1, source: .local)
            store.togglePin(try XCTUnwrap(store.entries.first))
            store.record(text: "second", eventId: "second", timestamp: 2, source: .remote)
            store.togglePin(try XCTUnwrap(store.entries.first { !$0.isPinned }))
            for index in 0..<30 {
                store.record(text: "ordinary-\(index)", eventId: "ordinary-\(index)", timestamp: Int64(index + 3), source: .local)
            }
            XCTAssertEqual(store.entries.prefix(2).map(\.text), ["second", "first"])
            XCTAssertEqual(store.entries.filter { !$0.isPinned }.count, 10)
            let pinned = try XCTUnwrap(store.entries.first { $0.text == "first" })
            for _ in 0..<20 { store.promote(pinned) }
            store.promote(try XCTUnwrap(store.entries.last))
            store.record(text: "first", eventId: "duplicate", timestamp: 100, source: .local)
            XCTAssertEqual(store.entries.prefix(2).map(\.text), ["second", "first"])
            XCTAssertEqual(store.entries.filter { $0.text == "first" }.count, 1)
        }
    }

    @MainActor
    func testClearPreservesPinnedTextAndExactImageAndDeletesOrdinaryImage() async throws {
        let original = try image()
        let ordinary = try image(0)
        XCTAssertNotEqual(original, ordinary)
        try await withStore { store, _, directory in
            store.record(text: "keep", eventId: "text", timestamp: 1, source: .local)
            store.togglePin(try XCTUnwrap(store.entries.first))
            store.record(imageData: original, mimeType: "image/png", eventId: "image", timestamp: 2, source: .remote)
            await store.waitForPendingOperations()
            let pinnedImage = try XCTUnwrap(store.entries.first { $0.isImage })
            store.togglePin(pinnedImage)
            store.record(imageData: ordinary, mimeType: "image/png", eventId: "ordinary-image", timestamp: 3, source: .local)
            await store.waitForPendingOperations()
            let ordinaryImage = try XCTUnwrap(store.entries.first { $0.eventId == "ordinary-image" })
            store.clear()
            await store.waitForPendingOperations()
            XCTAssertEqual(store.entries.count, 2)
            XCTAssertTrue(store.entries.allSatisfy(\.isPinned))
            for _ in 0..<10 {
                let asyncContent2 = await store.content(for: pinnedImage)
                XCTAssertEqual(asyncContent2, .image(data: original, mimeType: "image/png"))
            }
            XCTAssertFalse(FileManager.default.fileExists(atPath: directory.appendingPathComponent(try XCTUnwrap(ordinaryImage.imageFileName)).path))
            store.togglePin(try XCTUnwrap(store.entries.first { $0.isImage }))
            store.clear()
            await store.waitForPendingOperations()
            XCTAssertFalse(FileManager.default.fileExists(atPath: directory.appendingPathComponent(try XCTUnwrap(pinnedImage.imageFileName)).path))
            XCTAssertEqual(store.entries.map(\.text), ["keep"])
        }
    }

    @MainActor
    func testLegacyHistoryLoadsAndPinsAndImagesSurviveRestartAndLimitChanges() async throws {
        let original = try image()
        try await withStore { store, defaults, directory in
            defaults.set(Data("[{\"eventId\":\"old\",\"text\":\"legacy\",\"timestamp\":1,\"source\":\"local\"}]".utf8), forKey: "skeinlink.clipboardHistory.v1")
            let migrated = ClipboardHistoryStore(defaults: defaults, imageDirectory: directory)
            await migrated.waitForPendingOperations()
            XCTAssertFalse(try XCTUnwrap(migrated.entries.first).isPinned)
            migrated.togglePin(try XCTUnwrap(migrated.entries.first))
            migrated.record(imageData: original, mimeType: "image/png", eventId: "image", timestamp: 2, source: .remote)
            await migrated.waitForPendingOperations()
            migrated.togglePin(try XCTUnwrap(migrated.entries.first { $0.isImage }))
            for index in 0..<30 {
                migrated.record(text: "new-\(index)", eventId: "new-\(index)", timestamp: Int64(index + 3), source: .local)
            }
            migrated.limit = 20
            migrated.limit = 10
            await migrated.waitForPendingOperations()
            let restored = ClipboardHistoryStore(defaults: defaults, imageDirectory: directory)
            await restored.waitForPendingOperations()
            XCTAssertEqual(restored.entries.filter(\.isPinned).count, 2)
            XCTAssertEqual(restored.entries.count, 12)
            restored.clear()
            await restored.waitForPendingOperations()
            let asyncContent3 = await restored.content(for: try XCTUnwrap(restored.entries.first { $0.isImage }))
            XCTAssertEqual(asyncContent3, .image(data: original, mimeType: "image/png"))
            XCTAssertEqual(store.entries.count, 0) // Independent observable instance.
        }
    }

    @MainActor
    func testPinsHaveNoAutomaticLimitAndUnpinMakesEntryClearable() async throws {
        try await withStore { store, _, _ in
            for index in 0..<55 {
                store.record(text: "pin-\(index)", eventId: "pin-\(index)", timestamp: Int64(index), source: .local)
                store.togglePin(try XCTUnwrap(store.entries.first { !$0.isPinned }))
            }
            XCTAssertEqual(store.entries.count, 55)
            store.clear()
            await store.waitForPendingOperations()
            XCTAssertEqual(store.entries.count, 55)
            let entry = try XCTUnwrap(store.entries.last)
            store.togglePin(entry)
            store.clear()
            await store.waitForPendingOperations()
            XCTAssertEqual(store.entries.count, 54)
            XCTAssertFalse(store.entries.contains { $0.eventId == entry.eventId })
        }
    }

    @MainActor
    func testCodeMaskingAndPinSurviveSensitiveReplacement() async throws {
        try await withStore { store, _, _ in
            store.record(text: "123456", eventId: "text", timestamp: 1, source: .local)
            store.togglePin(try XCTUnwrap(store.entries.first))
            store.record(text: "123456", eventId: "code", timestamp: 2, source: .remote, isOneTimeCode: true)
            let entry = try XCTUnwrap(store.entries.first)
            XCTAssertTrue(entry.isPinned)
            XCTAssertTrue(entry.isOneTimeCode == true)
            XCTAssertEqual(entry.displayText(revealed: false), "••••••")
            store.clear()
            await store.waitForPendingOperations()
            XCTAssertEqual(store.entries.count, 1)
        }
    }
}
