import AppKit
import Combine
import XCTest
@testable import SkeinLinkMac

@MainActor
final class FileBrowserStoreTests: XCTestCase {
    func testPhotoRefreshInvalidatesCacheRejectsLateThumbnailsAndAddsNewPhotos() throws {
        let store = FileBrowserStore()
        let old = media(id: "old", name: "old.jpg", mime: "image/jpeg", takenAt: 1)
        let added = media(id: "new", name: "new.jpg", mime: "image/jpeg", takenAt: 2)
        openLibrary(in: store, entries: [old])
        let cell = store.thumbnail(for: old.entryId)
        guard case let .storageThumbnailRequest(thumbnailID, entryID, _) = store.thumbnailRequest(for: old) else {
            return XCTFail("Expected thumbnail request")
        }
        let thumbnail = Message.storageThumbnailResult(
            requestId: thumbnailID, entryId: entryID, imageData: try thumbnailPNG(), mimeType: "image/png", error: nil
        )
        store.applyThumbnail(thumbnail)
        XCTAssertNotNil(cell.image)
        guard case let .storageListRequest(requestID, directoryID, offset, _, _) = store.refreshPhotoSectionRequest() else {
            return XCTFail("Expected fresh photo list")
        }
        XCTAssertEqual(directoryID, "media:all")
        XCTAssertEqual(offset, 0)
        XCTAssertNil(store.refreshPhotoSectionRequest(), "Repeated click must not replace the active request")
        XCTAssertNil(cell.image)
        XCTAssertTrue(store.thumbnails.isEmpty)
        store.applyThumbnail(thumbnail)
        XCTAssertNil(cell.image, "A late response must not repopulate invalidated cache")
        store.apply(.storageListResponse(
            requestId: requestID, directoryId: directoryID, parentDirectoryId: "", directoryName: "Photos",
            offset: 0, totalCount: 2, entries: [added, old], error: nil
        ))
        XCTAssertEqual(store.filteredEntries.map(\.entryId), [added.entryId, old.entryId])
        XCTAssertNotNil(store.thumbnailRequest(for: old))
        XCTAssertFalse(store.isLoading)
    }

    func testPhotoRefreshFromFilesReturnsToMediaRoot() {
        let store = FileBrowserStore()
        openLibrary(in: store, entries: [])
        guard case let .storageListRequest(id, _, _, _, _) = store.filesSectionRequest() else {
            return XCTFail("Expected files root")
        }
        store.apply(.storageListResponse(
            requestId: id, directoryId: "", parentDirectoryId: "", directoryName: "Storage", offset: 0,
            totalCount: 1, entries: [entry(id: "media:all", name: "Photos", directory: true)], error: nil
        ))
        guard case let .storageListRequest(_, directoryID, _, _, _) = store.refreshPhotoSectionRequest() else {
            return XCTFail("Expected media root")
        }
        XCTAssertEqual(directoryID, "media:all")
    }

    func testFileBrowserViewModeDefaultsToListAndRestoresPersistedMode() {
        XCTAssertEqual(FileBrowserViewMode.defaultValue, .list)
        XCTAssertEqual(FileBrowserViewMode.mediaDefaultValue, .largeIcons)
        XCTAssertEqual(FileBrowserViewMode.resolve("smallIcons"), .smallIcons)
        XCTAssertEqual(FileBrowserViewMode.resolve("unknown"), .list)
    }

    func testAppliesOnlyMatchingListResponseAndNavigatesBack() {
        let store = FileBrowserStore()
        let request = store.initialRequest()
        guard case let .storageListRequest(requestID, _, _, _, _) = request else {
            return XCTFail("Expected storage list request")
        }
        let volume = entry(id: "volume", name: "Internal storage", directory: true)
        store.apply(
            .storageListResponse(
                requestId: "stale",
                directoryId: "",
                parentDirectoryId: "",
                directoryName: "Storage",
                offset: 0,
                totalCount: 1,
                entries: [volume],
                error: nil
            )
        )
        XCTAssertTrue(store.entries.isEmpty)

        store.apply(
            .storageListResponse(
                requestId: requestID,
                directoryId: "",
                parentDirectoryId: "",
                directoryName: "Storage",
                offset: 0,
                totalCount: 1,
                entries: [volume],
                error: nil
            )
        )
        XCTAssertEqual(store.entries, [volume])

        guard case let .storageListRequest(childRequestID, _, _, _, _) = store.openRequest(volume) else {
            return XCTFail("Expected child request")
        }
        store.apply(
            .storageListResponse(
                requestId: childRequestID,
                directoryId: volume.entryId,
                parentDirectoryId: "",
                directoryName: volume.name,
                offset: 0,
                totalCount: 0,
                entries: [],
                error: nil
            )
        )
        XCTAssertTrue(store.canGoBack)
        XCTAssertEqual(store.currentLocation.id, volume.entryId)
        XCTAssertNotNil(store.backRequest())
    }

    func testPermissionErrorIsPresentedAndDownloadIsCorrelated() {
        let store = FileBrowserStore()
        guard case let .storageListRequest(requestID, _, _, _, _) = store.initialRequest() else {
            return XCTFail("Expected request")
        }
        store.apply(
            .storageListResponse(
                requestId: requestID,
                directoryId: "",
                parentDirectoryId: "",
                directoryName: "",
                offset: 0,
                totalCount: 0,
                entries: [],
                error: "permission_required"
            )
        )
        XCTAssertNotNil(store.error)
        guard case let .storageListRequest(_, recoveryDirectoryID, _, _, _) = store.recoveryRequest() else {
            return XCTFail("Expected recovery request")
        }
        XCTAssertEqual(recoveryDirectoryID, "")
        XCTAssertFalse(store.canGoBack)

        let file = entry(id: "file", name: "report.pdf", directory: false)
        guard let download = store.beginDownload(file) else {
            return XCTFail("Expected download request")
        }
        store.applyDownloadResult(
            .storageDownloadResult(
                requestId: "stale",
                transferId: download.transferID,
                success: false,
                error: "ignored"
            )
        )
        XCTAssertEqual(store.activeDownloadTransferID, download.transferID)
        store.applyDownloadResult(
            .storageDownloadResult(
                requestId: download.requestID,
                transferId: download.transferID,
                success: false,
                error: "access_denied"
            )
        )
        XCTAssertNil(store.activeDownloadTransferID)
        XCTAssertNotNil(store.error)
    }

    func testDirectoryCanStartOneCorrelatedDownload() {
        let store = FileBrowserStore()
        let folder = entry(id: "folder", name: "Camera", directory: true)

        guard let download = store.beginDownload(folder) else {
            return XCTFail("Expected folder download request")
        }
        guard case let .storageDownloadRequest(requestID, transferID, entryID, previewOnly, silent) = download.message else {
            return XCTFail("Expected storage download request")
        }
        XCTAssertEqual(requestID, download.requestID)
        XCTAssertEqual(transferID, download.transferID)
        XCTAssertEqual(entryID, folder.entryId)
        XCTAssertFalse(previewOnly)
        XCTAssertFalse(silent)
    }

    func testMutationFailureOnlyUnlocksMatchingRequest() {
        let store = FileBrowserStore()
        let file = entry(id: "file", name: "report.pdf", directory: false)
        applyRoot(store, volume: file)
        store.select(file)
        guard case let .storageMutationRequest(requestID, _, _, _, _) = store.renameRequest(to: "renamed.pdf") else {
            return XCTFail("Expected rename request")
        }

        store.failMutation(requestID: "stale", "ignored")
        XCTAssertTrue(store.isMutating)
        store.failMutation(requestID: requestID, "timed out")
        XCTAssertFalse(store.isMutating)
        XCTAssertEqual(store.error, "timed out")
    }

    func testRowClickUsesModifiersFromMouseDownEvent() throws {
        var receivedModifiers: NSEvent.ModifierFlags = []
        let view = FileBrowserRowClickView.ClickView(
            onClick: { receivedModifiers = $0 },
            onPreview: {}
        )
        let event = try XCTUnwrap(
            NSEvent.mouseEvent(
                with: .leftMouseDown,
                location: .zero,
                modifierFlags: [.command],
                timestamp: 0,
                windowNumber: 0,
                context: nil,
                eventNumber: 1,
                clickCount: 1,
                pressure: 0
            )
        )

        view.mouseDown(with: event)

        XCTAssertTrue(receivedModifiers.contains(.command))
    }

    func testRowDoubleClickUsesDedicatedAction() throws {
        var singleClickCount = 0
        var doubleClickCount = 0
        let view = FileBrowserRowClickView.ClickView(
            onClick: { _ in singleClickCount += 1 },
            onDoubleClick: { doubleClickCount += 1 },
            onPreview: {}
        )
        let event = try XCTUnwrap(
            NSEvent.mouseEvent(
                with: .leftMouseDown,
                location: .zero,
                modifierFlags: [],
                timestamp: 0,
                windowNumber: 0,
                context: nil,
                eventNumber: 1,
                clickCount: 2,
                pressure: 0
            )
        )

        view.mouseDown(with: event)

        XCTAssertEqual(singleClickCount, 0)
        XCTAssertEqual(doubleClickCount, 1)
    }

    func testFolderArchiveIsExpandedIntoOrdinaryFolder() throws {
        let fileManager = FileManager.default
        let root = fileManager.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        let source = root.appendingPathComponent("source", isDirectory: true)
        let nested = source.appendingPathComponent("nested", isDirectory: true)
        let archive = root.appendingPathComponent("folder.zip")
        let destination = root.appendingPathComponent("Downloaded folder", isDirectory: true)
        defer { try? fileManager.removeItem(at: root) }
        try fileManager.createDirectory(at: nested, withIntermediateDirectories: true)
        try Data("hello".utf8).write(to: nested.appendingPathComponent("note.txt"))

        let zip = Process()
        zip.executableURL = URL(fileURLWithPath: "/usr/bin/zip")
        zip.currentDirectoryURL = source
        zip.arguments = ["-q", "-r", archive.path, "."]
        try zip.run()
        zip.waitUntilExit()
        XCTAssertEqual(zip.terminationStatus, 0)

        try FileTransferHTTPServer.extractFolderArchive(archive, to: destination)

        XCTAssertEqual(
            try String(contentsOf: destination.appendingPathComponent("nested/note.txt"), encoding: .utf8),
            "hello"
        )
        XCTAssertFalse(fileManager.fileExists(atPath: archive.path))
    }

    func testNormalBrowsingLoadsFollowingPagesOnlyOnDemand() {
        let store = FileBrowserStore()
        guard case let .storageListRequest(requestID, _, _, limit, _) = store.initialRequest() else {
            return XCTFail("Expected request")
        }
        XCTAssertEqual(limit, 250)
        let firstPage = (0..<250).map { entry(id: "file-\($0)", name: "file-\($0).txt", directory: false) }
        XCTAssertNil(
            store.apply(
                .storageListResponse(
                    requestId: requestID,
                    directoryId: "",
                    parentDirectoryId: "",
                    directoryName: "Storage",
                    offset: 0,
                    totalCount: 251,
                    entries: firstPage,
                    error: nil
                )
            )
        )
        XCTAssertTrue(store.hasMore)
        XCTAssertFalse(store.isLoading)
        guard case let .storageListRequest(_, _, offset, nextLimit, _) = store.nextPageRequest() else {
            return XCTFail("Expected on-demand next page")
        }
        XCTAssertEqual(offset, 250)
        XCTAssertEqual(nextLimit, 250)
    }

    func testSearchAutomaticallyLoadsEveryRemainingPage() {
        let store = FileBrowserStore()
        guard case let .storageListRequest(requestID, _, _, _, _) = store.initialRequest() else {
            return XCTFail("Expected request")
        }
        store.searchQuery = "needle"
        let firstPage = (0..<250).map { entry(id: "file-\($0)", name: "file-\($0).txt", directory: false) }
        let target = entry(id: "target", name: "needle.pdf", directory: false)
        let next = store.apply(
            .storageListResponse(
                requestId: requestID,
                directoryId: "",
                parentDirectoryId: "",
                directoryName: "Storage",
                offset: 0,
                totalCount: 251,
                entries: firstPage,
                error: nil
            )
        )
        guard case let .storageListRequest(nextID, _, offset, _, _) = next else {
            return XCTFail("Expected automatic next page")
        }
        XCTAssertEqual(offset, 250)
        XCTAssertTrue(store.isLoading)
        XCTAssertNil(
            store.apply(
                .storageListResponse(
                    requestId: nextID,
                    directoryId: "",
                    parentDirectoryId: "",
                    directoryName: "Storage",
                    offset: 250,
                    totalCount: 251,
                    entries: [target],
                    error: nil
                )
            )
        )
        store.searchQuery = "needle"
        XCTAssertEqual(store.filteredEntries, [target])
        XCTAssertFalse(store.hasMore)
        XCTAssertFalse(store.isLoading)
    }

    func testPreviewIsCorrelatedAndRejectsDirectories() {
        let store = FileBrowserStore()
        XCTAssertNil(store.beginPreview(entry(id: "folder", name: "Folder", directory: true)))

        guard let preview = store.beginPreview(entry(id: "file", name: "report.pdf", directory: false)) else {
            return XCTFail("Expected preview request")
        }
        guard case let .storageDownloadRequest(_, _, _, previewOnly, silent) = preview.message else {
            return XCTFail("Expected storage download request")
        }
        XCTAssertTrue(previewOnly)
        XCTAssertFalse(silent)
        XCTAssertTrue(store.isPreviewLoading)
        store.applyDownloadResult(
            .storageDownloadResult(
                requestId: "stale",
                transferId: preview.transferID,
                success: false,
                error: "ignored"
            )
        )
        XCTAssertTrue(store.isPreviewLoading)
        XCTAssertTrue(store.completePreview(transferID: preview.transferID))
        XCTAssertFalse(store.isPreviewLoading)
    }

    func testSpaceInvokesRowPreview() throws {
        var previewCount = 0
        let view = FileBrowserRowClickView.ClickView(onClick: { _ in }, onPreview: { previewCount += 1 })
        let event = try XCTUnwrap(
            NSEvent.keyEvent(
                with: .keyDown,
                location: .zero,
                modifierFlags: [],
                timestamp: 0,
                windowNumber: 0,
                context: nil,
                characters: " ",
                charactersIgnoringModifiers: " ",
                isARepeat: false,
                keyCode: 49
            )
        )

        view.keyDown(with: event)

        XCTAssertEqual(previewCount, 1)
    }

    func testCurrentFolderDoesNotDuplicateAndForwardSurvivesBackNavigation() {
        let store = FileBrowserStore()
        let volume = entry(id: "volume", name: "Internal storage", directory: true)
        applyRoot(store, volume: volume)
        guard case let .storageListRequest(childID, _, _, _, _) = store.openRequest(volume) else {
            return XCTFail("Expected volume request")
        }
        store.apply(
            .storageListResponse(
                requestId: childID,
                directoryId: volume.entryId,
                parentDirectoryId: "",
                directoryName: volume.name,
                offset: 0,
                totalCount: 0,
                entries: [],
                error: nil
            )
        )
        XCTAssertNil(store.openRequest(volume))
        XCTAssertEqual(store.locations.map(\.name), [String(localized: "Storage"), "Internal storage"])

        guard case let .storageListRequest(backID, _, _, _, _) = store.backRequest() else {
            return XCTFail("Expected back request")
        }
        store.apply(
            .storageListResponse(
                requestId: backID,
                directoryId: "",
                parentDirectoryId: "",
                directoryName: "Storage",
                offset: 0,
                totalCount: 1,
                entries: [volume],
                error: nil
            )
        )
        XCTAssertTrue(store.canGoForward)
        XCTAssertNotNil(store.forwardRequest())
    }

    private func applyRoot(_ store: FileBrowserStore, volume: StorageEntry) {
        guard case let .storageListRequest(requestID, _, _, _, _) = store.initialRequest() else {
            return XCTFail("Expected root request")
        }
        store.apply(
            .storageListResponse(
                requestId: requestID,
                directoryId: "",
                parentDirectoryId: "",
                directoryName: "Storage",
                offset: 0,
                totalCount: 1,
                entries: [volume],
                error: nil
            )
        )
    }

    private func entry(id: String, name: String, directory: Bool) -> StorageEntry {
        StorageEntry(
            entryId: id,
            name: name,
            mimeType: directory ? "application/x-directory" : "application/pdf",
            sizeBytes: directory ? 0 : 42,
            modifiedAt: 1_700_000_000_000,
            isDirectory: directory
        )
    }

    func testMediaKindFiltersTheGridWithoutTouchingTheProtocol() {
        let store = FileBrowserStore()
        openLibrary(
            in: store,
            entries: [
                media(id: "a", name: "shot.jpg", mime: "image/jpeg", takenAt: 300),
                media(id: "b", name: "clip.mp4", mime: "video/mp4", takenAt: 200),
                entry(id: "media:albums", name: "Albums", directory: true),
            ]
        )

        XCTAssertTrue(store.isMediaDirectory)
        store.mediaKind = .photos
        XCTAssertEqual(store.filteredEntries.map(\.name), ["shot.jpg"])
        store.mediaKind = .videos
        XCTAssertEqual(store.filteredEntries.map(\.name), ["clip.mp4"])
    }

    func testPhotoShortcutWaitsForRootThenOpensMediaRoot() {
        let store = FileBrowserStore()
        guard case let .storageListRequest(rootRequestID, directoryID, _, _, _) = store.photoSectionRequest() else {
            return XCTFail("Expected root request")
        }
        XCTAssertEqual(directoryID, "")
        let library = entry(id: "media:all", name: "Photos & Videos", directory: true)
        let followUp = store.apply(
            .storageListResponse(
                requestId: rootRequestID,
                directoryId: "",
                parentDirectoryId: "",
                directoryName: "Storage",
                offset: 0,
                totalCount: 1,
                entries: [library],
                error: nil
            )
        )
        guard case let .storageListRequest(_, requestedDirectory, _, _, _) = followUp else {
            return XCTFail("Expected media request")
        }
        XCTAssertEqual(requestedDirectory, "media:all")
    }

    func testFilesSectionResetsMediaFilterAndRequestsRoot() {
        let store = FileBrowserStore()
        openLibrary(
            in: store,
            entries: [media(id: "clip", name: "clip.mp4", mime: "video/mp4", takenAt: 100)]
        )
        store.mediaKind = .videos

        guard case let .storageListRequest(_, directoryID, _, _, _) = store.filesSectionRequest() else {
            return XCTFail("Expected root request")
        }

        XCTAssertEqual(directoryID, "")
        XCTAssertEqual(store.mediaKind, .all)
    }

    func testReturningToMediaSidebarRestoresSelectedAlbumsNode() {
        let store = FileBrowserStore()
        let volume = entry(id: "volume", name: "Internal storage", directory: true)
        let library = entry(id: "media:all", name: "Photos & Videos", directory: true)
        let albums = entry(id: "media:albums", name: "Albums", directory: true)

        guard case let .storageListRequest(rootID, _, _, _, _) = store.initialRequest() else {
            return XCTFail("Expected root request")
        }
        store.apply(
            .storageListResponse(
                requestId: rootID,
                directoryId: "",
                parentDirectoryId: "",
                directoryName: "Storage",
                offset: 0,
                totalCount: 2,
                entries: [volume, library],
                error: nil
            )
        )

        guard case let .storageListRequest(mediaID, _, _, _, _) = store.sidebarRequest(library) else {
            return XCTFail("Expected media request")
        }
        store.apply(
            .storageListResponse(
                requestId: mediaID,
                directoryId: library.entryId,
                parentDirectoryId: "",
                directoryName: library.name,
                offset: 0,
                totalCount: 1,
                entries: [albums],
                error: nil
            )
        )
        guard case let .storageListRequest(albumsID, _, _, _, _) = store.selectMediaKindRequest(.albums) else {
            return XCTFail("Expected albums request")
        }
        store.apply(
            .storageListResponse(
                requestId: albumsID,
                directoryId: albums.entryId,
                parentDirectoryId: library.entryId,
                directoryName: albums.name,
                offset: 0,
                totalCount: 0,
                entries: [],
                error: nil
            )
        )

        guard case let .storageListRequest(volumeID, _, _, _, _) = store.sidebarRequest(volume) else {
            return XCTFail("Expected volume request")
        }
        store.apply(
            .storageListResponse(
                requestId: volumeID,
                directoryId: volume.entryId,
                parentDirectoryId: "",
                directoryName: volume.name,
                offset: 0,
                totalCount: 0,
                entries: [],
                error: nil
            )
        )

        guard case let .storageListRequest(returnID, _, _, _, _) = store.sidebarRequest(library) else {
            return XCTFail("Expected media return request")
        }
        let followUp = store.apply(
            .storageListResponse(
                requestId: returnID,
                directoryId: library.entryId,
                parentDirectoryId: "",
                directoryName: library.name,
                offset: 0,
                totalCount: 1,
                entries: [albums],
                error: nil
            )
        )

        guard case let .storageListRequest(_, directoryID, _, _, _) = followUp else {
            return XCTFail("Expected albums restore request")
        }
        XCTAssertEqual(directoryID, albums.entryId)
        XCTAssertEqual(store.selectedMediaKind, .albums)
    }

    func testSidebarPreloadDoesNotReplaceVisibleGallery() {
        let store = FileBrowserStore()
        let volume = entry(id: "volume", name: "Internal storage", directory: true)
        let library = entry(id: "media:all", name: "Photos & Videos", directory: true)
        guard case let .storageListRequest(rootID, _, _, _, _) = store.initialRequest() else {
            return XCTFail("Expected root request")
        }
        XCTAssertNil(
            store.apply(
                .storageListResponse(
                    requestId: rootID,
                    directoryId: "",
                    parentDirectoryId: "",
                    directoryName: "Storage",
                    offset: 0,
                    totalCount: 2,
                    entries: [volume, library],
                    error: nil
                )
            )
        )
        guard case let .storageListRequest(sidebarID, _, _, _, _) = store.sidebarPreloadRequest(),
              case let .storageListRequest(mediaID, _, _, _, _) = store.photoSectionRequest() else {
            return XCTFail("Expected independent requests")
        }
        let photo = media(id: "shot", name: "shot.jpg", mime: "image/jpeg", takenAt: 5)
        store.apply(
            .storageListResponse(
                requestId: mediaID,
                directoryId: "media:all",
                parentDirectoryId: "",
                directoryName: "Photos & Videos",
                offset: 0,
                totalCount: 1,
                entries: [photo],
                error: nil
            )
        )
        let downloads = entry(id: "downloads", name: "Download", directory: true)
        store.apply(
            .storageListResponse(
                requestId: sidebarID,
                directoryId: volume.entryId,
                parentDirectoryId: "",
                directoryName: volume.name,
                offset: 0,
                totalCount: 1,
                entries: [downloads],
                error: nil
            )
        )

        XCTAssertEqual(store.entries, [photo])
        XCTAssertEqual(store.shortcutEntries, [downloads])
    }

    func testLibrarySortsNewestFirstRegardlessOfTheColumnSort() {
        let store = FileBrowserStore()
        openLibrary(
            in: store,
            entries: [
                media(id: "old", name: "a.jpg", mime: "image/jpeg", takenAt: 100),
                media(id: "new", name: "z.jpg", mime: "image/jpeg", takenAt: 900),
            ]
        )

        XCTAssertEqual(store.filteredEntries.map(\.name), ["z.jpg", "a.jpg"])
    }

    func testThumbnailQueueLoadsMoreThanTheConcurrentRequestLimitWithoutDroppingCells() throws {
        let store = FileBrowserStore()
        let photos = (0..<70).map { media(id: "photo-\($0)", name: "\($0).jpg", mime: "image/jpeg", takenAt: 1) }
        var requests = photos.compactMap { store.thumbnailRequest(for: $0) }
        XCTAssertEqual(requests.count, 8)
        let bitmap = try XCTUnwrap(NSBitmapImageRep(
            bitmapDataPlanes: nil, pixelsWide: 1, pixelsHigh: 1,
            bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true,
            isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 4, bitsPerPixel: 32
        ))
        bitmap.setColor(.blue, atX: 0, y: 0)
        let bytes = try XCTUnwrap(bitmap.representation(using: .png, properties: [:]))
        var completed: Set<String> = []
        while !requests.isEmpty {
            guard case let .storageThumbnailRequest(requestID, entryID, _) = requests.removeFirst() else {
                return XCTFail("Expected thumbnail request")
            }
            XCTAssertTrue(completed.insert(entryID).inserted)
            if let next = store.applyThumbnail(.storageThumbnailResult(
                requestId: requestID, entryId: entryID, imageData: bytes, mimeType: "image/png", error: nil
            )) { requests.append(next) }
            XCTAssertLessThanOrEqual(requests.count, 8)
        }
        XCTAssertEqual(completed.count, photos.count)
        XCTAssertEqual(store.thumbnails.count, photos.count)
        XCTAssertNil(store.thumbnailRequest(for: photos[0]))
    }

    func testThumbnailFailuresReleaseSlotsAndIgnoreLateTimeoutsAndMismatchedResponses() {
        let store = FileBrowserStore()
        let photos = (0..<10).map { media(id: "photo-\($0)", name: "\($0).jpg", mime: "image/jpeg", takenAt: 1) }
        let active = photos.compactMap { store.thumbnailRequest(for: $0) }
        XCTAssertEqual(active.count, 8)
        XCTAssertNil(store.thumbnailRequest(for: photos[0]))
        XCTAssertNil(store.thumbnailRequest(for: photos[8]))
        guard case let .storageThumbnailRequest(requestID, entryID, _) = active[0] else {
            return XCTFail("Expected request")
        }
        XCTAssertNil(store.applyThumbnail(.storageThumbnailResult(
            requestId: requestID, entryId: "wrong-id", imageData: Data(), mimeType: "image/jpeg", error: nil
        )))
        guard case let .storageThumbnailRequest(_, nextID, _) = store.applyThumbnail(.storageThumbnailResult(
            requestId: requestID, entryId: entryID, imageData: Data(), mimeType: "image/jpeg", error: "preview_unavailable"
        )) else { return XCTFail("Failed result must advance the queue") }
        XCTAssertEqual(nextID, photos[8].entryId)
        XCTAssertNil(store.failThumbnail(requestID: requestID))
        guard case let .storageThumbnailRequest(secondID, _, _) = active[1],
              case let .storageThumbnailRequest(_, finalID, _) = store.failThumbnail(requestID: secondID) else {
            return XCTFail("Timeout must advance the queue")
        }
        XCTAssertEqual(finalID, photos[9].entryId)
    }

    func testNavigationDiscardsQueuedThumbnailsAndStaleResults() {
        let store = FileBrowserStore()
        let photos = (0..<40).map { media(id: "photo-\($0)", name: "\($0).jpg", mime: "image/jpeg", takenAt: 1) }
        let active = photos.compactMap { store.thumbnailRequest(for: $0) }
        _ = store.initialRequest()
        for request in active {
            guard case let .storageThumbnailRequest(requestID, entryID, _) = request else { continue }
            XCTAssertNil(store.failThumbnail(requestID: requestID))
            XCTAssertNil(store.applyThumbnail(.storageThumbnailResult(
                requestId: requestID, entryId: entryID, imageData: Data(), mimeType: "image/jpeg", error: nil
            )))
        }
        XCTAssertNotNil(store.thumbnailRequest(for: photos[0]))
        XCTAssertNotNil(store.thumbnailRequest(for: photos[8]))
    }

    func testThumbnailArrivalPublishesOnlyItsCellAndKeepsTheFolderUnchanged() throws {
        let store = FileBrowserStore()
        let photo = media(id: "photo", name: "photo.png", mime: "image/png", takenAt: 1)
        openLibrary(in: store, entries: [photo])
        let cell = store.thumbnail(for: photo.entryId)
        let other = store.thumbnail(for: "other")
        XCTAssertTrue(cell === store.thumbnail(for: photo.entryId))
        var folderUpdates = 0
        var cellUpdates = 0
        var otherUpdates = 0
        let subscriptions = [
            store.objectWillChange.sink { folderUpdates += 1 },
            cell.objectWillChange.sink { cellUpdates += 1 },
            other.objectWillChange.sink { otherUpdates += 1 }
        ]
        guard case let .storageThumbnailRequest(id, entryID, _) = store.thumbnailRequest(for: photo) else {
            return XCTFail("Expected request")
        }
        store.applyThumbnail(.storageThumbnailResult(
            requestId: id, entryId: entryID, imageData: try thumbnailPNG(), mimeType: "image/png", error: nil
        ))
        XCTAssertEqual(folderUpdates, 0, "An image must not rebuild the grid or its date groups")
        XCTAssertEqual(cellUpdates, 1)
        XCTAssertEqual(otherUpdates, 0)
        XCTAssertNotNil(cell.image)
        XCTAssertEqual(store.filteredEntries.map(\.entryId), [photo.entryId])
        withExtendedLifetime(subscriptions) {}
    }

    func testVisibleThumbnailSurvivesCacheEvictionAndMutationInvalidatesIt() throws {
        let store = FileBrowserStore()
        let photos = (0..<90).map { media(id: "photo-\($0)", name: "\($0).png", mime: "image/png", takenAt: 1) }
        openLibrary(in: store, entries: photos)
        let visible = store.thumbnail(for: photos[0].entryId)
        let bytes = try thumbnailPNG()
        for photo in photos {
            guard case let .storageThumbnailRequest(id, entryID, _) = store.thumbnailRequest(for: photo) else {
                return XCTFail("Expected request")
            }
            store.applyThumbnail(.storageThumbnailResult(
                requestId: id, entryId: entryID, imageData: bytes, mimeType: "image/png", error: nil
            ))
        }
        XCTAssertEqual(store.thumbnails.count, 80)
        XCTAssertNil(store.thumbnails[photos[0].entryId])
        XCTAssertNotNil(visible.image, "Eviction must not blank an on-screen cell")
        XCTAssertNil(store.thumbnailRequest(for: photos[0]), "Do not fetch an on-screen image twice")
        store.select(photos[0])
        guard case let .storageMutationRequest(id, _, _, _, _) = store.renameRequest(to: "new.png") else {
            return XCTFail("Expected rename")
        }
        _ = store.applyMutation(.storageMutationResult(requestId: id, success: true, error: nil))
        XCTAssertNil(visible.image)
        XCTAssertTrue(store.thumbnails.isEmpty)
        XCTAssertNotNil(store.thumbnailRequest(for: photos[0]))
    }

    func testReconnectRebuildsPhoneIndexAndResumesUnchangedVisibleCells() throws {
        let store = FileBrowserStore()
        let photos = (0..<80).map { media(id: "reconnect-\($0)", name: "\($0).jpg", mime: "image/jpeg", takenAt: 1) }
        openLibrary(in: store, entries: photos)
        let cells = photos.map { store.thumbnail(for: $0.entryId) }
        let bytes = try thumbnailPNG()
        for photo in photos.prefix(20) {
            guard case let .storageThumbnailRequest(id, entryID, _) = store.thumbnailRequest(for: photo) else {
                return XCTFail("Expected cached thumbnail request")
            }
            store.applyThumbnail(.storageThumbnailResult(requestId: id, entryId: entryID, imageData: bytes, mimeType: "image/png", error: nil))
        }
        let stale = try XCTUnwrap(store.thumbnailRequest(for: photos[20]))
        guard case let .storageListRequest(listID, directoryID, _, _, _) = store.thumbnailReconnectRequest() else {
            return XCTFail("Expected media-index refresh")
        }
        XCTAssertEqual(directoryID, "media:all")
        XCTAssertTrue(store.visibleThumbnailRequests().isEmpty)
        store.apply(.storageListResponse(requestId: listID, directoryId: directoryID, parentDirectoryId: "", directoryName: "Photos", offset: 0, totalCount: photos.count, entries: photos, error: nil))
        if case let .storageThumbnailRequest(id, entryID, _) = stale {
            XCTAssertNil(store.applyThumbnail(.storageThumbnailResult(requestId: id, entryId: entryID, imageData: bytes, mimeType: "image/png", error: nil)))
        }
        var requests = store.visibleThumbnailRequests()
        XCTAssertEqual(requests.count, 8)
        var completed = 0
        while !requests.isEmpty {
            guard case let .storageThumbnailRequest(id, entryID, _) = requests.removeFirst() else { return XCTFail("Expected request") }
            completed += 1
            if let next = store.applyThumbnail(.storageThumbnailResult(requestId: id, entryId: entryID, imageData: bytes, mimeType: "image/png", error: nil)) { requests.append(next) }
        }
        XCTAssertEqual(completed, 60)
        XCTAssertTrue(cells.allSatisfy { $0.image != nil })
        XCTAssertTrue(store.visibleThumbnailRequests().isEmpty)
    }

    func testMissingPhoneIndexRecoveryIsCorrelatedAndBounded() {
        let store = FileBrowserStore()
        let photo = media(id: "missing-index", name: "photo.jpg", mime: "image/jpeg", takenAt: 1)
        openLibrary(in: store, entries: [photo])
        guard case let .storageThumbnailRequest(id, entryID, _) = store.thumbnailRequest(for: photo) else { return XCTFail("Expected request") }
        XCTAssertNil(store.thumbnailRecoveryRequest(for: .storageThumbnailResult(requestId: "stale", entryId: entryID, imageData: Data(), mimeType: "image/jpeg", error: "entry_not_found")))
        guard case let .storageListRequest(listID, directoryID, _, _, _) = store.thumbnailRecoveryRequest(for: .storageThumbnailResult(requestId: id, entryId: entryID, imageData: Data(), mimeType: "image/jpeg", error: "entry_not_found")) else { return XCTFail("Expected recovery") }
        store.apply(.storageListResponse(requestId: listID, directoryId: directoryID, parentDirectoryId: "", directoryName: "Photos", offset: 0, totalCount: 1, entries: [photo], error: nil))
        guard case let .storageThumbnailRequest(retryID, _, _) = store.thumbnailRequest(for: photo) else { return XCTFail("Expected retry") }
        XCTAssertNil(store.thumbnailRecoveryRequest(for: .storageThumbnailResult(requestId: retryID, entryId: entryID, imageData: Data(), mimeType: "image/jpeg", error: "entry_not_found")))
    }

    private func thumbnailPNG() throws -> Data {
        let bitmap = try XCTUnwrap(NSBitmapImageRep(
            bitmapDataPlanes: nil, pixelsWide: 1, pixelsHigh: 1,
            bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true,
            isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 4, bitsPerPixel: 32
        ))
        bitmap.setColor(.blue, atX: 0, y: 0)
        return try XCTUnwrap(bitmap.representation(using: .png, properties: [:]))
    }

    private func openLibrary(in store: FileBrowserStore, entries: [StorageEntry]) {
        guard case let .storageListRequest(rootRequestID, _, _, _, _) = store.initialRequest() else {
            return XCTFail("Expected initial request")
        }
        let library = entry(id: "media:all", name: "Photos", directory: true)
        store.apply(
            .storageListResponse(
                requestId: rootRequestID,
                directoryId: "",
                parentDirectoryId: "",
                directoryName: "Storage",
                offset: 0,
                totalCount: 1,
                entries: [library],
                error: nil
            )
        )
        guard case let .storageListRequest(requestID, _, _, _, _) = store.openRequest(library) else {
            return XCTFail("Expected library request")
        }
        store.apply(
            .storageListResponse(
                requestId: requestID,
                directoryId: library.entryId,
                parentDirectoryId: "",
                directoryName: library.name,
                offset: 0,
                totalCount: entries.count,
                entries: entries,
                error: nil
            )
        )
    }

    private func media(id: String, name: String, mime: String, takenAt: Int64) -> StorageEntry {
        StorageEntry(
            entryId: id,
            name: name,
            mimeType: mime,
            sizeBytes: 1,
            modifiedAt: takenAt,
            isDirectory: false,
            takenAt: takenAt
        )
    }

}
