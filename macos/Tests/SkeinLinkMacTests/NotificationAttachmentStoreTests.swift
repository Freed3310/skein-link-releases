import XCTest
@testable import SkeinLinkMac

final class NotificationAttachmentStoreTests: XCTestCase {
    func testCachesIdenticalIconAtStablePngURL() throws {
        let directory = FileManager.default.temporaryDirectory
            .appendingPathComponent("SkeinLinkNotificationAttachmentTests-\(UUID())", isDirectory: true)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = NotificationAttachmentStore(directory: directory)
        let png = Data([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])

        let first = try store.cacheIcon(appId: "org.example.one", iconPng: png)
        let second = try store.cacheIcon(appId: "org.example.two", iconPng: png)

        XCTAssertEqual(first, second)
        XCTAssertEqual(first.pathExtension, "png")
        XCTAssertEqual(try Data(contentsOf: first), png)
    }
}
