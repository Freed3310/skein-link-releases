import CoreServices
import XCTest
@testable import SkeinLinkMac

@MainActor
final class SyncFolderSchedulerTests: XCTestCase {
    private let directory = FileManager.default.temporaryDirectory
    private var timing: SyncFolderScheduler.Timing {
        .init(coalesce: 0.03, safetyInitial: 2, safetyMaximum: 4, repairInitial: 0.03, repairMaximum: 0.08)
    }

    func testInvalidationAnywhereInBatchTakesPriorityAndTrashIsIgnored() {
        let flags = [FSEventStreamEventFlags(kFSEventStreamEventFlagItemModified), FSEventStreamEventFlags(kFSEventStreamEventFlagRootChanged)]
        flags.withUnsafeBufferPointer {
            XCTAssertEqual(SyncFolderWatcher.classify(paths: ["/Folder/note.txt", "/Folder"], flags: $0, root: "/Folder"), .invalidated)
        }
        [FSEventStreamEventFlags(kFSEventStreamEventFlagItemCreated)].withUnsafeBufferPointer {
            XCTAssertNil(SyncFolderWatcher.classify(paths: ["/Folder/.Skein Link Trash/file.txt"], flags: $0, root: "/Folder"))
        }
    }

    private func eventually(_ predicate: () -> Bool) async throws {
        for _ in 0..<300 {
            if predicate() { return }
            try await Task.sleep(for: .milliseconds(10))
        }
        XCTFail("Condition did not become true")
        throw CocoaError(.fileReadUnknown)
    }

    func testBurstCoalescesWithoutParallelChecksAndStopIgnoresLateEvents() async throws {
        let watcher = FakeFolderObserver()
        var checks = 0
        var release: CheckedContinuation<Void, Never>?
        let scheduler = SyncFolderScheduler(directory: directory, timing: timing, observe: { _, callback in
            watcher.callback = callback
            return watcher
        }) {
            checks += 1
            if checks == 1 { await withCheckedContinuation { release = $0 } }
            return .unchanged
        }
        scheduler.start()
        try await eventually { release != nil }
        for _ in 0..<100 { watcher.emit(.changed) }
        try await Task.sleep(for: .milliseconds(70))
        XCTAssertEqual(checks, 1)
        release?.resume()
        try await eventually { checks == 2 }
        for _ in 0..<100 { watcher.emit(.changed) }
        try await eventually { checks == 3 }
        try await Task.sleep(for: .milliseconds(70))
        XCTAssertEqual(checks, 3)
        scheduler.stop()
        watcher.emit(.changed)
        try await Task.sleep(for: .milliseconds(80))
        XCTAssertEqual(checks, 3)
        XCTAssertTrue(watcher.stopped)
    }

    func testStopDuringCheckDoesNotScheduleAnotherCheckAfterItFinishes() async throws {
        var checks = 0
        var release: CheckedContinuation<Void, Never>?
        let scheduler = SyncFolderScheduler(directory: directory, timing: timing, observe: { _, _ in nil }) {
            checks += 1
            await withCheckedContinuation { release = $0 }
            return .unchanged
        }
        scheduler.start()
        try await eventually { release != nil }
        scheduler.requestCheck()
        scheduler.stop()
        release?.resume()
        try await Task.sleep(for: .milliseconds(120))
        XCTAssertEqual(checks, 1)
    }

    func testUnavailableObserverIsRepairedAndOldCallbacksCannotInvalidateItsReplacement() async throws {
        var attempts = 0
        var checks = 0
        var watchers: [FakeFolderObserver] = []
        let scheduler = SyncFolderScheduler(directory: directory, timing: timing, observe: { _, callback in
            attempts += 1
            if attempts == 1 { return nil }
            let watcher = FakeFolderObserver()
            watcher.callback = callback
            watchers.append(watcher)
            return watcher
        }) { checks += 1; return .unchanged }
        defer { scheduler.stop() }
        scheduler.start()
        try await eventually { checks == 2 }
        XCTAssertEqual(attempts, 2)
        watchers[0].emit(.invalidated)
        try await eventually { watchers.count == 2 && checks == 3 }
        XCTAssertTrue(watchers[0].stopped)
        let before = checks
        watchers[0].emit(.invalidated)
        try await Task.sleep(for: .milliseconds(80))
        XCTAssertFalse(watchers[1].stopped)
        XCTAssertEqual(checks, before)
    }

    func testSafetyChecksContinueWithoutEventsAndBackOff() async throws {
        var instants: [Date] = []
        let scheduler = SyncFolderScheduler(
            directory: directory,
            timing: .init(coalesce: 0.01, safetyInitial: 0.04, safetyMaximum: 0.16),
            observe: { _, _ in FakeFolderObserver() }
        ) { instants.append(Date()); return .unchanged }
        defer { scheduler.stop() }
        scheduler.start()
        try await eventually { instants.count >= 4 }
        XCTAssertGreaterThanOrEqual(instants[1].timeIntervalSince(instants[0]), 0.035)
        XCTAssertGreaterThanOrEqual(instants[2].timeIntervalSince(instants[1]), 0.07)
        XCTAssertGreaterThanOrEqual(instants[3].timeIntervalSince(instants[2]), 0.14)
    }

    func testSafetyScanFindsAChangeEvenWhenAHealthyObserverMissesIt() async throws {
        let root = directory.appendingPathComponent("SyncMissedEvent-\(UUID())")
        let folder = root.appendingPathComponent("Folder")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: root) }
        let manager = SyncFolderManager(rootURL: root.appendingPathComponent("State"))
        var prepared: PreparedSyncFolderPackage?
        let scheduler = SyncFolderScheduler(
            directory: folder,
            timing: .init(coalesce: 0.01, safetyInitial: 0.04, safetyMaximum: 0.08),
            observe: { _, _ in FakeFolderObserver() }
        ) {
            do {
                prepared = try manager.preparePackage(directory: folder, originDeviceId: "mac")
                return .unchanged
            } catch { XCTFail("\(error)"); return .failed }
        }
        defer { scheduler.stop() }
        scheduler.start()
        try await eventually { manager.statistics.scans == 1 }
        try Data("a lost filesystem event".utf8).write(to: folder.appendingPathComponent("note.txt"))
        try await eventually { prepared != nil }
        XCTAssertGreaterThanOrEqual(manager.statistics.scans, 2)
    }

    func testNativeRootRenameInvalidatesObservationAndStopDrainsCallbacks() async throws {
        let root = directory.appendingPathComponent("SyncRootEvent-\(UUID())")
        let folder = root.appendingPathComponent("Folder")
        let renamed = root.appendingPathComponent("Renamed")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: root) }
        var invalidations = 0
        var events = 0
        let watcher = try XCTUnwrap(SyncFolderWatcher(directory: folder) { event in
            Task { @MainActor in
                events += 1
                if case .invalidated = event { invalidations += 1 }
            }
        })
        defer { watcher.stop() }
        try FileManager.default.moveItem(at: folder, to: renamed)
        try await eventually { invalidations > 0 }
        watcher.stop()
        await Task.yield()
        let stoppedAt = events
        try Data("after stop".utf8).write(to: renamed.appendingPathComponent("note.txt"))
        try await Task.sleep(for: .milliseconds(350))
        XCTAssertEqual(events, stoppedAt)
    }

    func testNativeRecursiveEventsSyncNestedEditsRenamesDeletionAndMultipleBatches() async throws {
        let root = directory.appendingPathComponent("SyncFolderEvents-\(UUID())")
        let mac = root.appendingPathComponent("Mac")
        let peer = root.appendingPathComponent("Peer")
        try FileManager.default.createDirectory(at: mac, withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: peer, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: root) }
        let sender = SyncFolderManager(rootURL: root.appendingPathComponent("SenderState"))
        let receiver = SyncFolderManager(rootURL: root.appendingPathComponent("ReceiverState"))
        var batches = 0
        var failures: [Error] = []
        var scheduler: SyncFolderScheduler!
        scheduler = SyncFolderScheduler(directory: mac, timing: timing) {
            do {
                guard let prepared = try sender.preparePackage(directory: mac, originDeviceId: "mac") else {
                    return .unchanged
                }
                defer { try? FileManager.default.removeItem(at: prepared.url) }
                let id = UUID().uuidString
                try sender.recordOutgoing(transferId: id, manifest: prepared.manifest)
                try receiver.applyPackage(prepared.url, to: peer, peerName: "Mac")
                sender.applyResult(transferId: id, success: true, error: nil)
                batches += 1
                scheduler.requestCheck()
                return .awaitingTransfer
            } catch { failures.append(error); return .failed }
        }
        defer { scheduler.stop(); scheduler = nil }
        scheduler.start()
        let nested = mac.appendingPathComponent("nested/deep")
        try FileManager.default.createDirectory(at: nested, withIntermediateDirectories: true)
        let note = nested.appendingPathComponent("note.txt")
        try Data("first".utf8).write(to: note)
        let peerNote = peer.appendingPathComponent("nested/deep/note.txt")
        try await eventually { (try? Data(contentsOf: peerNote)) == Data("first".utf8) }
        try Data("second with more text".utf8).write(to: note, options: .atomic)
        try await eventually { (try? Data(contentsOf: peerNote)) == Data("second with more text".utf8) }
        try FileManager.default.moveItem(at: mac.appendingPathComponent("nested"), to: mac.appendingPathComponent("renamed"))
        let renamed = peer.appendingPathComponent("renamed/deep/note.txt")
        try await eventually { FileManager.default.fileExists(atPath: renamed.path) && !FileManager.default.fileExists(atPath: peerNote.path) }
        try FileManager.default.removeItem(at: mac.appendingPathComponent("renamed/deep/note.txt"))
        try await eventually { !FileManager.default.fileExists(atPath: renamed.path) }
        XCTAssertTrue(FileManager.default.fileExists(atPath: peer.appendingPathComponent(".Skein Link Trash").path))
        for index in 0..<105 { try Data("\(index)".utf8).write(to: mac.appendingPathComponent("burst-\(index).txt")) }
        try await eventually { (try? FileManager.default.contentsOfDirectory(atPath: peer.path).filter { $0.hasPrefix("burst-") }.count) == 105 }
        XCTAssertGreaterThanOrEqual(batches, 6)
        XCTAssertTrue(failures.isEmpty, "\(failures)")
    }
}

private final class FakeFolderObserver: SyncFolderObserving {
    var callback: ((SyncFolderEvent) -> Void)?
    var stopped = false
    func emit(_ event: SyncFolderEvent) { callback?(event) }
    func stop() { stopped = true }
}
