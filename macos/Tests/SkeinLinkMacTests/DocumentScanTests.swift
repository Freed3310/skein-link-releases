import AppKit
import PDFKit
import XCTest
@testable import SkeinLinkMac

final class DocumentScanTests: XCTestCase {
    @MainActor private func withStore(_ body: (DocumentScanStore, FileTransferStore, URL) throws -> Void) throws {
        let suite = "skeinlink-document-test-" + UUID().uuidString
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        defer {
            defaults.removePersistentDomain(forName: suite)
            try? FileManager.default.removeItem(at: directory)
        }
        let files = FileTransferStore(defaults: defaults)
        try body(DocumentScanStore(transfers: files), files, directory)
    }

    private func incoming(_ id: String, state: FileTransferState = .completed, path: String? = nil) -> FileTransferItem {
        FileTransferItem(id: id, fileName: "Scan.pdf", mimeType: "application/pdf", sizeBytes: 100,
                         direction: .received, peerName: "Phone", progress: state == .completed ? 1 : 0.2,
                         state: state, timestamp: Date(), localPath: path)
    }

    private func pdf(_ directory: URL) throws -> URL {
        let url = directory.appendingPathComponent("Scan.pdf")
        let document = PDFDocument()
        let image = NSImage(size: NSSize(width: 200, height: 300), flipped: false) { rect in
            NSColor.white.setFill(); rect.fill()
            return true
        }
        document.insert(try XCTUnwrap(PDFPage(image: image)), at: 0)
        document.insert(try XCTUnwrap(PDFPage(image: image)), at: 1)
        XCTAssertTrue(document.write(to: url))
        return url
    }

    func testDocumentWireRoundTripAndOldCodeDefault() throws {
        let doc = Message.remoteScanRequest(requestId: "doc-1", expiresAt: 1_700_000_600_000, mode: "document")
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(doc)), doc)
        let code = Message.remoteScanRequest(requestId: "code-1", expiresAt: 1_700_000_060_000)
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(code)), code)
    }

    @MainActor func testResultBeforeFileWaitsForValidPublishedPDF() throws {
        try withStore { store, files, directory in
            _ = store.begin()
            let id = try XCTUnwrap(store.requestID)
            XCTAssertTrue(store.acceptResult(requestId: id, kind: "document", format: "PDF", value: id, error: nil))
            XCTAssertEqual(store.phase, .receiving)
            let url = try pdf(directory)
            files.begin(incoming(id, state: .inProgress, path: url.path))
            XCTAssertNil(store.fileURL)
            files.complete(id: id)
            XCTAssertEqual(store.phase, .ready)
            XCTAssertEqual(store.fileURL, url)
        }
    }

    @MainActor func testFileBeforeResultAndDuplicateResultDoNotLosePDF() throws {
        try withStore { store, files, directory in
            _ = store.begin()
            let id = try XCTUnwrap(store.requestID)
            let url = try pdf(directory)
            files.begin(incoming(id, path: url.path))
            XCTAssertEqual(store.phase, .ready)
            XCTAssertFalse(store.acceptResult(requestId: id, kind: "document", format: "PDF", value: id, error: nil))
            XCTAssertEqual(store.fileURL, url)
        }
    }

    @MainActor func testUnrelatedTransferAndWrongRequestCannotCompleteScan() throws {
        try withStore { store, files, directory in
            _ = store.begin()
            let id = try XCTUnwrap(store.requestID)
            files.begin(incoming("other", path: try pdf(directory).path))
            XCTAssertFalse(store.acceptResult(requestId: "other", kind: "document", format: "PDF", value: id, error: nil))
            XCTAssertEqual(store.phase, .waiting)
            XCTAssertTrue(store.acceptResult(requestId: id, kind: "barcode", format: "QR", value: "private data", error: nil))
            XCTAssertEqual(store.phase, .failed)
            XCTAssertNil(store.fileURL)
        }
    }

    @MainActor func testCorruptPDFAndExpiredResultFail() throws {
        try withStore { store, files, directory in
            _ = store.begin()
            let id = try XCTUnwrap(store.requestID)
            let url = directory.appendingPathComponent("fake.pdf")
            try Data("not a PDF".utf8).write(to: url)
            files.begin(incoming(id, path: url.path))
            XCTAssertEqual(store.phase, .failed)
            XCTAssertNil(store.fileURL)
            let now = Int64(Date().timeIntervalSince1970 * 1_000)
            _ = store.begin(now: now)
            let next = try XCTUnwrap(store.requestID)
            XCTAssertTrue(store.acceptResult(requestId: next, kind: "document", format: "PDF", value: next,
                                             error: nil, now: now + DocumentScanStore.requestTTL + 1))
            XCTAssertEqual(store.phase, .failed)
        }
    }

    @MainActor func testCancelledFailedAndResetRequestsIgnoreLateFiles() throws {
        try withStore { store, files, directory in
            _ = store.begin()
            let id = try XCTUnwrap(store.requestID)
            XCTAssertNil(store.begin())
            _ = store.acceptResult(requestId: id, kind: "", format: "", value: "", error: "cancelled")
            files.begin(incoming(id, path: try pdf(directory).path))
            XCTAssertEqual(store.phase, .idle)
            _ = store.begin()
            let next = try XCTUnwrap(store.requestID)
            files.begin(incoming(next, state: .failed))
            XCTAssertEqual(store.phase, .failed)
            _ = store.begin()
            let reset = try XCTUnwrap(store.requestID)
            store.reset()
            files.begin(incoming(reset, path: try pdf(directory).path))
            XCTAssertEqual(store.phase, .idle)
            XCTAssertNil(store.fileURL)
        }
    }
    @MainActor func testLocalCancelReturnsMatchingIDAndIgnoresLateResultAndFile() throws {
        try withStore { store, files, directory in
            _ = store.begin()
            let id = try XCTUnwrap(store.requestID)
            XCTAssertEqual(store.cancel(), id)
            XCTAssertEqual(store.phase, .idle)
            XCTAssertNil(store.cancel())
            XCTAssertFalse(store.acceptResult(requestId: id, kind: "document", format: "PDF", value: id, error: nil))
            files.begin(incoming(id, path: try pdf(directory).path))
            XCTAssertNil(store.fileURL)
            _ = store.begin()
            let next = try XCTUnwrap(store.requestID)
            XCTAssertFalse(store.acceptResult(requestId: id, kind: "", format: "", value: "", error: "cancelled"))
            XCTAssertEqual(store.requestID, next)
            XCTAssertEqual(store.phase, .waiting)
        }
    }

    func testCancelDocumentModeRoundTrip() throws {
        let cancel = Message.remoteScanRequest(requestId: UUID().uuidString.lowercased(), expiresAt: 1_700_000_000_000, mode: "cancel_document")
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(cancel)), cancel)
    }

    @MainActor func testPhoneCancellationSilentlyResetsAndAllowsAnotherRequest() throws {
        try withStore { store, files, _ in
            _ = store.begin()
            let old = try XCTUnwrap(store.requestID)
            files.begin(incoming(old, state: .inProgress))
            XCTAssertGreaterThan(store.progress, 0)
            XCTAssertTrue(store.acceptResult(requestId: old, kind: "", format: "", value: "", error: "cancelled"))
            XCTAssertEqual(store.phase, .idle)
            XCTAssertNil(store.error)
            XCTAssertEqual(store.progress, 0)
            XCTAssertFalse(store.isActive)
            XCTAssertNotNil(store.begin())
            let next = store.requestID
            XCTAssertFalse(store.acceptResult(requestId: old, kind: "", format: "", value: "", error: "cancelled"))
            XCTAssertEqual(store.requestID, next)
            XCTAssertEqual(store.phase, .waiting)
        }
    }

    @MainActor func testCancelledDocumentTransferAlsoResetsWithoutMessage() throws {
        try withStore { store, files, _ in
            _ = store.begin()
            let id = try XCTUnwrap(store.requestID)
            files.begin(incoming(id, state: .cancelled))
            XCTAssertEqual(store.phase, .idle)
            XCTAssertNil(store.error)
            XCTAssertFalse(store.isActive)
            XCTAssertNotNil(store.begin())
        }
    }

}
