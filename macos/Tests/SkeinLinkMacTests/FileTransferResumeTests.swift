import XCTest
@testable import SkeinLinkMac

final class FileTransferResumeTests: XCTestCase {
    @MainActor
    func testCancelledSyncPublicationCannotReplayIntoAnotherFolder() async throws {
        try await checkSyncPublicationFailure(CancellationError(), retryable: false)
    }

    @MainActor
    func testUnavailableSyncFolderAndIOFailureRetainAutomaticReplay() async throws {
        try await checkSyncPublicationFailure(SyncFolderError.directoryUnavailable, retryable: true)
        try await checkSyncPublicationFailure(CocoaError(.fileReadNoPermission), retryable: true)
    }

    @MainActor
    private func checkSyncPublicationFailure(_ error: Error, retryable: Bool) async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: root) }
        let destination = root.appendingPathComponent("incoming.skeinsync")
        let payload = Data("verified incoming package".utf8)
        try payload.write(to: destination)
        let digest = try FileTransferHTTPServer.sha256Hex(of: destination)
        let ledger = FileTransferLedger(url: root.appendingPathComponent("incoming.json"))
        let now = Date()
        let entry = FileTransferLedgerEntry(
            transferId: "cancelled-sync", fileName: destination.lastPathComponent,
            mimeType: skeinLinkSyncPackageMIME, totalBytes: Int64(payload.count), sha256: digest,
            temporaryPath: root.appendingPathComponent("incoming.part").path, destinationPath: destination.path,
            isFolderArchive: false, purpose: BrowserUploadPurpose.sync.rawValue, browserRequestId: nil,
            ownerGeneration: "owner", confirmedOffset: 0, prefixSHA256: FileTransferHTTPServer.emptySHA256,
            state: .partial, terminalResult: nil, createdAt: now, updatedAt: now
        )
        try ledger.begin(entry)
        try ledger.checkpoint(transferId: entry.transferId, offset: entry.totalBytes, prefixSHA256: digest)
        try ledger.markPublishing(transferId: entry.transferId)
        let suite = "CancelledSync.\(UUID())"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let server = FileTransferHTTPServer(
            store: FileTransferStore(defaults: defaults),
            storageSettings: FileStorageSettingsStore(defaults: defaults, defaultDirectoryURL: root),
            uploadLedger: ledger,
            outgoingLedger: OutgoingFileOfferLedger(url: root.appendingPathComponent("outgoing.json"), sourceRoot: root.appendingPathComponent("sources")),
            peerNameProvider: { "Phone" }
        )
        let first = expectation(description: "Old folder callback was cancelled")
        let replay = expectation(description: "Publication replay")
        replay.isInverted = !retryable
        let retained = retryable ? expectation(description: "Retryable failure retains publishing ledger") : nil
        if let retained { server.onError = { _ in retained.fulfill() } }
        let counterLock = NSLock()
        var calls = 0
        server.onSyncFolderPackageReady = { _ in
            let count = counterLock.withLock { calls += 1; return calls }
            if count == 1 { first.fulfill(); throw error }
            replay.fulfill()
        }
        if retryable {
            let pending = expectation(description: "Unavailable folder keeps checkpoint pending")
            XCTAssertTrue(server.retrySyncPublicationForCheckpoint(
                transferId: entry.transferId, fileName: entry.fileName, totalBytes: entry.totalBytes, sha256: digest,
                completion: { stillPublishing in
                    XCTAssertTrue(stillPublishing)
                    pending.fulfill()
                }
            ))
            await fulfillment(of: [pending], timeout: 3)
        } else { server.replayPendingSyncPackages() }
        await fulfillment(of: [first], timeout: 3)
        if let retained {
            await fulfillment(of: [retained], timeout: 3)
        } else {
            let deadline = Date().addingTimeInterval(2)
            while ledger.entry(for: entry.transferId)?.state == .publishing, Date() < deadline {
                try await Task.sleep(nanoseconds: 10_000_000)
            }
        }
        XCTAssertEqual(ledger.entry(for: entry.transferId)?.state, retryable ? .publishing : nil)
        if retryable {
            XCTAssertFalse(server.retrySyncPublicationForCheckpoint(
                transferId: entry.transferId, fileName: "other.skeinsync", totalBytes: entry.totalBytes, sha256: digest,
                completion: { _ in XCTFail("Mismatched metadata must not retry publication") }
            ))
            let checkpoint = expectation(description: "Checkpoint request retries pending publication")
            XCTAssertTrue(server.retrySyncPublicationForCheckpoint(
                transferId: entry.transferId, fileName: entry.fileName, totalBytes: entry.totalBytes, sha256: digest,
                completion: { stillPublishing in
                    XCTAssertFalse(stillPublishing)
                    checkpoint.fulfill()
                }
            ))
            await fulfillment(of: [checkpoint], timeout: 3)
        } else { server.replayPendingSyncPackages() }
        await fulfillment(of: [replay], timeout: retryable ? 3 : 0.1)
        let deadline = Date().addingTimeInterval(2)
        while retryable, ledger.entry(for: entry.transferId)?.state == .publishing, Date() < deadline {
            try await Task.sleep(nanoseconds: 10_000_000)
        }
        XCTAssertEqual(ledger.entry(for: entry.transferId)?.state, retryable ? .completed : nil)
        XCTAssertEqual(FileManager.default.fileExists(atPath: destination.path), retryable)
        if !retryable {
            try ledger.begin(entry)
            XCTAssertEqual(ledger.entry(for: entry.transferId)?.confirmedOffset, 0)
            XCTAssertEqual(ledger.entry(for: entry.transferId)?.state, .partial)
        }
    }

    func testPartialAndTerminalLedgerSurviveRecreation() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        defer { try? FileManager.default.removeItem(at: root) }
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        let ledgerURL = root.appendingPathComponent("ledger.json")
        let temporary = root.appendingPathComponent(".transfer.skeinpart")
        let destination = root.appendingPathComponent("report.txt")
        let payload = Data("durable resume".utf8)
        try payload.write(to: temporary)
        let digest = try FileTransferHTTPServer.sha256Hex(of: temporary)
        let prefix = try FileTransferHTTPServer.sha256Hex(of: temporary, byteCount: 7)
        let now = Date()
        let entry = FileTransferLedgerEntry(
            transferId: "transfer-1",
            fileName: "report.txt",
            mimeType: "text/plain",
            totalBytes: Int64(payload.count),
            sha256: digest,
            temporaryPath: temporary.path,
            destinationPath: destination.path,
            isFolderArchive: false,
            purpose: BrowserUploadPurpose.download.rawValue,
            browserRequestId: nil,
            ownerGeneration: "owner-1",
            confirmedOffset: 0,
            prefixSHA256: FileTransferHTTPServer.emptySHA256,
            state: .partial,
            terminalResult: nil,
            createdAt: now,
            updatedAt: now
        )

        let first = FileTransferLedger(url: ledgerURL)
        try first.begin(entry)
        try first.checkpoint(transferId: entry.transferId, offset: 7, prefixSHA256: prefix)

        let afterKill = try XCTUnwrap(FileTransferLedger(url: ledgerURL).entry(for: entry.transferId))
        XCTAssertEqual(afterKill.confirmedOffset, 7)
        XCTAssertEqual(afterKill.prefixSHA256, prefix)
        XCTAssertEqual(afterKill.state, .partial)

        let completing = FileTransferLedger(url: ledgerURL)
        try completing.checkpoint(transferId: entry.transferId, offset: Int64(payload.count), prefixSHA256: digest)
        try completing.markPublishing(transferId: entry.transferId)
        try completing.complete(transferId: entry.transferId)

        let afterLostACK = try XCTUnwrap(FileTransferLedger(url: ledgerURL).entry(for: entry.transferId))
        XCTAssertEqual(afterLostACK.state, .completed)
        XCTAssertEqual(afterLostACK.confirmedOffset, Int64(payload.count))
        XCTAssertEqual(afterLostACK.terminalResult, "201 Created")
    }

    func testLedgerRejectsMetadataMutationForExistingTransferId() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        defer { try? FileManager.default.removeItem(at: root) }
        let ledger = FileTransferLedger(url: root.appendingPathComponent("ledger.json"))
        let original = ledgerEntry(fileName: "first.txt")
        try ledger.begin(original)

        XCTAssertThrowsError(try ledger.begin(ledgerEntry(fileName: "second.txt")))
        XCTAssertEqual(ledger.entry(for: original.transferId)?.fileName, "first.txt")
    }

    func testOutgoingOfferAndRetainedSourceSurviveRecreation() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        defer { try? FileManager.default.removeItem(at: root) }
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        let original = root.appendingPathComponent("original.txt")
        try Data("durable outgoing source".utf8).write(to: original)
        let ledgerURL = root.appendingPathComponent("outgoing.json")
        let sources = root.appendingPathComponent("sources", isDirectory: true)
        let first = OutgoingFileOfferLedger(url: ledgerURL, sourceRoot: sources)
        let entry = try first.retain(
            fileURL: original,
            transferId: "outgoing-1",
            token: "token-1",
            fileName: "original.txt",
            mimeType: "text/plain",
            peerName: "Phone",
            peerId: "paired-phone"
        )
        _ = try first.bindStorageUpload(
            transferId: entry.transferId,
            requestId: "request-1",
            destinationDirectoryId: "directory-1"
        )
        try Data("changed original".utf8).write(to: original)
        try first.setPaused(transferId: entry.transferId, paused: true)

        let afterKill = try XCTUnwrap(
            OutgoingFileOfferLedger(url: ledgerURL, sourceRoot: sources).allEntries().first
        )
        XCTAssertEqual(afterKill.transferId, "outgoing-1")
        XCTAssertEqual(afterKill.peerId, "paired-phone")
        XCTAssertEqual(afterKill.userPaused, true)
        XCTAssertEqual(afterKill.token, "token-1")
        XCTAssertEqual(afterKill.kind, .storageUpload)
        XCTAssertEqual(afterKill.requestId, "request-1")
        XCTAssertEqual(afterKill.destinationDirectoryId, "directory-1")
        XCTAssertEqual(try Data(contentsOf: URL(fileURLWithPath: afterKill.retainedPath)), Data("durable outgoing source".utf8))

        OutgoingFileOfferLedger(url: ledgerURL, sourceRoot: sources).remove(transferId: afterKill.transferId)
        XCTAssertTrue(OutgoingFileOfferLedger(url: ledgerURL, sourceRoot: sources).allEntries().isEmpty)
        XCTAssertFalse(FileManager.default.fileExists(atPath: afterKill.retainedPath))
    }

    @MainActor
    func testClearHistoryRemovesFailedQueueSourcesWithoutDeletingOriginalOrPendingTransfers() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        defer { try? FileManager.default.removeItem(at: root) }
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        let original = root.appendingPathComponent("original.txt")
        try Data("original".utf8).write(to: original)
        let ledgerURL = root.appendingPathComponent("outgoing.json")
        let sourceRoot = root.appendingPathComponent("sources")
        let ledger = OutgoingFileOfferLedger(url: ledgerURL, sourceRoot: sourceRoot)
        let failed = try ledger.retain(fileURL: original, transferId: "failed", token: "failed-token", fileName: "file.txt", mimeType: "text/plain", peerName: "Phone", peerId: "peer")
        let waiting = try ledger.retain(fileURL: original, transferId: "waiting", token: "waiting-token", fileName: "file.txt", mimeType: "text/plain", peerName: "Phone", peerId: "peer")
        try ledger.setFailure(transferId: failed.transferId, error: "disk full")
        let suite = "FileHistoryClear.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let store = FileTransferStore(defaults: defaults)
        let server = FileTransferHTTPServer(
            store: store,
            storageSettings: FileStorageSettingsStore(defaults: defaults, defaultDirectoryURL: root),
            uploadLedger: FileTransferLedger(url: root.appendingPathComponent("incoming.json")),
            outgoingLedger: ledger,
            peerNameProvider: { "Phone" }
        )
        server.clearFinishedHistory()
        XCTAssertEqual(store.items.map(\.id), [waiting.transferId])
        XCTAssertEqual(ledger.allEntries().map(\.transferId), [waiting.transferId])
        XCTAssertFalse(FileManager.default.fileExists(atPath: failed.retainedPath))
        XCTAssertTrue(FileManager.default.fileExists(atPath: waiting.retainedPath))
        XCTAssertEqual(try String(contentsOf: original, encoding: .utf8), "original")
        XCTAssertEqual(OutgoingFileOfferLedger(url: ledgerURL, sourceRoot: sourceRoot).allEntries().map(\.transferId), [waiting.transferId])
        XCTAssertEqual(FileTransferStore(defaults: defaults).items.map(\.id), [waiting.transferId])
        XCTAssertEqual(server.pendingOfferMessages(peerId: "peer").count, 1)
    }

    @MainActor
    func testPendingOffersRespectPairAndPersistedPauseAndCancel() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        defer { try? FileManager.default.removeItem(at: root) }
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        let file = root.appendingPathComponent("queued.txt")
        try Data("offline copy".utf8).write(to: file)
        let ledger = OutgoingFileOfferLedger(url: root.appendingPathComponent("outgoing.json"), sourceRoot: root.appendingPathComponent("sources"))
        let entry = try ledger.retain(fileURL: file, transferId: "queued", token: "token", fileName: "queued.txt", mimeType: "text/plain", peerName: "Phone", peerId: "peer")
        try ledger.setPaused(transferId: entry.transferId, paused: true)
        let suite = "FileTransferQueue.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let store = FileTransferStore(defaults: defaults)
        let server = FileTransferHTTPServer(
            store: store,
            storageSettings: FileStorageSettingsStore(defaults: defaults, defaultDirectoryURL: root),
            uploadLedger: FileTransferLedger(url: root.appendingPathComponent("incoming.json")),
            outgoingLedger: ledger,
            peerNameProvider: { "Phone" }
        )
        XCTAssertEqual(store.items.first?.state, .paused)
        XCTAssertEqual(store.queuedBytes, entry.sizeBytes)
        XCTAssertTrue(server.pendingOfferMessages(peerId: "peer").isEmpty)
        await server.resume(transferId: entry.transferId)
        XCTAssertTrue(server.pendingOfferMessages(peerId: "different-peer").isEmpty)
        XCTAssertEqual(server.pendingOfferMessages(peerId: "peer").count, 1)
        server.applyResult(transferId: entry.transferId, success: false, error: "Disk full")
        XCTAssertTrue(server.pendingOfferMessages(peerId: "peer").isEmpty)
        XCTAssertEqual(store.items.first?.state, .failed)
        XCTAssertTrue(FileManager.default.fileExists(atPath: entry.retainedPath))
        let restoredLedger = OutgoingFileOfferLedger(url: root.appendingPathComponent("outgoing.json"), sourceRoot: root.appendingPathComponent("sources"))
        XCTAssertEqual(restoredLedger.allEntries().first?.failure, "Disk full")
        await server.resume(transferId: entry.transferId)
        await Task.yield()
        let retried = try XCTUnwrap(ledger.allEntries().first)
        XCTAssertNotEqual(retried.transferId, entry.transferId)
        XCTAssertEqual(store.items.first(where: { $0.id == retried.transferId })?.state, .waiting)
        XCTAssertEqual(server.pendingOfferMessages(peerId: "peer").count, 1)
        server.applyResult(transferId: retried.transferId, success: false, error: "Disk full")
        server.cancel(transferId: retried.transferId)
        await Task.yield()
        XCTAssertTrue(server.pendingOfferMessages(peerId: "peer").isEmpty)
        XCTAssertFalse(FileManager.default.fileExists(atPath: entry.retainedPath))
        XCTAssertEqual(store.queuedBytes, 0)
        XCTAssertEqual(store.items.first?.state, .cancelled)
    }

    func testCopyCancellationDoesNotPublishSnapshotOrLeaveTemporarySource() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        defer { try? FileManager.default.removeItem(at: root) }
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        let file = root.appendingPathComponent("large.bin")
        try Data(repeating: 42, count: 3 * 1024 * 1024).write(to: file)
        let sources = root.appendingPathComponent("sources")
        let ledger = OutgoingFileOfferLedger(url: root.appendingPathComponent("outgoing.json"), sourceRoot: sources)
        var checks = 0
        XCTAssertThrowsError(try ledger.retain(fileURL: file, transferId: "cancelled", token: "token", fileName: "large.bin", mimeType: "application/octet-stream", peerName: "Phone", checkCancelled: {
            checks += 1
            if checks >= 3 { throw CancellationError() }
        }))
        XCTAssertTrue(ledger.allEntries().isEmpty)
        XCTAssertFalse(FileManager.default.fileExists(atPath: sources.appendingPathComponent("cancelled").path))
    }

    @MainActor
    func testPublishingWindowRecoversAlreadyMovedFileBeforeAck() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        defer { try? FileManager.default.removeItem(at: root) }
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        let payload = Data("published before ack".utf8)
        let destination = root.appendingPathComponent("published.txt")
        try payload.write(to: destination)
        let digest = try FileTransferHTTPServer.sha256Hex(of: destination)
        let ledger = FileTransferLedger(url: root.appendingPathComponent("incoming.json"))
        let now = Date()
        let entry = FileTransferLedgerEntry(
            transferId: "publishing-1",
            fileName: "published.txt",
            mimeType: "text/plain",
            totalBytes: Int64(payload.count),
            sha256: digest,
            temporaryPath: root.appendingPathComponent(".publishing-1.skeinpart").path,
            destinationPath: destination.path,
            isFolderArchive: false,
            purpose: BrowserUploadPurpose.download.rawValue,
            browserRequestId: nil,
            ownerGeneration: "owner-1",
            confirmedOffset: 0,
            prefixSHA256: FileTransferHTTPServer.emptySHA256,
            state: .partial,
            terminalResult: nil,
            createdAt: now,
            updatedAt: now
        )
        try ledger.begin(entry)
        try ledger.checkpoint(transferId: entry.transferId, offset: entry.totalBytes, prefixSHA256: digest)
        try ledger.markPublishing(transferId: entry.transferId)
        let suiteName = "FileTransferResumeTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suiteName))
        defer { defaults.removePersistentDomain(forName: suiteName) }

        _ = FileTransferHTTPServer(
            store: FileTransferStore(defaults: defaults),
            storageSettings: FileStorageSettingsStore(defaults: defaults, defaultDirectoryURL: root),
            uploadLedger: ledger,
            outgoingLedger: OutgoingFileOfferLedger(
                url: root.appendingPathComponent("outgoing.json"),
                sourceRoot: root.appendingPathComponent("sources", isDirectory: true)
            ),
            peerNameProvider: { "Phone" }
        )

        let recovered = try XCTUnwrap(FileTransferLedger(url: root.appendingPathComponent("incoming.json"))
            .entry(for: entry.transferId))
        XCTAssertEqual(recovered.state, .completed)
        XCTAssertEqual(recovered.terminalResult, "201 Created")
        XCTAssertEqual(try Data(contentsOf: destination), payload)
    }

    func testTransferIdReservationAdmitsExactlyOneConcurrentOwner() {
        let reservations = UploadReservationTable()
        let acceptedLock = NSLock()
        var accepted: [UUID] = []
        let group = DispatchGroup()
        let queue = DispatchQueue(label: "FileTransferResumeTests.reservations", attributes: .concurrent)

        for _ in 0..<64 {
            group.enter()
            queue.async {
                if let owner = reservations.reserve("transfer-1") {
                    acceptedLock.withLock { accepted.append(owner) }
                }
                group.leave()
            }
        }
        XCTAssertEqual(group.wait(timeout: .now() + 2), .success)
        XCTAssertEqual(accepted.count, 1)

        let firstOwner = try! XCTUnwrap(accepted.first)
        reservations.release("transfer-1", owner: UUID())
        XCTAssertNil(reservations.reserve("transfer-1"), "A stale generation must not release the active writer")
        reservations.release("transfer-1", owner: firstOwner)
        XCTAssertNotNil(reservations.reserve("transfer-1"))
    }

    func testParsesOnlyOpenEndedByteRange() {
        XCTAssertEqual(FileTransferHTTPServer.rangeStart("bytes=1048576-"), 1_048_576)
        XCTAssertNil(FileTransferHTTPServer.rangeStart("bytes=0-99"))
        XCTAssertNil(FileTransferHTTPServer.rangeStart("items=1-"))
        XCTAssertNil(FileTransferHTTPServer.rangeStart("bytes=-"))
    }

    func testSHA256ValidatesReconstructedFile() throws {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: url) }
        try Data("Skein Link resume".utf8).write(to: url)

        let digest = try FileTransferHTTPServer.sha256Hex(of: url)

        XCTAssertEqual(digest, "1c30b3ee7c296917625e9d1369a02af92cfde82d3ae761e4b129631429ffa41d")
        XCTAssertTrue(FileTransferHTTPServer.isSHA256(digest))
        XCTAssertFalse(FileTransferHTTPServer.isSHA256("not-a-digest"))

        let prefixDigest = try FileTransferHTTPServer.sha256Hex(of: url, byteCount: 5)
        XCTAssertEqual(prefixDigest, "9b1dd2c28033f34616882fa6ab31937f1de6d570cbbb680c5657e646f461ec89")
        XCTAssertEqual(try FileTransferHTTPServer.sha256Hex(of: url, byteCount: 0), FileTransferHTTPServer.emptySHA256)
    }

    func testZipValidatorRejectsTraversalSymlinkAndCompressionBomb() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        defer { try? FileManager.default.removeItem(at: root) }
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)

        let safeFile = root.appendingPathComponent("safe.txt")
        try Data("safe".utf8).write(to: safeFile)
        let traversal = root.appendingPathComponent("traversal.zip")
        try createZip(traversal, currentDirectory: root, arguments: ["safe.txt"])
        var traversalData = try Data(contentsOf: traversal)
        let safeName = Data("safe.txt".utf8)
        let unsafeName = Data("../x.txt".utf8)
        var searchStart = traversalData.startIndex
        while let range = traversalData.range(of: safeName, in: searchStart..<traversalData.endIndex) {
            traversalData.replaceSubrange(range, with: unsafeName)
            searchStart = range.lowerBound + unsafeName.count
        }
        try traversalData.write(to: traversal)
        XCTAssertThrowsError(try SafeZipArchive.validate(traversal))

        let symlink = root.appendingPathComponent("link")
        try FileManager.default.createSymbolicLink(at: symlink, withDestinationURL: safeFile)
        let symlinkArchive = root.appendingPathComponent("symlink.zip")
        try createZip(symlinkArchive, currentDirectory: root, arguments: ["-y", "link"])
        XCTAssertThrowsError(try SafeZipArchive.validate(symlinkArchive))

        let zeros = root.appendingPathComponent("zeros.bin")
        try Data(repeating: 0, count: 1024 * 1024).write(to: zeros)
        let bomb = root.appendingPathComponent("bomb.zip")
        try createZip(bomb, currentDirectory: root, arguments: ["-9", "zeros.bin"])
        XCTAssertThrowsError(
            try SafeZipArchive.validate(bomb, limits: ZipArchiveLimits(maximumCompressionRatio: 100))
        )
    }

    func testArchiveExtractionTimeoutLeavesNoPublishedDestination() throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        defer { try? FileManager.default.removeItem(at: root) }
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        try Data("safe".utf8).write(to: root.appendingPathComponent("safe.txt"))
        let archive = root.appendingPathComponent("timeout.zip")
        let destination = root.appendingPathComponent("published", isDirectory: true)
        try createZip(archive, currentDirectory: root, arguments: ["safe.txt"])

        XCTAssertThrowsError(try FileTransferHTTPServer.extractFolderArchive(archive, to: destination, timeout: 0))
        XCTAssertFalse(FileManager.default.fileExists(atPath: destination.path))
    }

    private func createZip(_ archive: URL, currentDirectory: URL, arguments: [String]) throws {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/zip")
        process.currentDirectoryURL = currentDirectory
        process.arguments = ["-q", archive.path] + arguments
        try process.run()
        process.waitUntilExit()
        XCTAssertEqual(process.terminationStatus, 0)
    }

    private func ledgerEntry(fileName: String) -> FileTransferLedgerEntry {
        let now = Date()
        return FileTransferLedgerEntry(
            transferId: "transfer-immutable",
            fileName: fileName,
            mimeType: "text/plain",
            totalBytes: 0,
            sha256: FileTransferHTTPServer.emptySHA256,
            temporaryPath: "/tmp/.transfer-immutable.skeinpart",
            destinationPath: "/tmp/first.txt",
            isFolderArchive: false,
            purpose: BrowserUploadPurpose.download.rawValue,
            browserRequestId: nil,
            ownerGeneration: "owner",
            confirmedOffset: 0,
            prefixSHA256: FileTransferHTTPServer.emptySHA256,
            state: .partial,
            terminalResult: nil,
            createdAt: now,
            updatedAt: now
        )
    }
}
