import XCTest
@testable import SkeinLinkMac

final class SyncFolderManagerTests: XCTestCase {
    @MainActor
    func testBlockedScanDoesNotBlockSnapshotsOrResetRequestAndCannotBindNextFolder() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("SyncWorker-\(UUID())")
        let old = root.appendingPathComponent("Old")
        let new = root.appendingPathComponent("New")
        for directory in [old, new] { try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true) }
        defer { try? FileManager.default.removeItem(at: root) }
        try Data("old".utf8).write(to: old.appendingPathComponent("note.txt"))
        let fm = BlockingSyncFileManager()
        let manager = SyncFolderManager(fileManager: fm, rootURL: root.appendingPathComponent("State"), loadImmediately: false)
        let scan = Task {
            try await manager.perform {
                try manager.preparePackage(directory: old, originDeviceId: "mac")
            }
        }
        await fulfillment(of: [fm.entered], timeout: 3)
        defer { fm.release.signal() }
        let start = ProcessInfo.processInfo.systemUptime
        XCTAssertFalse(manager.hasPendingOutgoing)
        XCTAssertNil(manager.pendingTransferId)
        let generation = manager.invalidateFolder()
        let snapshotMilliseconds = (ProcessInfo.processInfo.systemUptime - start) * 1000
        XCTAssertLessThan(snapshotMilliseconds, 100)
        let reset = Task {
            try await manager.perform(generation: generation) { manager.resetForFolderChange(expectedGeneration: generation) }
        }
        await Task.yield()
        XCTAssertFalse(fm.didRelease)
        fm.release.signal()
        do { _ = try await scan.value; XCTFail("Old scan must not publish a package") }
        catch { XCTAssertTrue(error is CancellationError) }
        _ = try await reset.value
        let prepared = try await manager.perform(generation: generation) {
            try manager.preparePackage(directory: new, originDeviceId: "mac", expectedGeneration: generation)
        }
        XCTAssertNil(prepared)
        let reused = try await manager.perform { manager.canReuseDirectory(new) }
        XCTAssertTrue(reused)
        XCTAssertNil(manager.pendingTransferId)
        print("POINT2_UI_SNAPSHOT snapshotAndInvalidationMs=\(snapshotMilliseconds)")
    }

    @MainActor
    func testQueuedOldWorkIsRejectedAndPublishedStatusFromOldGenerationIsIgnored() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("SyncStale-\(UUID())")
        defer { try? FileManager.default.removeItem(at: root) }
        let manager = SyncFolderManager(rootURL: root)
        let oldGeneration = manager.currentFolderGeneration
        manager.report(POSIXError(.EIO))
        let generation = manager.invalidateFolder()
        _ = try await manager.perform(generation: generation) { manager.resetForFolderChange(expectedGeneration: generation) }
        do {
            try await manager.perform(generation: oldGeneration) {
                XCTFail("Stale operation must never run")
            }
            XCTFail("Expected cancellation")
        } catch { XCTAssertTrue(error is CancellationError) }
        await Task.yield()
        XCTAssertNil(manager.lastError)
        XCTAssertFalse(manager.isSyncing)
    }

    func testResetReturnsPersistedTransferEvenAfterSnapshotWasInvalidated() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("SyncReset-\(UUID())")
        defer { try? FileManager.default.removeItem(at: root) }
        let manager = SyncFolderManager(rootURL: root)
        try manager.recordOutgoing(transferId: "old-transfer", manifest: .syncFolderBatch(
            batchId: "batch", originDeviceId: "mac", createdAt: 1, entries: []
        ))
        let generation = manager.invalidateFolder()
        XCTAssertNil(manager.pendingTransferId)
        let transfer = try await manager.perform(generation: generation) {
            manager.resetForFolderChange(expectedGeneration: generation)
        }
        XCTAssertEqual(transfer, "old-transfer")
        XCTAssertNil(manager.pendingTransferId)
        XCTAssertFalse(FileManager.default.fileExists(atPath: root.appendingPathComponent("pending.json").path))
    }

    @MainActor
    func testResetDuringPublicationDoesNotConfirmOldBatch() async throws {
        let entered = expectation(description: "Atomic publication is held on the file worker")
        let release = DispatchSemaphore(value: 0)
        let rig = try PublicationRig(replace: { source, target in
            try SyncFolderManager.atomicReplace(source, target)
            entered.fulfill()
            guard release.wait(timeout: .now() + 5) == .success else { throw POSIXError(.ETIMEDOUT) }
        })
        defer { rig.close() }
        let manager = rig.receiver
        let applying = Task {
            try await manager.perform { try manager.applyPackage(rig.update.url, to: rig.target, peerName: "Mac") }
        }
        await fulfillment(of: [entered], timeout: 3)
        defer { release.signal() }
        let generation = manager.invalidateFolder()
        let reset = Task {
            try await manager.perform(generation: generation) { manager.resetForFolderChange(expectedGeneration: generation) }
        }
        release.signal()
        do { try await applying.value; XCTFail("Old batch must not be confirmed") }
        catch { XCTAssertTrue(error is CancellationError) }
        _ = try await reset.value
        XCTAssertEqual(try Data(contentsOf: rig.file), Data("updated content".utf8))
        XCTAssertFalse(FileManager.default.fileExists(atPath: rig.receiverState.appendingPathComponent("baseline.json").path))
        XCTAssertFalse(FileManager.default.fileExists(atPath: rig.receiverState.appendingPathComponent("applied.json").path))
        XCTAssertNil(manager.pendingTransferId)
    }

    func testAtomicRenameFailurePreservesOriginalAndStaging() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("SyncRename-\(UUID())")
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: root) }
        let target = root.appendingPathComponent("note.txt")
        try Data("old".utf8).write(to: target)
        XCTAssertThrowsError(try SyncFolderManager.atomicReplace(root.appendingPathComponent("missing"), target))
        XCTAssertEqual(try Data(contentsOf: target), Data("old".utf8))

        let staging = root.appendingPathComponent("new.part")
        try Data("new".utf8).write(to: staging)
        XCTAssertThrowsError(try SyncFolderManager.atomicReplace(staging, root))
        XCTAssertEqual(try Data(contentsOf: staging), Data("new".utf8))
        XCTAssertEqual(try Data(contentsOf: target), Data("old".utf8))
        try SyncFolderManager.atomicReplace(staging, target)
        XCTAssertEqual(try Data(contentsOf: target), Data("new".utf8))
        XCTAssertFalse(FileManager.default.fileExists(atPath: staging.path))
    }

    func testPublicationFailureKeepsOriginalAndDoesNotConfirmBaselineOrBatch() throws {
        let rig = try PublicationRig(replace: { _, _ in throw POSIXError(.EACCES) })
        defer { rig.close() }
        let baseline = try Data(contentsOf: rig.receiverState.appendingPathComponent("baseline.json"))
        let applied = try Data(contentsOf: rig.receiverState.appendingPathComponent("applied.json"))
        XCTAssertThrowsError(try rig.receiver.applyPackage(rig.update.url, to: rig.target, peerName: "Mac"))
        XCTAssertEqual(try Data(contentsOf: rig.file), Data("old".utf8))
        XCTAssertEqual(try Data(contentsOf: rig.receiverState.appendingPathComponent("baseline.json")), baseline)
        XCTAssertEqual(try Data(contentsOf: rig.receiverState.appendingPathComponent("applied.json")), applied)
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: rig.target.path), ["note.txt"])
        let restarted = SyncFolderManager(rootURL: rig.receiverState)
        try restarted.applyPackage(rig.update.url, to: rig.target, peerName: "Mac")
        try restarted.applyPackage(rig.update.url, to: rig.target, peerName: "Mac")
        XCTAssertEqual(try Data(contentsOf: rig.file), Data("updated content".utf8))
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: rig.target.path), ["note.txt"])
    }

    func testErrorAfterAtomicPublicationRetainsNewFileAndRetryDoesNotCreateConflict() throws {
        let rig = try PublicationRig(replace: { source, target in
            try SyncFolderManager.atomicReplace(source, target)
            throw POSIXError(.EIO)
        })
        defer { rig.close() }
        let baseline = try Data(contentsOf: rig.receiverState.appendingPathComponent("baseline.json"))
        XCTAssertThrowsError(try rig.receiver.applyPackage(rig.update.url, to: rig.target, peerName: "Mac"))
        XCTAssertEqual(try Data(contentsOf: rig.file), Data("updated content".utf8))
        XCTAssertEqual(try Data(contentsOf: rig.receiverState.appendingPathComponent("baseline.json")), baseline)
        let restarted = SyncFolderManager(rootURL: rig.receiverState)
        try restarted.applyPackage(rig.update.url, to: rig.target, peerName: "Mac")
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: rig.target.path), ["note.txt"])
    }

    func testOutOfSpaceDuringStagingKeepsOriginalAndBaseline() throws {
        let fm = PublicationSpaceFileManager()
        let rig = try PublicationRig(fileManager: fm)
        defer { rig.close() }
        let baseline = try Data(contentsOf: rig.receiverState.appendingPathComponent("baseline.json"))
        fm.rejectStaging = true
        XCTAssertThrowsError(try rig.receiver.applyPackage(rig.update.url, to: rig.target, peerName: "Mac"))
        XCTAssertEqual(try Data(contentsOf: rig.file), Data("old".utf8))
        XCTAssertEqual(try Data(contentsOf: rig.receiverState.appendingPathComponent("baseline.json")), baseline)
    }

    func testLateWorkerFromPreviousFolderCannotBindOrMutateTheNewFolderState() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("SyncGeneration-\(UUID())")
        let old = root.appendingPathComponent("Old")
        let new = root.appendingPathComponent("New")
        for url in [old, new] { try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true) }
        defer { try? FileManager.default.removeItem(at: root) }
        try Data("old file".utf8).write(to: old.appendingPathComponent("old.txt"))
        let manager = SyncFolderManager(rootURL: root.appendingPathComponent("State"))
        let generation = manager.currentFolderGeneration
        manager.resetForFolderChange()
        let before = manager.statistics
        XCTAssertThrowsError(try manager.preparePackage(directory: old, originDeviceId: "mac", expectedGeneration: generation)) {
            XCTAssertTrue($0 is CancellationError)
        }
        XCTAssertEqual(manager.statistics.scans, before.scans)
        XCTAssertEqual(manager.statistics.baselineReads, before.baselineReads)
        XCTAssertNil(try manager.preparePackage(directory: new, originDeviceId: "mac", expectedGeneration: manager.currentFolderGeneration))
        XCTAssertTrue(manager.canReuseDirectory(new))
    }

    func testIdleChecksReuseStateAndPendingIsDurableAcrossRestart() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("SyncCache-\(UUID())")
        let folder = root.appendingPathComponent("Folder")
        let state = root.appendingPathComponent("State")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: root) }
        try Data("initial".utf8).write(to: folder.appendingPathComponent("note.txt"))
        var manager: SyncFolderManager? = SyncFolderManager(rootURL: state)
        let prepared = try XCTUnwrap(manager?.preparePackage(directory: folder, originDeviceId: "mac"))
        try manager?.recordOutgoing(transferId: "pending", manifest: prepared.manifest)
        let before = try XCTUnwrap(manager?.statistics)
        for _ in 0..<20 {
            XCTAssertTrue(try XCTUnwrap(manager?.hasPendingOutgoing))
            XCTAssertNil(try manager?.preparePackage(directory: folder, originDeviceId: "mac"))
        }
        XCTAssertEqual(manager?.statistics.pendingReads, before.pendingReads)
        XCTAssertEqual(manager?.statistics.scans, before.scans)
        manager = nil
        let restored = SyncFolderManager(rootURL: state)
        XCTAssertEqual(restored.pendingTransferId, "pending")
        restored.applyResult(transferId: "pending", success: true, error: nil)
        let loaded = restored.statistics
        for _ in 0..<20 { XCTAssertNil(try restored.preparePackage(directory: folder, originDeviceId: "mac")) }
        XCTAssertEqual(restored.statistics.baselineReads, loaded.baselineReads)
        XCTAssertEqual(restored.statistics.pendingReads, loaded.pendingReads)
        XCTAssertEqual(restored.statistics.scans - loaded.scans, 20)
        try Data("updated and longer".utf8).write(to: folder.appendingPathComponent("note.txt"))
        XCTAssertNotNil(try restored.preparePackage(directory: folder, originDeviceId: "mac"))
    }

    func testUnavailableOrReplacedRootCannotProduceDeletionAndCanBeReboundExplicitly() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("SyncRoot-\(UUID())")
        let folder = root.appendingPathComponent("Folder")
        let moved = root.appendingPathComponent("Moved")
        let state = root.appendingPathComponent("State")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: root) }
        try Data("preserve".utf8).write(to: folder.appendingPathComponent("note.txt"))
        let manager = SyncFolderManager(rootURL: state)
        let prepared = try XCTUnwrap(manager.preparePackage(directory: folder, originDeviceId: "mac"))
        try manager.recordOutgoing(transferId: "initial", manifest: prepared.manifest)
        manager.applyResult(transferId: "initial", success: true, error: nil)
        let baseline = try Data(contentsOf: state.appendingPathComponent("baseline.json"))
        XCTAssertTrue(manager.canReuseDirectory(folder))
        try FileManager.default.moveItem(at: folder, to: moved)
        XCTAssertThrowsError(try manager.preparePackage(directory: folder, originDeviceId: "mac"))
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        XCTAssertFalse(manager.canReuseDirectory(folder))
        XCTAssertThrowsError(try manager.preparePackage(directory: folder, originDeviceId: "mac"))
        XCTAssertEqual(try Data(contentsOf: state.appendingPathComponent("baseline.json")), baseline)
        try FileManager.default.removeItem(at: folder)
        try FileManager.default.moveItem(at: moved, to: folder)
        XCTAssertNil(try manager.preparePackage(directory: folder, originDeviceId: "mac"))
        manager.resetForFolderChange()
        let replacement = root.appendingPathComponent("Replacement")
        try FileManager.default.createDirectory(at: replacement, withIntermediateDirectories: true)
        XCTAssertNil(try manager.preparePackage(directory: replacement, originDeviceId: "mac"))
    }

    func testInterruptedNestedScanLeavesBaselineIntact() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("SyncUnreadable-\(UUID())")
        let folder = root.appendingPathComponent("Folder")
        let nested = folder.appendingPathComponent("nested")
        let state = root.appendingPathComponent("State")
        try FileManager.default.createDirectory(at: nested, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: root) }
        try Data("preserve".utf8).write(to: nested.appendingPathComponent("note.txt"))
        let fileManager = InterruptedScanFileManager()
        let manager = SyncFolderManager(fileManager: fileManager, rootURL: state)
        let prepared = try XCTUnwrap(manager.preparePackage(directory: folder, originDeviceId: "mac"))
        try manager.recordOutgoing(transferId: "initial", manifest: prepared.manifest)
        manager.applyResult(transferId: "initial", success: true, error: nil)
        let baseline = try Data(contentsOf: state.appendingPathComponent("baseline.json"))
        fileManager.interrupt = true
        XCTAssertThrowsError(try manager.preparePackage(directory: folder, originDeviceId: "mac"))
        XCTAssertEqual(try Data(contentsOf: state.appendingPathComponent("baseline.json")), baseline)
        XCTAssertFalse(manager.hasPendingOutgoing)
    }

    func testSyncsChangesPreservesConflictAndMovesDeletionToTrash() throws {
        let temporary = FileManager.default.temporaryDirectory
            .appendingPathComponent("SyncFolderManagerTests-\(UUID().uuidString)", isDirectory: true)
        let macFolder = temporary.appendingPathComponent("Mac", isDirectory: true)
        let androidFolder = temporary.appendingPathComponent("Android", isDirectory: true)
        let macState = temporary.appendingPathComponent("MacState", isDirectory: true)
        let androidState = temporary.appendingPathComponent("AndroidState", isDirectory: true)
        try FileManager.default.createDirectory(at: macFolder, withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: androidFolder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: temporary) }

        let mac = SyncFolderManager(rootURL: macState)
        let android = SyncFolderManager(rootURL: androidState)
        let source = macFolder.appendingPathComponent("note.txt")
        let destination = androidFolder.appendingPathComponent("note.txt")
        try Data("first".utf8).write(to: source)

        let first = try XCTUnwrap(mac.preparePackage(directory: macFolder, originDeviceId: "mac"))
        try android.applyPackage(first.url, to: androidFolder, peerName: "Mac")
        try android.applyPackage(first.url, to: androidFolder, peerName: "Mac")
        try mac.recordOutgoing(transferId: "first-transfer", manifest: first.manifest)
        mac.applyResult(transferId: "first-transfer", success: true, error: nil)
        XCTAssertEqual(try String(contentsOf: destination, encoding: .utf8), "first")

        try Data("local Android edit".utf8).write(to: destination)
        try Data("second from Mac".utf8).write(to: source)
        let conflict = try XCTUnwrap(mac.preparePackage(directory: macFolder, originDeviceId: "mac"))
        try android.applyPackage(conflict.url, to: androidFolder, peerName: "MacBook Pro")
        try mac.recordOutgoing(transferId: "conflict-transfer", manifest: conflict.manifest)
        mac.applyResult(transferId: "conflict-transfer", success: true, error: nil)

        XCTAssertEqual(try String(contentsOf: destination, encoding: .utf8), "local Android edit")
        let conflictFile = try FileManager.default.contentsOfDirectory(at: androidFolder, includingPropertiesForKeys: nil)
            .first { $0.lastPathComponent.contains("конфликт") }
        XCTAssertNotNil(conflictFile)
        XCTAssertEqual(try conflictFile.map { try String(contentsOf: $0, encoding: .utf8) }, "second from Mac")

        let reply = try XCTUnwrap(android.preparePackage(directory: androidFolder, originDeviceId: "android"))
        try android.recordOutgoing(transferId: "return-winner", manifest: reply.manifest)
        try mac.applyPackage(reply.url, to: macFolder, peerName: "Android")
        android.applyResult(transferId: "return-winner", success: true, error: nil)
        XCTAssertEqual(try String(contentsOf: source, encoding: .utf8), "local Android edit")
        try FileManager.default.removeItem(at: source)
        let deletion = try XCTUnwrap(mac.preparePackage(directory: macFolder, originDeviceId: "mac"))
        try android.applyPackage(deletion.url, to: androidFolder, peerName: "Mac")
        XCTAssertFalse(FileManager.default.fileExists(atPath: destination.path))
        let trash = androidFolder.appendingPathComponent(".Skein Link Trash", isDirectory: true)
        XCTAssertTrue(FileManager.default.fileExists(atPath: trash.path))
    }
}

private final class BlockingSyncFileManager: FileManager, @unchecked Sendable {
    let entered = XCTestExpectation(description: "Provider entered slow scan")
    let release = DispatchSemaphore(value: 0)
    private let stateLock = NSLock()
    private var released = false
    var didRelease: Bool { stateLock.withLock { released } }

    override func contentsOfDirectory(
        at url: URL, includingPropertiesForKeys keys: [URLResourceKey]?,
        options mask: FileManager.DirectoryEnumerationOptions = []
    ) throws -> [URL] {
        if url.lastPathComponent == "Old" {
            entered.fulfill()
            guard release.wait(timeout: .now() + 5) == .success else { throw CocoaError(.fileReadUnknown) }
            stateLock.withLock { released = true }
        }
        return try super.contentsOfDirectory(at: url, includingPropertiesForKeys: keys, options: mask)
    }
}

private final class PublicationRig {
    let root = FileManager.default.temporaryDirectory.appendingPathComponent("SyncPublication-\(UUID())")
    let target: URL
    let receiverState: URL
    let receiver: SyncFolderManager
    let update: PreparedSyncFolderPackage
    var file: URL { target.appendingPathComponent("note.txt") }

    init(
        fileManager: FileManager = .default,
        replace: @escaping (URL, URL) throws -> Void = SyncFolderManager.atomicReplace
    ) throws {
        let source = root.appendingPathComponent("Source")
        target = root.appendingPathComponent("Target")
        receiverState = root.appendingPathComponent("ReceiverState")
        for directory in [source, target] {
            try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        }
        receiver = SyncFolderManager(fileManager: fileManager, rootURL: receiverState, replaceFile: replace)
        let sender = SyncFolderManager(rootURL: root.appendingPathComponent("SenderState"))
        let file = source.appendingPathComponent("note.txt")
        try Data("old".utf8).write(to: file)
        let initial = try XCTUnwrap(sender.preparePackage(directory: source, originDeviceId: "source"))
        try receiver.applyPackage(initial.url, to: target, peerName: "Mac")
        try sender.recordOutgoing(transferId: "initial", manifest: initial.manifest)
        sender.applyResult(transferId: "initial", success: true, error: nil)
        try Data("updated content".utf8).write(to: file)
        update = try XCTUnwrap(sender.preparePackage(directory: source, originDeviceId: "source"))
    }

    func close() { try? FileManager.default.removeItem(at: root) }
}

private final class PublicationSpaceFileManager: FileManager, @unchecked Sendable {
    var rejectStaging = false

    override func copyItem(at srcURL: URL, to dstURL: URL) throws {
        if rejectStaging, dstURL.pathExtension == "part" { throw CocoaError(.fileWriteOutOfSpace) }
        try super.copyItem(at: srcURL, to: dstURL)
    }
}

private final class InterruptedScanFileManager: FileManager, @unchecked Sendable {
    var interrupt = false
    override func contentsOfDirectory(
        at url: URL,
        includingPropertiesForKeys keys: [URLResourceKey]?,
        options mask: FileManager.DirectoryEnumerationOptions = []
    ) throws -> [URL] {
        if interrupt, url.lastPathComponent == "nested" {
            throw CocoaError(.fileReadNoPermission)
        }
        return try super.contentsOfDirectory(at: url, includingPropertiesForKeys: keys, options: mask)
    }
}

final class SyncFolderConvergenceTests: XCTestCase {
    func testSimultaneousOfflineBatchesConvergeWithoutCopiesOfTheCurrentContent() throws {
        for acknowledgeImmediately in [false, true] {
            let root = FileManager.default.temporaryDirectory.appendingPathComponent("SyncConvergence-\(UUID())")
            defer { try? FileManager.default.removeItem(at: root) }
            let left = root.appendingPathComponent("Left"), right = root.appendingPathComponent("Right")
            for url in [left, right] { try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true) }
            let a = SyncFolderManager(rootURL: root.appendingPathComponent("A-State"))
            let b = SyncFolderManager(rootURL: root.appendingPathComponent("B-State"))
            try Data("common".utf8).write(to: left.appendingPathComponent("note.txt"))
            let initial = try XCTUnwrap(a.preparePackage(directory: left, originDeviceId: "mac"))
            try a.recordOutgoing(transferId: "initial", manifest: initial.manifest)
            try b.applyPackage(initial.url, to: right, peerName: "Mac")
            a.applyResult(transferId: "initial", success: true, error: nil)
            try Data("offline Mac version".utf8).write(to: left.appendingPathComponent("note.txt"))
            try Data("offline Android version".utf8).write(to: right.appendingPathComponent("note.txt"))
            var converged = false
            for round in 0..<8 {
                let outgoingA = try a.preparePackage(directory: left, originDeviceId: "mac")
                let outgoingB = try b.preparePackage(directory: right, originDeviceId: "android")
                if outgoingA == nil && outgoingB == nil { converged = true; break }
                let transferA = "a-\(round)", transferB = "b-\(round)"
                if let outgoingA { try a.recordOutgoing(transferId: transferA, manifest: outgoingA.manifest) }
                if let outgoingB { try b.recordOutgoing(transferId: transferB, manifest: outgoingB.manifest) }
                if let outgoingA {
                    try b.applyPackage(outgoingA.url, to: right, peerName: "Mac")
                    if acknowledgeImmediately { a.applyResult(transferId: transferA, success: true, error: nil) }
                }
                if let outgoingB {
                    try a.applyPackage(outgoingB.url, to: left, peerName: "Android")
                    b.applyResult(transferId: transferB, success: true, error: nil)
                }
                if outgoingA != nil && !acknowledgeImmediately {
                    a.applyResult(transferId: transferA, success: true, error: nil)
                }
            }
            let leftFiles = try files(left), rightFiles = try files(right)
            print("FOLLOWUP2_CONVERGENCE immediate=\(acknowledgeImmediately) converged=\(converged) left=\(leftFiles) right=\(rightFiles)")
            XCTAssertTrue(converged, "Simultaneously captured batches must settle")
            XCTAssertEqual(leftFiles, rightFiles)
            XCTAssertEqual(leftFiles.count, 2, "Keep exactly the two distinct versions")
            XCTAssertEqual(Set(leftFiles.values), Set(["offline Mac version", "offline Android version"]))
        }
    }

    func testContentConflictNamesAgreeWithAndroid() {
        let hash = String(repeating: "0123456789abcdef", count: 4)
        let suffix = " (конфликт 0123456789abcdef)"
        let cases = ["report.pdf": "report\(suffix).pdf", "README": "README\(suffix)",
                     ".env": ".env\(suffix)", "name.": "name.\(suffix)",
                     "a.b.c": "a.b\(suffix).c", "Отчёт.текст": "Отчёт\(suffix).текст"]
        for (name, expected) in cases { XCTAssertEqual(SyncFolderManager.contentConflictName(name, hash: hash), expected) }
    }

    func testOccupiedContentNameAndNewBatchReuseSameVerifiedFallback() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("SyncCollision-\(UUID())")
        defer { try? FileManager.default.removeItem(at: root) }
        let source = root.appendingPathComponent("Source"), target = root.appendingPathComponent("Target")
        for url in [source, target] { try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true) }
        let sender = SyncFolderManager(rootURL: root.appendingPathComponent("Sender"))
        let receiver = SyncFolderManager(rootURL: root.appendingPathComponent("Receiver"))
        try Data("offline Mac version".utf8).write(to: source.appendingPathComponent("note.txt"))
        try Data("offline Android version".utf8).write(to: target.appendingPathComponent("note.txt"))
        let initial = try XCTUnwrap(sender.preparePackage(directory: source, originDeviceId: "mac"))
        guard case let .syncFolderBatch(_, _, _, entries) = initial.manifest, let hash = entries.first?.sha256 else {
            return XCTFail("Expected captured version")
        }
        let occupied = target.appendingPathComponent(SyncFolderManager.contentConflictName("note.txt", hash: hash))
        try Data("user-owned content".utf8).write(to: occupied)
        try receiver.applyPackage(initial.url, to: target, peerName: "Mac")
        let next = try XCTUnwrap(sender.preparePackage(directory: source, originDeviceId: "mac"))
        try receiver.applyPackage(next.url, to: target, peerName: "Other name")
        let content = try files(target)
        XCTAssertEqual(content.count, 3)
        XCTAssertEqual(Set(content.values), Set(["offline Mac version", "offline Android version", "user-owned content"]))
        XCTAssertEqual(try String(contentsOf: occupied, encoding: .utf8), "user-owned content")
    }

    private func files(_ root: URL) throws -> [String: String] {
        try FileManager.default.contentsOfDirectory(at: root, includingPropertiesForKeys: nil)
            .filter { !$0.lastPathComponent.hasPrefix(".") }
            .reduce(into: [:]) { result, url in result[url.lastPathComponent] = try String(contentsOf: url, encoding: .utf8) }
    }
}
