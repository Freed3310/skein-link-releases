import AppKit
import CoreGraphics
import XCTest
@testable import SkeinLinkMac

@MainActor
final class TransferPreviewCacheTests: XCTestCase {
    func testRealImageAndPdfThumbnailsAreBoundedAndCached() async throws {
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent("SkeinPreview-\(UUID())")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: directory) }
        let image = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 800, pixelsHigh: 400,
                                     bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true,
                                     isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
        let png = directory.appendingPathComponent("image.png")
        try XCTUnwrap(image.representation(using: .png, properties: [:])).write(to: png)
        let pdf = directory.appendingPathComponent("document.pdf")
        var box = CGRect(x: 0, y: 0, width: 200, height: 400)
        let context = try XCTUnwrap(CGContext(pdf as CFURL, mediaBox: &box, nil))
        context.beginPDFPage(nil)
        context.setFillColor(CGColor(gray: 1, alpha: 1))
        context.fill(box)
        context.endPDFPage()
        context.closePDF()
        let cache = TransferPreviewCache()
        for url in [png, pdf] {
            let preview = await cache.image(at: url, edge: 128)
            let result = try XCTUnwrap(preview)
            XCTAssertLessThanOrEqual(max(result.size.width, result.size.height), 128)
            let second = await cache.image(at: url, edge: 128)
            XCTAssertTrue(result === second)
        }
        let missing = await cache.image(at: directory.appendingPathComponent("missing.pdf"), edge: 128)
        XCTAssertNil(missing)
        let remote = await cache.image(at: URL(string: "https://example.com/image.png")!, edge: 128)
        XCTAssertNil(remote)
    }
}
