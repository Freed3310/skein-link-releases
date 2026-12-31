import AppKit
import XCTest
@testable import SkeinLinkMac

final class ClipboardImagePipelineTests: XCTestCase {
    private func image(width: Int = 16, height: Int = 12, noise: Bool = false) throws -> Data {
        let bitmap = try XCTUnwrap(NSBitmapImageRep(
            bitmapDataPlanes: nil, pixelsWide: width, pixelsHigh: height, bitsPerSample: 8,
            samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB,
            bytesPerRow: 0, bitsPerPixel: 0
        ))
        let pixels = try XCTUnwrap(bitmap.bitmapData)
        var seed: UInt32 = 42
        for y in 0..<height {
            for x in 0..<width {
                let offset = y * bitmap.bytesPerRow + x * 4
                for channel in 0..<3 {
                    seed = 1_664_525 &* seed &+ 1_013_904_223
                    pixels[offset + channel] = noise ? UInt8(truncatingIfNeeded: seed >> 24) : 128
                }
                pixels[offset + 3] = 255
            }
        }
        return try XCTUnwrap(bitmap.representation(using: .png, properties: [:]))
    }

    @MainActor
    private func withStore(_ body: (ClipboardHistoryStore, ClipboardImageWorker, URL) async throws -> Void) async throws {
        let suite = "skeinlink-pipeline-" + UUID().uuidString
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        let worker = ClipboardImageWorker()
        let store = ClipboardHistoryStore(defaults: defaults, imageDirectory: directory, worker: worker)
        await store.waitForPendingOperations()
        defer {
            defaults.removePersistentDomain(forName: suite)
            try? FileManager.default.removeItem(at: directory)
        }
        try await body(store, worker, directory)
        await store.waitForPendingOperations()
    }

    @MainActor
    func testClearDuringImagePreparationKeepsOnlyNewCopiesAndTheirFiles() async throws {
        let bytes = try image()
        try await withStore { store, worker, directory in
            let gate = DispatchSemaphore(value: 0)
            worker.enqueue { gate.wait() }
            store.record(imageData: bytes, mimeType: "image/png", eventId: "old", timestamp: 1, source: .remote)
            await Task.yield()
            store.clear()
            store.record(text: "new text", eventId: "text", timestamp: 2, source: .local)
            store.record(imageData: bytes, mimeType: "image/png", eventId: "new", timestamp: 3, source: .local)
            gate.signal()
            await store.waitForPendingOperations()
            XCTAssertEqual(store.entries.map(\.eventId), ["new", "text"])
            let entry = try XCTUnwrap(store.entries.first)
            let content = await store.content(for: entry)
            XCTAssertEqual(content, .image(data: bytes, mimeType: "image/png"))
            XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: directory.path).count, 1)
            let cached = try XCTUnwrap(store.preview(for: entry))
            XCTAssertTrue(cached === store.preview(for: entry))
            XCTAssertGreaterThan(cached.size.width, 0)
            XCTAssertLessThanOrEqual(cached.size.width, 112)
            XCTAssertLessThanOrEqual(cached.size.height, 72)
        }
    }

    @MainActor
    func testSlowImageDoesNotOvertakeLaterTextAndPinsStayFirst() async throws {
        let bytes = try image()
        try await withStore { store, worker, _ in
            store.record(text: "pin", eventId: "pin", timestamp: 0, source: .local)
            store.togglePin(try XCTUnwrap(store.entries.first))
            let gate = DispatchSemaphore(value: 0)
            worker.enqueue { gate.wait() }
            store.record(imageData: bytes, mimeType: "image/png", eventId: "image", timestamp: 1, source: .remote)
            store.record(text: "later", eventId: "text", timestamp: 2, source: .local)
            gate.signal()
            await store.waitForPendingOperations()
            XCTAssertEqual(store.entries.map(\.eventId), ["pin", "text", "image"])
            store.record(imageData: bytes, mimeType: "image/png", eventId: "recopy", timestamp: 3, source: .local)
            await store.waitForPendingOperations()
            XCTAssertEqual(store.entries.map(\.eventId), ["pin", "image", "text"])
            XCTAssertEqual(store.entries[1].source, .local)
        }
    }

    @MainActor
    func testClearInvalidatesAnImageReadAlreadyWaitingInWorker() async throws {
        let bytes = try image()
        try await withStore { store, worker, _ in
            store.record(imageData: bytes, mimeType: "image/png", eventId: "image", timestamp: 1, source: .remote)
            await store.waitForPendingOperations()
            let entry = try XCTUnwrap(store.entries.first)
            let gate = DispatchSemaphore(value: 0)
            worker.enqueue { gate.wait() }
            let read = Task { await store.content(for: entry) }
            await Task.yield()
            store.clear()
            gate.signal()
            let obsolete = await read.value
            XCTAssertNil(obsolete)
        }
    }

    @MainActor
    func testNewTextSupersedesImageNormalizationWithoutWaitingAndStopDiscardsIt() async throws {
        let bytes = try image()
        let pasteboard = NSPasteboard.withUniqueName()
        defer { pasteboard.releaseGlobally() }
        let worker = ClipboardImageWorker()
        let watcher = ClipboardWatcher(pasteboard: pasteboard, worker: worker)
        var received: [ClipboardContent] = []
        watcher.onLocalChange = { received.append($0) }
        let gate = DispatchSemaphore(value: 0)
        worker.enqueue { gate.wait() }
        pasteboard.clearContents()
        pasteboard.setData(bytes, forType: .png)
        watcher.poll()
        await Task.yield()
        pasteboard.clearContents()
        pasteboard.setString("new", forType: .string)
        watcher.poll()
        await Task.yield()
        XCTAssertEqual(received, [.text("new")])
        gate.signal()
        await worker.flush()
        await Task.yield()
        XCTAssertEqual(received, [.text("new")])
        pasteboard.clearContents()
        pasteboard.setData(bytes, forType: .png)
        watcher.poll()
        await Task.yield()
        watcher.stop()
        await worker.flush()
        await Task.yield()
        XCTAssertEqual(received, [.text("new")])
    }

    @MainActor
    func testFocusAndRemoteCopyInvalidateInFlightImageAndPreventEcho() async throws {
        let bytes = try image()
        let pasteboard = NSPasteboard.withUniqueName()
        defer { pasteboard.releaseGlobally() }
        let worker = ClipboardImageWorker()
        let watcher = ClipboardWatcher(pasteboard: pasteboard, worker: worker)
        var received: [ClipboardContent] = []
        watcher.onLocalChange = { received.append($0) }
        let gate = DispatchSemaphore(value: 0)
        worker.enqueue { gate.wait() }
        pasteboard.clearContents()
        pasteboard.setData(bytes, forType: .png)
        watcher.poll()
        await Task.yield()
        watcher.setFocusPaused(true)
        gate.signal()
        await worker.flush()
        await Task.yield()
        watcher.setFocusPaused(false)
        watcher.applyRemoteImage(bytes, mimeType: "image/png")
        watcher.poll()
        let reconnectContent = await watcher.currentContent
        XCTAssertEqual(reconnectContent, .image(data: bytes, mimeType: "image/png"))
        watcher.applyRemoteText("remote")
        watcher.poll()
        await Task.yield()
        XCTAssertTrue(received.isEmpty)
    }

    @MainActor
    func testAsyncReconnectReadRejectsContentReplacedBeforeNormalizationCompletes() async throws {
        let bytes = try image()
        let pasteboard = NSPasteboard.withUniqueName()
        defer { pasteboard.releaseGlobally() }
        let worker = ClipboardImageWorker()
        let watcher = ClipboardWatcher(pasteboard: pasteboard, worker: worker)
        let gate = DispatchSemaphore(value: 0)
        worker.enqueue { gate.wait() }
        pasteboard.clearContents()
        pasteboard.setData(bytes, forType: .png)
        let read = Task { await watcher.currentContent }
        await Task.yield()
        pasteboard.clearContents()
        pasteboard.setString("latest", forType: .string)
        gate.signal()
        let obsolete = await read.value
        XCTAssertNil(obsolete)
        let latest = await watcher.currentContent
        XCTAssertEqual(latest, .text("latest"))
    }

    @MainActor
    func testDeferredClearDuringStartupKeepsPinsAndNewCommands() async throws {
        let suite = "skeinlink-startup-clear-" + UUID().uuidString
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer {
            defaults.removePersistentDomain(forName: suite)
            try? FileManager.default.removeItem(at: directory)
        }
        var pinned = ClipboardHistoryEntry(eventId: "pin", text: "keep", timestamp: 0, source: .local)
        pinned.pinnedAt = 1
        let old = ClipboardHistoryEntry(eventId: "old", text: "old", timestamp: 1, source: .remote)
        defaults.set(try JSONEncoder().encode([pinned, old]), forKey: "skeinlink.clipboardHistory.v1")
        let worker = ClipboardImageWorker()
        let gate = DispatchSemaphore(value: 0)
        worker.enqueue { gate.wait() }
        let store = ClipboardHistoryStore(defaults: defaults, imageDirectory: directory, worker: worker)
        store.record(imageData: try image(), mimeType: "image/png", eventId: "obsolete-image", timestamp: 2, source: .remote)
        store.clear()
        store.record(text: "new", eventId: "new", timestamp: 3, source: .local)
        gate.signal()
        await store.waitForPendingOperations()
        XCTAssertEqual(store.entries.map(\.eventId), ["pin", "new"])
        XCTAssertTrue(store.entries.first?.isPinned == true)
    }

    @MainActor
    func testLargeNormalizationRunsOffMainActorWhileItRemainsResponsive() async throws {
        let worker = ClipboardImageWorker()
        let bytes = await worker.perform { try? self.image(width: 3000, height: 2000, noise: true) }
        let input = try XCTUnwrap(bytes)
        let baselineStart = Date()
        let baseline = ClipboardImageNormalizer.normalize(input)
        let baselineSeconds = Date().timeIntervalSince(baselineStart)
        var ticks = 0
        let timer = Timer.scheduledTimer(withTimeInterval: 0.01, repeats: true) { _ in ticks += 1 }
        defer { timer.invalidate() }
        let start = Date()
        let result = await worker.perform {
            XCTAssertFalse(Thread.isMainThread)
            return ClipboardImageNormalizer.normalize(input)
        }
        let seconds = Date().timeIntervalSince(start)
        XCTAssertEqual(result, baseline)
        XCTAssertGreaterThan(ticks, 5)
        print("POINT2 normalization: source=\(input.count), synchronous-main=\(baselineSeconds)s, worker=\(seconds)s, main-ticks=\(ticks)")
    }
}
