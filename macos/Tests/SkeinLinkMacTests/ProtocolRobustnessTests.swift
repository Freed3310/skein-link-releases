import AppKit
import Security
import XCTest
@testable import SkeinLinkMac

final class ProtocolRobustnessTests: XCTestCase {
    func testMusicStateAndLiveCommandRoundTrip() throws {
        let state = MusicState(
            sessionId: "com.example.player:123", packageName: "com.example.player",
            appName: "Player", title: "Song", artist: "Artist", isPlaying: true,
            canPlayPause: true, canSkipPrevious: false, canSkipNext: true,
            canLike: true, canDislike: true, isLiked: true, isDisliked: false,
            canSeekTo: true, canSetVolume: true, volumeLevel: 8, volumeMin: 0, volumeMax: 25,
            positionMs: 5_000, durationMs: 180_000, artworkJpeg: Data([0xFF, 0xD8, 0xFF, 0xD9])
        )
        let stateMessage = Message.musicState(state)
        let command = Message.musicCommand(
            sessionId: state.sessionId, requestId: "music-1",
            createdAt: 1_700_000_000_000, action: "next", positionMs: nil, volumeLevel: nil
        )
        let seek = Message.musicCommand(
            sessionId: state.sessionId, requestId: "music-2", createdAt: 1_700_000_000_000,
            action: "seek", positionMs: 64_000, volumeLevel: nil
        )
        let volume = Message.musicCommand(
            sessionId: state.sessionId, requestId: "music-3", createdAt: 1_700_000_000_000,
            action: "volume", positionMs: nil, volumeLevel: 12
        )

        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(stateMessage)), stateMessage)
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(command)), command)
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(seek)), seek)
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(volume)), volume)
    }

    func testRemoteScanCardMasksPaymentNumber() {
        let card = RemoteScanCard(
            requestId: "test",
            kind: "card_pan",
            format: "EMV_PAN",
            value: "4111111111111111"
        )

        XCTAssertEqual(card.maskedCardNumber, "••••••••••••1111")
    }

    @MainActor
    func testCopiedCardNumberStaysUsableButOutsideSkeinClipboardSync() async {
        let pasteboard = NSPasteboard.withUniqueName()
        defer { pasteboard.releaseGlobally() }
        let watcher = ClipboardWatcher(pasteboard: pasteboard)

        XCTAssertTrue(watcher.copySensitiveText("4111111111111111"))

        XCTAssertEqual(pasteboard.string(forType: .string), "4111111111111111")
        let asyncContent1 = await watcher.currentContent
        XCTAssertNil(asyncContent1)
        let asyncContent2 = await ClipboardWatcher(pasteboard: pasteboard).currentContent
        XCTAssertNil(asyncContent2)

        pasteboard.clearContents()
        pasteboard.setString("ordinary text", forType: .string)
        let asyncContent3 = await watcher.currentContent
        XCTAssertEqual(asyncContent3, .text("ordinary text"))
    }

    @MainActor
    func testWebShareDoesNotTransferItsPreviewImage() {
        let page = URL(string: "https://example.com/article")!
        let preview = URL(fileURLWithPath: "/tmp/site-preview.png")

        XCTAssertEqual(AppDelegate.urlsToSendFromShare([preview, page]), [page])
        XCTAssertEqual(AppDelegate.urlsToSendFromShare([preview]), [preview])
    }

    func testPairingPayloadRefreshDelayTracksExpiryAndNeverBecomesNegative() {
        XCTAssertEqual(
            pairingPayloadRefreshDelayNanoseconds(expiresAt: 5_000, nowMillis: 2_000),
            3_000_000_000
        )
        XCTAssertEqual(pairingPayloadRefreshDelayNanoseconds(expiresAt: 5_000, nowMillis: 5_000), 0)
        XCTAssertEqual(pairingPayloadRefreshDelayNanoseconds(expiresAt: 4_000, nowMillis: 5_000), 0)
        XCTAssertEqual(
            pairingPayloadRefreshDelayNanoseconds(expiresAt: Int64.max, nowMillis: Int64.min),
            UInt64.max
        )
    }

    @MainActor
    func testMenuBarPopoverMovesToCurrentSpaceAndSupportsFullScreen() {
        let window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 380, height: 560),
            styleMask: [.borderless],
            backing: .buffered,
            defer: false
        )

        AppDelegate.movePopoverWindowToActiveSpace(window)

        XCTAssertTrue(window.collectionBehavior.contains(.moveToActiveSpace))
        XCTAssertTrue(window.collectionBehavior.contains(.transient))
        XCTAssertTrue(window.collectionBehavior.contains(.fullScreenAuxiliary))
        XCTAssertFalse(window.collectionBehavior.contains(.canJoinAllSpaces))
    }

    @MainActor
    func testPopoverOutsideClickMonitorKeepsModalAndChildWindowsInside() {
        let popoverWindow = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 380, height: 560),
            styleMask: [.borderless],
            backing: .buffered,
            defer: false
        )
        let childWindow = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 240, height: 140),
            styleMask: [.borderless],
            backing: .buffered,
            defer: false
        )
        let modalWindow = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 240, height: 140),
            styleMask: [.borderless],
            backing: .buffered,
            defer: false
        )
        let unrelatedWindow = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 240, height: 140),
            styleMask: [.borderless],
            backing: .buffered,
            defer: false
        )
        popoverWindow.addChildWindow(childWindow, ordered: .above)
        defer { popoverWindow.removeChildWindow(childWindow) }

        XCTAssertTrue(AppDelegate.isPopoverInteractionWindow(
            popoverWindow,
            popoverWindow: popoverWindow,
            modalWindow: nil
        ))
        XCTAssertTrue(AppDelegate.isPopoverInteractionWindow(
            childWindow,
            popoverWindow: popoverWindow,
            modalWindow: nil
        ))
        XCTAssertTrue(AppDelegate.isPopoverInteractionWindow(
            modalWindow,
            popoverWindow: popoverWindow,
            modalWindow: modalWindow
        ))
        XCTAssertFalse(AppDelegate.isPopoverInteractionWindow(
            unrelatedWindow,
            popoverWindow: popoverWindow,
            modalWindow: nil
        ))
    }

    @MainActor
    func testEditMenuRoutesTextFieldKeyboardShortcutsThroughResponderChain() throws {
        let previousMainMenu = NSApp.mainMenu
        defer { NSApp.mainMenu = previousMainMenu }

        let delegate = AppDelegate()
        delegate.configureMainMenu()
        let editMenu = try XCTUnwrap(
            NSApp.mainMenu?.items
                .compactMap(\.submenu)
                .first(where: { menu in
                    menu.items.contains(where: { $0.keyEquivalent == "f" })
                })
        )

        let responderShortcuts: [(key: String, modifiers: NSEvent.ModifierFlags, action: String)] = [
            ("z", [.command], "undo:"),
            ("z", [.command, .shift], "redo:"),
            ("x", [.command], "cut:"),
            ("c", [.command], "copy:"),
            ("v", [.command], "paste:"),
            ("a", [.command], "selectAll:"),
        ]
        for shortcut in responderShortcuts {
            let item = try XCTUnwrap(editMenu.items.first(where: {
                $0.keyEquivalent == shortcut.key
                    && $0.keyEquivalentModifierMask == shortcut.modifiers
            }))
            XCTAssertNil(item.target)
            XCTAssertEqual(item.action.map(NSStringFromSelector), shortcut.action)
        }

        let find = try XCTUnwrap(editMenu.items.first(where: {
            $0.keyEquivalent == "f" && $0.keyEquivalentModifierMask == [.command]
        }))
        XCTAssertTrue(find.target === delegate)
        XCTAssertEqual(find.action.map(NSStringFromSelector), "focusClipboardSearch")
    }

    func testMacIdentityLookupIsScopedToItsPublicCertificate() throws {
        let query = MacIdentity.candidateCertificateQuery()
        let itemClass = try XCTUnwrap(query[kSecClass as String])
        let label = try XCTUnwrap(query[kSecAttrLabel as String] as? String)

        XCTAssertTrue(CFEqual(itemClass as CFTypeRef, kSecClassCertificate))
        XCTAssertFalse(CFEqual(itemClass as CFTypeRef, kSecClassIdentity))
        XCTAssertEqual(label, MacIdentity.identityCertificateLabel)
    }

    func testOversizedEnvelopeVersionThrowsInsteadOfTrapping() {
        let data = CBOR.encode(.map([
            ("protocolVersion", .uint(UInt64.max)),
            ("message", .array([.text("peer_status"), .map([
                ("batteryLevel", .null),
                ("timestamp", .uint(1)),
            ])])),
        ]))
        XCTAssertThrowsError(try MessageCodec.decode(data))
    }

    func testOversizedTimestampThrowsInsteadOfTrapping() {
        let data = CBOR.encode(.map([
            ("protocolVersion", .uint(1)),
            ("message", .array([.text("peer_status"), .map([
                ("batteryLevel", .null),
                ("timestamp", .uint(UInt64.max)),
            ])])),
        ]))
        XCTAssertThrowsError(try MessageCodec.decode(data))
    }

    func testNegativeSignedValuesRoundTrip() throws {
        let message = Message.peerStatus(batteryLevel: -1, timestamp: -2)
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
    }

    func testPeerPowerAndPhoneModeRoundTrip() throws {
        let status = Message.peerStatus(
            batteryLevel: 72, timestamp: 123, isCharging: true,
            isDoNotDisturbActive: false, hasNotificationPolicyAccess: true,
            ringerMode: "vibrate"
        )
        let command = Message.phoneModeCommand(
            requestId: "request-1", createdAt: 123, mode: "ringer", value: "silent"
        )
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(status)), status)
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(command)), command)
    }

    func testUnpairRoundTrips() throws {
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(.unpair)), .unpair)
    }

    func testPreviewOnlyStorageDownloadRequestRoundTrips() throws {
        let message = Message.storageDownloadRequest(
            requestId: "preview-request-1",
            transferId: "preview-transfer-1",
            entryId: "file-1",
            previewOnly: true,
            silent: false
        )
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
    }

    func testSilentMediaImportStorageDownloadRequestRoundTrips() throws {
        let message = Message.storageDownloadRequest(
            requestId: "import-request-1",
            transferId: "import-transfer-1",
            entryId: "photo-1",
            previewOnly: false,
            silent: true
        )
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
    }

    func testDataPermissionsAndTargetedStorageUploadRoundTrip() throws {
        let messages: [Message] = [
            .dataPermissionStatusRequest(requestId: "permission-1"),
            .dataPermissionStatus(requestId: "permission-1", files: true, photos: false, contacts: true),
            .openAppSettings,
            .storageUploadRequest(
                requestId: "upload-1",
                transferId: "transfer-1",
                destinationDirectoryId: "folder-1",
                fileName: "photo.jpg",
                mimeType: "image/jpeg",
                sizeBytes: 42,
                downloadToken: "token-1",
                serverPort: 57_997
            ),
            .storageUploadResult(requestId: "upload-1", transferId: "transfer-1", success: true, error: nil),
        ]
        for message in messages {
            XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
        }
    }

    func testMirrorRequestRoundTrips() throws {
        let message = Message.mirrorRequest(requestId: "mirror-request-1", direction: "mac_to_android")
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
    }

    func testCloudDataTunnelRequestRoundTrips() throws {
        let message = Message.dataTunnelOpen(service: "camera", requestId: "tunnel-1")

        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
    }

    func testMirrorStateRoundTrips() throws {
        let message = Message.mirrorState(
            direction: "mac_to_android",
            state: "streaming",
            startedAt: 1_234,
            deviceName: "MacBook Pro",
            error: nil
        )
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
    }

    func testRemoteControlGestureAndResultRoundTrip() throws {
        let gesture = Message.remoteControl(
            requestId: "gesture-1",
            action: "swipe",
            startX: 1_250,
            startY: 2_500,
            endX: 8_750,
            endY: 7_500,
            durationMs: 320,
            text: "Привет"
        )
        let result = Message.remoteControlResult(
            requestId: "gesture-1",
            accepted: false,
            error: "disabled"
        )

        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(gesture)), gesture)
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(result)), result)
    }

    func testNotificationActionRoundTrips() throws {
        let message = Message.notificationAction(notificationId: "notification-key")
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
    }

    func testNotificationReplyRoundTrips() throws {
        let reply = Message.notificationReply(
            notificationId: "notification-key",
            requestId: "reply-1",
            createdAt: 1_700_000_000_000,
            text: "Hello from Mac"
        )
        let result = Message.notificationReplyResult(requestId: "reply-1", accepted: true, error: "")
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(reply)), reply)
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(result)), result)
    }

    func testNotificationQuickActionRoundTrips() throws {
        let action = Message.notificationQuickAction(
            notificationId: "notification-key",
            requestId: "action-1",
            createdAt: 1_700_000_000_000,
            sourcePostTime: 1_699_999_999_000,
            action: "mark_read"
        )
        let result = Message.notificationQuickActionResult(requestId: "action-1", accepted: true, error: "")
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(action)), action)
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(result)), result)
        let close = Message.notificationQuickAction(
            notificationId: "notification-key",
            requestId: "close-1",
            createdAt: 1_700_000_000_000,
            sourcePostTime: 1_699_999_999_000,
            action: "close"
        )
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(close)), close)
    }

    func testOrdinaryMirroredNotificationOffersCloseButRealMarkReadDoesNot() {
        XCTAssertEqual(
            mirroredNotificationActionFlags(
                canReply: false,
                canMarkRead: false,
                canArchive: false,
                canOpenOnPhone: true
            ),
            24
        )
        XCTAssertEqual(
            mirroredNotificationActionFlags(
                canReply: false,
                canMarkRead: true,
                canArchive: false,
                canOpenOnPhone: true
            ),
            10
        )
    }

    func testOneTimeCodeRoundTrips() throws {
        let message = Message.oneTimeCode(
            code: "123456",
            requestId: "otp-1",
            createdAt: 1_700_000_000_000,
            expiresAt: 1_700_000_180_000
        )
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
    }

    func testRemoteScannerMessagesRoundTrip() throws {
        let messages: [Message] = [
            .remoteScanRequest(requestId: "scan-1", expiresAt: 1_700_000_060_000),
            .remoteScanResult(
                requestId: "scan-1", kind: "url", format: "QR_CODE",
                value: "https://skein.link", error: nil
            ),
            .remoteScanResult(requestId: "scan-2", kind: "", format: "", value: "", error: "expired"),
        ]

        for message in messages {
            XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
        }
    }

    func testLinkHandoffRoundTrip() throws {
        let message = Message.linkHandoff(
            requestId: "link-1", url: "https://example.com/path?q=1", createdAt: 1_700_000_000_000
        )
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
    }

    @MainActor
    func testLinkHandoffRejectsNonWebURLs() {
        XCTAssertEqual(SkeinLinkServer.validHandoffURL(" https://example.com/path ")?.absoluteString,
                       "https://example.com/path")
        XCTAssertNil(SkeinLinkServer.validHandoffURL("javascript:alert(1)"))
        XCTAssertNil(SkeinLinkServer.validHandoffURL("file:///etc/passwd"))
        XCTAssertNil(SkeinLinkServer.validHandoffURL("https://user:pass@example.com"))
    }

    func testWiFiQRCodeEscapesReservedCharacters() {
        XCTAssertEqual(
            WiFiQRPayload.make(ssid: "Office;5G", password: "p:a,ss\\word", security: "WPA"),
            "WIFI:S:Office\\;5G;T:WPA;P:p\\:a\\,ss\\\\word;;"
        )
        XCTAssertEqual(
            WiFiQRPayload.make(ssid: "Guest", password: nil, security: "nopass"),
            "WIFI:S:Guest;T:nopass;;"
        )
    }

    func testWiFiShareCacheOnlyMatchesCurrentNetworkAndSecurity() {
        let cached = WiFiShareNetwork(
            ssid: "Office",
            securityRawValue: 4,
            qrPayload: "WIFI:S:Office;T:WPA;P:secret;;"
        )

        XCTAssertTrue(cached.matches(ssid: "Office", securityRawValue: 4))
        XCTAssertFalse(cached.matches(ssid: "Guest", securityRawValue: 4))
        XCTAssertFalse(cached.matches(ssid: "Office", securityRawValue: 1))
    }

    func testOneTimeCodeGateRejectsExpiredMalformedAndDuplicateEvents() {
        var gate = OneTimeCodeEventGate()
        let now: Int64 = 1_700_000_000_000

        XCTAssertTrue(gate.accept(code: "123456", requestId: "otp-1", createdAt: now, expiresAt: now + 180_000, now: now))
        XCTAssertFalse(gate.accept(code: "123456", requestId: "otp-1", createdAt: now, expiresAt: now + 180_000, now: now))
        XCTAssertFalse(gate.accept(code: "123", requestId: "otp-2", createdAt: now, expiresAt: now + 180_000, now: now))
        XCTAssertFalse(gate.accept(code: "PASSWORD", requestId: "otp-3", createdAt: now, expiresAt: now + 180_000, now: now))
        XCTAssertFalse(gate.accept(code: "654321", requestId: "otp-4", createdAt: now - 360_000, expiresAt: now - 180_000, now: now))
        XCTAssertFalse(gate.accept(code: "654321", requestId: "otp-5", createdAt: now, expiresAt: now + 360_000, now: now))
    }

    func testExtendedNotificationRoundTrips() throws {
        let message = Message.notification(
            appId: "com.example.chat",
            appName: "Chat",
            title: "Title",
            body: "Body",
            timestamp: 42,
            notificationId: "notification-key",
            canOpenOnPhone: true,
            canReply: true,
            canMarkRead: true,
            canArchive: true,
            isDoNotDisturbActive: true
        )
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
    }

    func testSynchronizedSettingsRoundTripIncludingBoolean() throws {
        let message = Message.syncSettings(
            historyLimit: 50,
            clipboardSyncEnabled: false,
            notificationsEnabled: false,
            disabledNotificationAppIds: ["com.example.chat"],
            updatedAt: 42,
            originDeviceId: "android-1",
            transportPriority: ["ble", "lan", "usb", "hotspot"],
            autoHotspotWhenNoLan: true,
            cloudFallbackEnabled: false,
            calendarSyncEnabled: true,
            reminderSyncEnabled: false,
            calendarSyncIntervalMinutes: 15,
            androidMicrophoneEnabled: true,
            androidMicrophoneError: "permission_required",
            androidCameraEnabled: true,
            androidCameraError: "direct_transport_required",
            mediaImportEnabled: true,
            mediaImportMode: "new",
            mediaImportSince: 1_700_000_000_000
        )
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
    }

    func testMediaImportPageRequestRoundTrip() throws {
        let message = Message.storageListRequest(
            requestId: "media-page", directoryId: "media:all", offset: 100,
            limit: 100, mediaSyncSince: 1_700_000_000_000
        )
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
    }

    func testCalendarPhonePagesOnlyApplyCompleteConsistentSnapshots() {
        var incoming = PhoneCalendarPages()
        let work = CalendarInfo(calendarId: "work", title: "Work")
        XCTAssertNil(incoming.accept(id: "phone:a", index: 0, count: 2, calendars: [work], events: []))
        XCTAssertNil(incoming.accept(id: "phone:b", index: 1, count: 2, calendars: [], events: []))
        XCTAssertNil(incoming.accept(id: "phone:b", index: 1, count: 2, calendars: [], events: []))
        XCTAssertEqual(incoming.accept(id: "phone:b", index: 0, count: 2, calendars: [work], events: [])?.calendars, [work])
        XCTAssertNil(incoming.accept(id: "phone:c", index: 0, count: 1, calendars: [], events: []))
    }

    func testCalendarPhoneCopiesCannotDuplicateOriginals() {
        let row = CalendarEventInfo(
            eventId: "12", calendarId: "work", calendarTitle: "Work", title: "Meeting",
            notes: "", location: "", startAt: 1000, endAt: 2000, allDay: false, timeZoneId: "UTC", updatedAt: 0
        )
        let original = CalendarEventIdentity(title: "Meeting", startAt: 1000, endAt: 2000, allDay: false)
        XCTAssertEqual(uniquePhoneEvents([row, row], excluding: []), [row])
        XCTAssertTrue(uniquePhoneEvents([row], excluding: [original]).isEmpty)
    }

    func testCalendarSyncScheduleRoundTrip() throws {
        let message = Message.calendarSyncSchedule(nextSyncAt: 1_788_003_600_000)
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
    }

    func testCalendarEventIdentityUsesTitleAndExactTime() {
        let original = CalendarEventIdentity(title: "Встреча", startAt: 1_000, endAt: 2_000, allDay: false)

        XCTAssertEqual(
            original,
            CalendarEventIdentity(title: "Встреча", startAt: 1_000, endAt: 2_000, allDay: false)
        )
        XCTAssertNotEqual(
            original,
            CalendarEventIdentity(title: "Встреча", startAt: 3_000, endAt: 4_000, allDay: false)
        )
    }

    func testCalendarDuplicatePrefersProviderOriginalOverTechnicalCopy() {
        let original = CalendarDuplicateDescriptor(
            technical: false,
            hasProviderIdentifier: true,
            creationTime: 2,
            stableIdentifier: "google-id"
        )
        let technical = CalendarDuplicateDescriptor(
            technical: true,
            hasProviderIdentifier: false,
            creationTime: 1,
            stableIdentifier: "technical-id"
        )

        XCTAssertTrue(preferredCalendarDuplicate(lhs: original, rhs: technical))
        XCTAssertFalse(preferredCalendarDuplicate(lhs: technical, rhs: original))
    }

    func testCalendarDuplicateLegacyFallbackIsDeterministic() {
        let later = CalendarDuplicateDescriptor(
            technical: false,
            hasProviderIdentifier: false,
            creationTime: 20,
            stableIdentifier: "z"
        )
        let earlier = CalendarDuplicateDescriptor(
            technical: false,
            hasProviderIdentifier: false,
            creationTime: 10,
            stableIdentifier: "a"
        )

        XCTAssertTrue(preferredCalendarDuplicate(lhs: earlier, rhs: later))
        XCTAssertFalse(preferredCalendarDuplicate(lhs: later, rhs: earlier))
    }

    func testNotificationAppCatalogRoundTripIncludingIconBytes() throws {
        let message = Message.notificationAppCatalog(
            catalogId: "catalog-1",
            deviceName: "Galaxy S24",
            pageIndex: 0,
            pageCount: 1,
            apps: [
                NotificationAppInfo(
                    appId: "com.example.chat",
                    appName: "Chat",
                    iconPng: Data([0x89, 0x50, 0x4E, 0x47])
                )
            ]
        )
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
    }

    func testPeerSettingsVersionUsesLastWriteWinsOrdering() throws {
        let suite = "com.skeinlink.tests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let store = PeerSettingsVersionStore(defaults: defaults)
        let snapshot = PeerSettingsSnapshot(
            historyLimit: 20,
            clipboardSyncEnabled: true,
            notificationsEnabled: true,
            disabledNotificationAppIds: []
        )
        guard case let .syncSettings(_, _, _, _, timestamp, origin, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _) = store.outgoingMessage(
            snapshot: snapshot,
            localOriginDeviceId: "mac-1"
        ) else { return XCTFail("Expected sync settings") }

        XCTAssertFalse(store.shouldApply(updatedAt: timestamp - 1, originDeviceId: "android-1"))
        XCTAssertTrue(store.shouldApply(updatedAt: timestamp + 1, originDeviceId: "android-1"))
        XCTAssertFalse(store.shouldApply(updatedAt: timestamp, originDeviceId: origin))
    }

    func testClipboardToggleAdvancesSynchronizedSettingsVersion() throws {
        let suite = "com.skeinlink.tests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let store = PeerSettingsVersionStore(defaults: defaults)
        let enabled = PeerSettingsSnapshot(
            historyLimit: 20,
            clipboardSyncEnabled: true,
            notificationsEnabled: true,
            disabledNotificationAppIds: []
        )
        guard case let .syncSettings(_, true, _, _, firstTimestamp, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _) = store.outgoingMessage(
            snapshot: enabled,
            localOriginDeviceId: "mac-1"
        ) else { return XCTFail("Expected enabled clipboard setting") }

        let disabled = PeerSettingsSnapshot(
            historyLimit: 20,
            clipboardSyncEnabled: false,
            notificationsEnabled: true,
            disabledNotificationAppIds: []
        )
        guard case let .syncSettings(_, false, _, _, secondTimestamp, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _) = store.outgoingMessage(
            snapshot: disabled,
            localOriginDeviceId: "mac-1"
        ) else { return XCTFail("Expected disabled clipboard setting") }

        XCTAssertGreaterThan(secondTimestamp, firstTimestamp)
    }

    func testCalendarAndReminderTogglesAdvanceSynchronizedSettingsVersion() throws {
        let suite = "com.skeinlink.tests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let store = PeerSettingsVersionStore(defaults: defaults)
        let disabled = PeerSettingsSnapshot(
            historyLimit: 20,
            clipboardSyncEnabled: true,
            notificationsEnabled: true,
            disabledNotificationAppIds: [],
            calendarSyncEnabled: false,
            reminderSyncEnabled: false
        )
        guard case let .syncSettings(_, _, _, _, firstTimestamp, _, _, _, _, false, false, _, _, _, _, _, _, _, _, _, _, _) =
            store.outgoingMessage(snapshot: disabled, localOriginDeviceId: "mac-1")
        else { return XCTFail("Expected disabled calendar settings") }

        let enabled = PeerSettingsSnapshot(
            historyLimit: 20,
            clipboardSyncEnabled: true,
            notificationsEnabled: true,
            disabledNotificationAppIds: [],
            calendarSyncEnabled: true,
            reminderSyncEnabled: true
        )
        guard case let .syncSettings(_, _, _, _, secondTimestamp, _, _, _, _, true, true, _, _, _, _, _, _, _, _, _, _, _) =
            store.outgoingMessage(snapshot: enabled, localOriginDeviceId: "mac-1")
        else { return XCTFail("Expected enabled calendar settings") }

        XCTAssertGreaterThan(secondTimestamp, firstTimestamp)
    }

    func testTransportPriorityStoreNotifiesSettingsSyncForLocalChanges() async throws {
        try await MainActor.run {
            let suite = "com.skeinlink.tests.\(UUID().uuidString)"
            let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
            defer { defaults.removePersistentDomain(forName: suite) }
            let store = TransportPriorityStore(defaults: defaults)
            var changeCount = 0
            store.onSettingsChanged = { changeCount += 1 }

            store.setOrder([TransportPriority.lan, TransportPriority.hotspot, TransportPriority.usb, TransportPriority.ble])
            XCTAssertEqual(changeCount, 1)
            XCTAssertFalse(store.asksAboutAutoHotspot)

            store.setAutoHotspot(true)
            XCTAssertEqual(changeCount, 1)
            XCTAssertFalse(store.autoHotspotWhenNoLan)

            store.setOrder(TransportPriority.default)
            XCTAssertEqual(changeCount, 2)
            XCTAssertFalse(store.autoHotspotWhenNoLan)

            XCTAssertTrue(store.cloudFallbackEnabled)
            store.setCloudFallbackEnabled(false)
            XCTAssertEqual(changeCount, 3)
            XCTAssertFalse(store.cloudFallbackEnabled)
            XCTAssertFalse(TransportPriorityStore(defaults: defaults).cloudFallbackEnabled)
        }
    }

    func testHotspotHintDismissalLastsOnlyForCurrentStoreLifetime() async throws {
        try await MainActor.run {
            let suite = "com.skeinlink.tests.\(UUID().uuidString)"
            let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
            defer { defaults.removePersistentDomain(forName: suite) }
            defaults.set(true, forKey: "skeinlink.hotspotHintDismissed.v1")

            let store = TransportPriorityStore(defaults: defaults)
            XCTAssertFalse(store.hotspotHintDismissed)

            store.dismissHotspotHint()
            XCTAssertTrue(store.hotspotHintDismissed)
            XCTAssertFalse(TransportPriorityStore(defaults: defaults).hotspotHintDismissed)
        }
    }

    func testHotspotHintFollowsSelectedTransportInsteadOfPhysicalCableState() {
        XCTAssertTrue(
            shouldShowHotspotHint(
                activeTransportId: TransportPriority.ble,
                isJoined: false,
                isDismissed: false
            )
        )
        XCTAssertFalse(
            shouldShowHotspotHint(
                activeTransportId: TransportPriority.usb,
                isJoined: false,
                isDismissed: false
            )
        )
        XCTAssertFalse(
            shouldShowHotspotHint(
                activeTransportId: TransportPriority.ble,
                isJoined: true,
                isDismissed: false
            )
        )
        XCTAssertFalse(
            shouldShowHotspotHint(
                activeTransportId: TransportPriority.ble,
                isJoined: false,
                isDismissed: true
            )
        )
    }

    func testManualHotspotRequiresAndroidTetheringConfirmation() async {
        await MainActor.run {
            let coordinator = HotspotCoordinator()

            coordinator.handleCredentials(requestId: "", ssid: "", passphrase: "", error: nil)
            XCTAssertEqual(coordinator.state, .awaitingConnection)

            coordinator.lanConnectionChanged(connected: true)
            XCTAssertEqual(coordinator.state, .awaitingConnection)

            coordinator.handleRemoteStatus(active: true)
            XCTAssertEqual(coordinator.state, .connected)

            coordinator.handleRemoteStatus(active: false)
            XCTAssertEqual(coordinator.state, .idle)

            coordinator.lanConnectionChanged(connected: false)
            XCTAssertEqual(coordinator.state, .idle)
        }
    }

    func testHotspotStatusRoundTrips() throws {
        let active = Message.hotspotStatus(active: true)
        let inactive = Message.hotspotStatus(active: false)
        let phoneInitiated = Message.hotspotCredentials(requestId: "", ssid: "", passphrase: "", error: nil)

        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(active)), active)
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(inactive)), inactive)
        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(phoneInitiated)), phoneInitiated)
    }

    @MainActor
    func testClipboardHistoryMigratesRemoteLocalEchoDuplicates() async throws {
        let suite = "com.skeinlink.tests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let duplicated = [
            ClipboardHistoryEntry(eventId: "remote", text: "same", timestamp: 2, source: .remote),
            ClipboardHistoryEntry(eventId: "local", text: "same", timestamp: 1, source: .local),
        ]
        defaults.set(
            try JSONEncoder().encode(duplicated),
            forKey: "skeinlink.clipboardHistory.v1"
        )

        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = ClipboardHistoryStore(defaults: defaults, imageDirectory: directory)
        await store.waitForPendingOperations()

        XCTAssertEqual(store.entries, [duplicated[0]])
    }

    @MainActor
    func testClipboardHistoryDoesNotRecordSameTextTwice() async throws {
        let suite = "com.skeinlink.tests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = ClipboardHistoryStore(defaults: defaults, imageDirectory: directory)
        await store.waitForPendingOperations()

        store.record(text: "same", eventId: "remote", timestamp: 1, source: .remote)
        store.record(text: "same", eventId: "local", timestamp: 2, source: .local)

        XCTAssertEqual(
            store.entries,
            [ClipboardHistoryEntry(eventId: "remote", text: "same", timestamp: 2, source: .local)]
        )
    }

    @MainActor
    func testClipboardHistoryPromotesRecopiedEntryWithoutDuplicatingIt() async throws {
        let suite = "com.skeinlink.tests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: directory) }
        let store = ClipboardHistoryStore(defaults: defaults, imageDirectory: directory)
        await store.waitForPendingOperations()

        store.record(text: "first", eventId: "first", timestamp: 1, source: .local)
        store.record(text: "second", eventId: "second", timestamp: 2, source: .remote)
        store.promote(try XCTUnwrap(store.entries.last))

        XCTAssertEqual(store.entries.map(\.text), ["first", "second"])
        XCTAssertEqual(store.entries.count, 2)
    }

    @MainActor
    func testClipboardHistoryPersistsImagePreviewAndFileBackedOriginal() async throws {
        let suite = "com.skeinlink.tests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer {
            defaults.removePersistentDomain(forName: suite)
            try? FileManager.default.removeItem(at: directory)
        }
        let image = try makeNoiseImage(width: 32, height: 24)
        let store = ClipboardHistoryStore(defaults: defaults, imageDirectory: directory)
        await store.waitForPendingOperations()

        store.record(
            imageData: image,
            mimeType: "image/png",
            eventId: "image",
            timestamp: 42,
            source: .remote
        )
        await store.waitForPendingOperations()

        let entry = try XCTUnwrap(store.entries.first)
        XCTAssertTrue(entry.isImage)
        XCTAssertNotNil(entry.imagePreview.flatMap(NSImage.init(data:)))
        let asyncContent4 = await store.content(for: entry)
        XCTAssertEqual(asyncContent4, .image(data: image, mimeType: "image/png"))

        await store.waitForPendingOperations()
        let reloaded = ClipboardHistoryStore(defaults: defaults, imageDirectory: directory)
        await reloaded.waitForPendingOperations()
        XCTAssertEqual(reloaded.entries, store.entries)
        let asyncContent5 = await reloaded.content(for: entry)
        XCTAssertEqual(asyncContent5, .image(data: image, mimeType: "image/png"))
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: directory.path).count, 1)
    }

    func testCBORRejectsTrailingBytesAndDuplicateKeys() {
        XCTAssertThrowsError(try CBOR.decode(Data([0x01, 0x01])))
        XCTAssertThrowsError(try CBOR.decode(Data([0xBF, 0x61, 0x61, 0x01, 0x61, 0x61, 0x02, 0xFF])))
    }

    func testFramingParsesUnalignedDataSlice() {
        let storage = Data([0xFF, 0x00, 0x00, 0x01, 0x00])
        XCTAssertEqual(Framing.parseLength(storage.dropFirst()), 256)
    }

    func testSasIsStableAndUsesAndroidIdentity() throws {
        let nonce = Array(0..<32).map(UInt8.init)
        let mac = Array(32..<64).map(UInt8.init)
        let androidA = Array(64..<96).map(UInt8.init)
        var androidB = androidA
        androidB[0] ^= 1
        let first = try computeSasTranscript(nonce: nonce, macIdentityBytes: mac, androidIdentityBytes: androidA)
        let second = try computeSasTranscript(nonce: nonce, macIdentityBytes: mac, androidIdentityBytes: androidA)
        let changed = try computeSasTranscript(nonce: nonce, macIdentityBytes: mac, androidIdentityBytes: androidB)
        XCTAssertEqual(first, second)
        XCTAssertNotEqual(first, changed)
        XCTAssertEqual(deriveShortCode(first).count, 6)
    }

    func testClipboardSnapshotPreservesEventIdentity() {
        let message = Message.clipboard(text: "same", timestamp: 42, eventId: "event", originDeviceId: "android")
        XCTAssertEqual(ClipboardSnapshot(message: message)?.message, message)
    }

    func testImageClipboardSnapshotPreservesBytesAndEventIdentity() {
        let message = Message.clipboardImage(
            data: Data([0x89, 0x50, 0x4E, 0x47]),
            mimeType: "image/png",
            timestamp: 42,
            eventId: "image-event",
            originDeviceId: "android"
        )

        XCTAssertEqual(ClipboardSnapshot(message: message)?.message, message)
    }

    @MainActor
    func testImageClipboardSnapshotStoreUsesFileBackedPayload() async throws {
        let suite = "com.skeinlink.tests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer {
            defaults.removePersistentDomain(forName: suite)
            try? FileManager.default.removeItem(at: directory)
        }
        let store = ClipboardSnapshotStore(defaults: defaults, imageDirectory: directory)
        let snapshot = ClipboardSnapshot(
            imageData: Data([0x89, 0x50, 0x4E, 0x47]),
            mimeType: "image/png",
            timestamp: 42,
            eventId: "image-event",
            originDeviceId: "android"
        )

        store.save(snapshot)

        let asyncContent6 = await store.load()
        XCTAssertEqual(asyncContent6, snapshot)
        let persisted = try XCTUnwrap(defaults.data(forKey: "skeinlink.currentClipboardSnapshot.v1"))
        XCTAssertFalse(String(decoding: persisted, as: UTF8.self).contains("iVBORw"))
        XCTAssertEqual(try FileManager.default.contentsOfDirectory(atPath: directory.path).count, 1)
    }

    func testSmallClipboardImageIsNormalizedToPNG() throws {
        let source = try makeNoiseImage(width: 64, height: 64)

        guard case let .image(data, mimeType) = ClipboardImageNormalizer.normalize(source) else {
            return XCTFail("Expected normalized image")
        }

        XCTAssertEqual(mimeType, "image/png")
        XCTAssertLessThanOrEqual(data.count, maximumClipboardImageBytes)
        XCTAssertNotNil(NSBitmapImageRep(data: data))
    }

    func testClipboardImageFallsBackToBoundedJPEG() throws {
        let source = try makeNoiseImage(width: 512, height: 512)
        let maximumBytes = 500 * 1024

        guard case let .image(data, mimeType) = ClipboardImageNormalizer.normalize(
            source,
            maximumBytes: maximumBytes
        ) else {
            return XCTFail("Expected normalized image")
        }

        XCTAssertEqual(mimeType, "image/jpeg")
        XCTAssertLessThanOrEqual(data.count, maximumBytes)
        XCTAssertNotNil(NSBitmapImageRep(data: data))
    }

    func testEnrollmentPersistsAndRejectsDifferentCertificate() throws {
        let service = "com.skeinlink.tests.\(UUID().uuidString)"
        let account = "android"
        let first = Array(repeating: UInt8(1), count: fingerprintSizeBytes)
        let other = Array(repeating: UInt8(2), count: fingerprintSizeBytes)
        let store = try EnrollmentStore(service: service, account: account)
        defer { try? store.clear() }

        XCTAssertTrue(store.allows(first))
        XCTAssertTrue(store.allows(other))
        XCTAssertNil(store.pinCreationDate)
        try store.enroll(first)
        let pairedAt = try XCTUnwrap(store.pinCreationDate)
        XCTAssertTrue(store.authorizesRevocation(fingerprint: first, nonce: nil))
        XCTAssertFalse(store.authorizesRevocation(fingerprint: other, nonce: nil))
        XCTAssertFalse(store.authorizesRevocation(fingerprint: first, nonce: Data(repeating: 3, count: 32)))
        XCTAssertTrue(store.allows(first))
        XCTAssertFalse(store.allows(other))
        XCTAssertFalse(store.allowsFeature(first))
        store.setFeatureConnectionAvailable(true)
        XCTAssertTrue(store.allowsFeature(first))
        XCTAssertFalse(store.allowsFeature(other))

        let reloaded = try EnrollmentStore(service: service, account: account)
        XCTAssertEqual(reloaded.pinnedFingerprint, first)
        XCTAssertEqual(reloaded.pinCreationDate, pairedAt)
        XCTAssertFalse(reloaded.allows(other))
        try reloaded.clear()
        XCTAssertNil(reloaded.pinCreationDate)
    }

    func testPreparedEnrollmentBlocksFeaturesUntilActivationAndRejectsOldRevisions() throws {
        let service = "com.skeinlink.tests.\(UUID().uuidString)"
        let fingerprint = Array(repeating: UInt8(1), count: fingerprintSizeBytes)
        let other = Array(repeating: UInt8(2), count: fingerprintSizeBytes)
        let prepared = try XCTUnwrap(PreparedAndroidEnrollment(
            nonce: Data(repeating: 3, count: 32), fingerprint: fingerprint, staticKey: Data(repeating: 4, count: 32)
        ))
        let store = try EnrollmentStore(service: service, account: "android")
        defer { try? store.clear() }
        try store.prepare(prepared)
        XCTAssertTrue(store.authorizesRevocation(fingerprint: fingerprint, nonce: prepared.nonce))
        XCTAssertFalse(store.authorizesRevocation(fingerprint: other, nonce: prepared.nonce))
        XCTAssertFalse(store.authorizesRevocation(fingerprint: fingerprint, nonce: nil))
        XCTAssertFalse(store.authorizesRevocation(fingerprint: fingerprint, nonce: Data(repeating: 5, count: 32)))
        XCTAssertTrue(store.allows(fingerprint))
        XCTAssertFalse(store.allows(other))
        XCTAssertNil(store.pinnedFingerprint)
        XCTAssertFalse(store.allowsFeature(fingerprint))
        try store.abortPreparation(prepared)
        XCTAssertNil(store.prepared)
        try store.prepare(prepared)

        let afterPrepare = try EnrollmentStore(service: service, account: "android")
        XCTAssertEqual(afterPrepare.prepared, prepared)
        XCTAssertTrue(try afterPrepare.activate(prepared, revision: 7))
        XCTAssertFalse(afterPrepare.allowsFeature(fingerprint))
        afterPrepare.setFeatureConnectionAvailable(true)
        XCTAssertTrue(afterPrepare.allowsFeature(fingerprint))
        XCTAssertFalse(afterPrepare.allowsFeature(other))
        let restarted = try EnrollmentStore(service: service, account: "android")
        XCTAssertFalse(restarted.allowsFeature(fingerprint))
        XCTAssertFalse(try restarted.activate(prepared, revision: 6))
        XCTAssertTrue(try restarted.activate(prepared, revision: 7))
    }

    func testPhase11PersonalDataMessagesRoundTrip() throws {
        let photo = Data([1, 2, 3])
        let contact = ContactInfo(
            contactId: "42",
            displayName: "Анна Ковалёва",
            phones: [ContactPhone(label: "Mobile", number: "+7 916 555-04-12")],
            photoThumbnail: photo
        )
        let sms = SmsItem(messageId: "99", body: "Буду к семи", timestamp: 123, outgoing: false)
        let messages: [Message] = [
            .contactList(requestId: "contacts-1", contacts: [contact], error: nil),
            .smsThreads(
                requestId: "threads-1",
                threads: [SmsConversation(
                    threadId: "7",
                    address: "+79165550412",
                    displayName: "Анна Ковалёва",
                    preview: "Буду к семи",
                    timestamp: 123,
                    unreadCount: 0,
                    photoThumbnail: photo
                )],
                error: nil
            ),
            .smsThread(
                requestId: "thread-1", threadId: "7", address: "+79165550412",
                displayName: "Анна Ковалёва", messages: [sms], error: nil
            ),
            .callState(
                state: "active",
                phoneNumber: "+79165550412",
                displayName: "Анна Ковалёва",
                startedAt: 456,
                isDoNotDisturbActive: true
            ),
            .callAction(requestId: "call-1", action: "hang_up"),
        ]

        for message in messages {
            XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
        }
    }

    func testPhase11MutationsAndMMSAttachmentRoundTrip() throws {
        let contact = ContactInfo(
            contactId: "42", displayName: "Анна",
            phones: [ContactPhone(label: "Mobile", number: "+79160000000")]
        )
        let sms = SmsItem(
            messageId: "mms:64", body: "Фото", timestamp: 123, outgoing: true,
            attachmentData: Data([1, 2, 3, 4]), attachmentMimeType: "image/jpeg",
            attachmentName: "photo.jpg"
        )
        let messages: [Message] = [
            .contactSaveResult(requestId: "save-1", contactId: "42", accepted: true, contact: contact, error: nil),
            .contactDelete(requestId: "delete-contact-1", contactId: "42"),
            .contactDeleteResult(requestId: "delete-contact-1", contactId: "42", accepted: true, error: nil),
            .smsDelete(requestId: "delete-sms-1", messageId: "mms:64"),
            .smsDeleteResult(requestId: "delete-sms-1", messageId: "mms:64", accepted: true, error: nil),
            .smsThread(
                requestId: "thread-1", threadId: "7", address: "+7", displayName: "Анна",
                messages: [sms], error: nil
            ),
        ]

        for message in messages {
            XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
        }
    }

    func testCalendarSnapshotPageRoundTrip() throws {
        let message = Message.calendarSnapshotPage(
            syncId: "calendar-sync-1",
            pageIndex: 0,
            pageCount: 2,
            generatedAt: 1_788_000_000_000,
            calendars: [CalendarInfo(calendarId: "work", title: "Работа")],
            events: [
                CalendarEventInfo(
                    eventId: "event-42", calendarId: "work", calendarTitle: "Работа",
                    title: "Планирование", notes: "Комната 3", location: "Москва",
                    startAt: 1_788_003_600_000, endAt: 1_788_007_200_000,
                    allDay: false, timeZoneId: "Europe/Moscow", updatedAt: 1_788_000_100_000
                ),
            ],
            error: nil
        )

        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
    }

    func testFindPhoneMessagesRoundTrip() throws {
        let messages: [Message] = [
            .findPhoneCommand(requestId: "find-1", action: "start", sessionId: ""),
            .findPhoneCommand(requestId: "stop-1", action: "stop", sessionId: "find-1"),
            .findPhoneState(requestId: "find-1", sessionId: "find-1", active: true, error: nil),
            .findPhoneState(
                requestId: "stop-1", sessionId: "find-1", active: false, error: "not_active"
            ),
        ]

        for message in messages {
            XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
        }
    }

    func testMacUnlockDistanceCannotOverlapEnabledLockZone() {
        for unlock in MacAutoLockDistance.allCases {
            XCTAssertEqual(unlock.limitedForUnlock(by: nil), unlock)
            for lock in MacAutoLockDistance.allCases {
                let effective = unlock.limitedForUnlock(by: lock)
                XCTAssertGreaterThan(effective.nearRSSIThreshold, lock.farRSSIThreshold)
                XCTAssertEqual(effective.rawValue, min(unlock.rawValue, lock.rawValue))
            }
        }
    }

    func testMacUnlockDistanceRequiresFreshConsecutiveSamplesForEachProfile() {
        for profile in MacAutoLockDistance.allCases {
            var gate = MacUnlockProximityGate()
            let threshold = profile.nearRSSIThreshold
            gate.observe(rssi: threshold, threshold: threshold, at: 1)
            gate.observe(rssi: threshold, threshold: threshold, at: 1)
            XCTAssertFalse(gate.isNearby(at: 1))
            gate.observe(rssi: threshold - 1, threshold: threshold, at: 3)
            gate.observe(rssi: threshold, threshold: threshold, at: 5)
            XCTAssertFalse(gate.isNearby(at: 5))
            gate.observe(rssi: threshold, threshold: threshold, at: 9)
            XCTAssertFalse(gate.isNearby(at: 9))
            XCTAssertTrue(gate.observe(rssi: threshold, threshold: threshold, at: 11))
            XCTAssertTrue(gate.isNearby(at: 12))
            XCTAssertFalse(gate.observe(rssi: threshold, threshold: threshold, at: 13))
            XCTAssertFalse(gate.isNearby(at: 17))
            gate.clearSamples()
            XCTAssertFalse(gate.isNearby(at: 13))
        }
    }

    func testMacUnlockFastPollOnlyForWakeAndOneNearbyConfirmation() throws {
        var gate = MacUnlockProximityGate(awaitingDeparture: true)
        XCTAssertNil(gate.expeditedReadDelay)
        gate.displayDidWake(at: 1)
        gate.clearSamples() // Reconnect after wake.
        XCTAssertEqual(gate.expeditedReadDelay, 0)
        XCTAssertFalse(gate.observe(rssi: -81, threshold: -80, at: 1.1))
        XCTAssertNil(gate.expeditedReadDelay)
        XCTAssertFalse(gate.observe(rssi: -38, threshold: -80, at: 3.2))
        let delay = try XCTUnwrap(gate.expeditedReadDelay)
        XCTAssertEqual(delay, 0.35)
        XCTAssertFalse(gate.isNearby(at: 3.2))
        XCTAssertTrue(gate.observe(rssi: -40, threshold: -80, at: 3.2 + delay))
        XCTAssertNil(gate.expeditedReadDelay)
        XCTAssertFalse(gate.observe(rssi: -35, threshold: -80, at: 5.7))
        XCTAssertNil(gate.expeditedReadDelay)
    }

    func testMacUnlockFastPollStopsIfPhoneLeavesBeforeConfirmation() {
        var gate = MacUnlockProximityGate()
        XCTAssertFalse(gate.observe(rssi: -38, threshold: -60, at: 1))
        XCTAssertNotNil(gate.expeditedReadDelay)
        XCTAssertFalse(gate.observe(rssi: -70, threshold: -60, at: 1.35))
        XCTAssertNil(gate.expeditedReadDelay)
        XCTAssertFalse(gate.isNearby(at: 1.35))
    }

    func testMacUnlockDisplayWakeAcceptsOnlyFreshNearbySamplesAfterReconnect() {
        var gate = MacUnlockProximityGate(awaitingDeparture: true)
        XCTAssertFalse(gate.observe(rssi: -32, threshold: -80, at: 1))
        XCTAssertFalse(gate.observe(rssi: -31, threshold: -80, at: 3))
        gate.clearSamples()
        gate.displayDidWake(at: 10)
        gate.clearSamples() // BLE authenticates after the screen wakes.
        XCTAssertFalse(gate.observe(rssi: -32, threshold: -80, at: 9))
        XCTAssertFalse(gate.observe(rssi: -32, threshold: -80, at: 11))
        XCTAssertFalse(gate.observe(rssi: -85, threshold: -80, at: 13))
        XCTAssertFalse(gate.observe(rssi: -32, threshold: -80, at: 15))
        XCTAssertTrue(gate.observe(rssi: -32, threshold: -80, at: 17))
        XCTAssertFalse(gate.observe(rssi: -32, threshold: -80, at: 19))
    }

    func testMacUnlockDisplayWakeDiscardsPreSleepSample() {
        var gate = MacUnlockProximityGate()
        XCTAssertFalse(gate.observe(rssi: -40, threshold: -60, at: 1))
        gate.displayDidWake(at: 2)
        XCTAssertFalse(gate.observe(rssi: -40, threshold: -60, at: 3))
        XCTAssertTrue(gate.observe(rssi: -40, threshold: -60, at: 5))
    }

    func testMacUnlockManualLockWaitsForDepartureAndReturnAcrossReconnect() {
        var gate = MacUnlockProximityGate(awaitingDeparture: true)
        for t in 1...4 { gate.observe(rssi: -70, threshold: -60, at: Double(t)) }
        gate.clearSamples()
        for t in 5...8 { gate.observe(rssi: -50, threshold: -60, at: Double(t)) }
        XCTAssertFalse(gate.isNearby(at: 8))
        for t in 9...13 { gate.observe(rssi: -65, threshold: -60, at: Double(t)) }
        gate.observe(rssi: -60, threshold: -60, at: 14)
        XCTAssertFalse(gate.isNearby(at: 14))
        gate.observe(rssi: -60, threshold: -60, at: 15)
        XCTAssertTrue(gate.isNearby(at: 15))
        gate.observe(rssi: -61, threshold: -60, at: 16)
        XCTAssertFalse(gate.isNearby(at: 16))
    }

    func testMacUnlockPresenceGateAllowsOnlyOneAttemptPerLockCycle() {
        var gate = MacUnlockPresenceGate()
        gate.peerConnectionChanged(true)
        gate.screenDidLock()

        XCTAssertTrue(gate.claimAttempt(
            enabled: true,
            credentialConfigured: true,
            accessibilityGranted: true,
            displayAwake: true
        ))
        XCTAssertFalse(gate.claimAttempt(
            enabled: true,
            credentialConfigured: true,
            accessibilityGranted: true,
            displayAwake: true
        ))
        gate.screenDidLock()
        XCTAssertFalse(gate.claimAttempt(
            enabled: true,
            credentialConfigured: true,
            accessibilityGranted: true,
            displayAwake: true
        ))

        gate.screenDidUnlock()
        gate.screenDidLock()
        XCTAssertTrue(gate.claimAttempt(
            enabled: true,
            credentialConfigured: true,
            accessibilityGranted: true,
            displayAwake: true
        ))
    }

    func testMacUnlockPresenceGateReconnectDoesNotRepeatAttempt() {
        var gate = MacUnlockPresenceGate()
        gate.screenDidLock()
        gate.peerConnectionChanged(true)
        XCTAssertTrue(gate.claimAttempt(
            enabled: true,
            credentialConfigured: true,
            accessibilityGranted: true,
            displayAwake: true
        ))

        gate.peerConnectionChanged(false)
        gate.peerConnectionChanged(true)
        XCTAssertFalse(gate.claimAttempt(
            enabled: true,
            credentialConfigured: true,
            accessibilityGranted: true,
            displayAwake: true
        ))
    }

    func testMacUnlockPresenceGateSuppressesConnectedCloudUntilNearbyReturns() {
        var gate = MacUnlockPresenceGate()
        gate.peerConnectionChanged(true)
        gate.screenDidLock()
        gate.suppressUnlockUntilNearby()

        XCTAssertFalse(gate.claimAttempt(
            enabled: true,
            credentialConfigured: true,
            accessibilityGranted: true,
            displayAwake: true
        ))
        XCTAssertTrue(gate.isUnlockSuppressedUntilNearby)

        gate.nearbyPresenceConfirmed()
        XCTAssertTrue(gate.claimAttempt(
            enabled: true,
            credentialConfigured: true,
            accessibilityGranted: true,
            displayAwake: true
        ))
    }

    func testExplicitRemoteUnlockClearsSuppressionAndPreviousAttempt() {
        var gate = MacUnlockPresenceGate()
        gate.peerConnectionChanged(true)
        gate.screenDidLock()
        XCTAssertTrue(gate.claimAttempt(
            enabled: true,
            credentialConfigured: true,
            accessibilityGranted: true,
            displayAwake: true
        ))
        gate.suppressUnlockUntilNearby()

        gate.prepareExplicitUnlock()

        XCTAssertFalse(gate.isUnlockSuppressedUntilNearby)
        XCTAssertTrue(gate.claimAttempt(
            enabled: true,
            credentialConfigured: true,
            accessibilityGranted: true,
            displayAwake: true
        ))
    }

    func testMacUnlockPresenceGateAcceptsPeerThatConnectsAfterWake() {
        var gate = MacUnlockPresenceGate()
        gate.screenDidLock()
        gate.peerConnectionChanged(false)

        XCTAssertFalse(gate.claimAttempt(
            enabled: true,
            credentialConfigured: true,
            accessibilityGranted: true,
            displayAwake: true
        ))
        gate.peerConnectionChanged(true)
        XCTAssertTrue(gate.claimAttempt(
            enabled: true,
            credentialConfigured: true,
            accessibilityGranted: true,
            displayAwake: true
        ))
    }

    func testExplicitUnlockCanClaimAfterTransportFlagDrops() {
        var gate = MacUnlockPresenceGate()
        gate.screenDidLock()
        gate.prepareExplicitUnlock()

        XCTAssertTrue(gate.claimAttempt(
            enabled: true,
            credentialConfigured: true,
            accessibilityGranted: true,
            displayAwake: true,
            requirePeerConnection: false
        ))
    }

    func testMacUnlockPresenceGateWaitsForDisplayWakeWithoutConsumingAttempt() {
        var gate = MacUnlockPresenceGate()
        gate.screenDidLock()
        gate.peerConnectionChanged(true)

        XCTAssertFalse(gate.claimAttempt(
            enabled: true,
            credentialConfigured: true,
            accessibilityGranted: true,
            displayAwake: false
        ))
        XCTAssertFalse(gate.attemptedForCurrentLock)
        XCTAssertTrue(gate.claimAttempt(
            enabled: true,
            credentialConfigured: true,
            accessibilityGranted: true,
            displayAwake: true
        ))
    }

    func testMacUnlockPresenceGateRequiresAllLocalConditions() {
        let cases: [(Bool, Bool, Bool, Bool)] = [
            (false, true, true, true),
            (true, false, true, true),
            (true, true, false, true),
            (true, true, true, false),
        ]

        for (enabled, credential, accessibility, displayAwake) in cases {
            var gate = MacUnlockPresenceGate()
            gate.screenDidLock()
            gate.peerConnectionChanged(true)
            XCTAssertFalse(gate.claimAttempt(
                enabled: enabled,
                credentialConfigured: credential,
                accessibilityGranted: accessibility,
                displayAwake: displayAwake
            ))
        }

        var unlocked = MacUnlockPresenceGate()
        unlocked.peerConnectionChanged(true)
        XCTAssertFalse(unlocked.claimAttempt(
            enabled: true,
            credentialConfigured: true,
            accessibilityGranted: true,
            displayAwake: true
        ))

        var disconnected = MacUnlockPresenceGate()
        disconnected.screenDidLock()
        XCTAssertFalse(disconnected.claimAttempt(
            enabled: true,
            credentialConfigured: true,
            accessibilityGranted: true,
            displayAwake: true
        ))
    }

    func testMacAutoLockRequiresAnActivePeerConnection() {
        var gate = MacUnlockPresenceGate()

        XCTAssertFalse(gate.allowsAutomaticLock(proximityShouldLock: true))
        gate.peerConnectionChanged(true)
        XCTAssertTrue(gate.allowsAutomaticLock(proximityShouldLock: true))
        XCTAssertFalse(gate.allowsAutomaticLock(proximityShouldLock: false))
        gate.peerConnectionChanged(false)
        XCTAssertFalse(gate.allowsAutomaticLock(proximityShouldLock: true))
    }

    func testMacAutoLockGateArmsOnlyAfterAuthenticatedNearbyPresence() {
        var gate = MacAutoLockProximityGate()

        XCTAssertEqual(gate.authenticatedBleConnectionChanged(false), .none)
        XCTAssertFalse(gate.shouldLock)
        XCTAssertEqual(gate.authenticatedBleConnectionChanged(true), .cancelPendingLock)
        XCTAssertTrue(gate.hasSeenNearbyWhileUnlocked)
        XCTAssertEqual(gate.authenticatedBleConnectionChanged(false), .scheduleLock)
        XCTAssertTrue(gate.shouldLock)
    }

    func testMacAutoLockGateRequiresConsecutiveFarSamples() {
        var gate = MacAutoLockProximityGate()
        XCTAssertEqual(gate.farRSSIThreshold, -65)
        XCTAssertEqual(gate.nearRSSIThreshold, -60)
        _ = gate.authenticatedBleConnectionChanged(true)

        for _ in 0 ..< 4 {
            XCTAssertEqual(gate.observe(rssi: -70), .none)
        }
        XCTAssertFalse(gate.isAway)

        XCTAssertEqual(gate.observe(rssi: -62), .none)
        XCTAssertEqual(gate.observe(rssi: -70), .none)
        XCTAssertFalse(gate.isAway)
        for _ in 0 ..< 3 {
            XCTAssertEqual(gate.observe(rssi: -70), .none)
        }
        XCTAssertEqual(gate.observe(rssi: -70), .scheduleLock)
        XCTAssertTrue(gate.isAway)
    }

    func testMacAutoLockDistanceProfilesUseIncreasingRanges() {
        XCTAssertEqual(MacAutoLockDistance.allCases.map(\.farRSSIThreshold), [-55, -65, -75, -85])
        XCTAssertEqual(MacAutoLockDistance.allCases.map(\.nearRSSIThreshold), [-50, -60, -70, -80])
    }

    func testMacAutoLockGateReevaluatesAwayStateAfterDistanceChange() {
        var gate = MacAutoLockProximityGate()
        _ = gate.authenticatedBleConnectionChanged(true)
        for _ in 0 ..< 4 {
            XCTAssertEqual(gate.observe(rssi: -70), .none)
        }
        XCTAssertEqual(gate.observe(rssi: -70), .scheduleLock)

        XCTAssertEqual(gate.updateThresholds(far: -75, near: -70), .cancelPendingLock)
        XCTAssertFalse(gate.isAway)
        XCTAssertEqual(gate.farRSSIThreshold, -75)
        XCTAssertEqual(gate.nearRSSIThreshold, -70)

        for _ in 0 ..< 5 {
            XCTAssertEqual(gate.observe(rssi: -70), .none)
        }
        for _ in 0 ..< 4 {
            XCTAssertEqual(gate.observe(rssi: -80), .none)
        }
        XCTAssertEqual(gate.observe(rssi: -80), .scheduleLock)
    }

    func testMacAutoLockGateCancelsOnlyAfterStableNearReturn() {
        var gate = MacAutoLockProximityGate(
            farRSSIThreshold: -88,
            nearRSSIThreshold: -78,
            requiredFarSamples: 2,
            requiredNearSamples: 2
        )
        _ = gate.authenticatedBleConnectionChanged(true)
        XCTAssertEqual(gate.observe(rssi: -95), .none)
        XCTAssertEqual(gate.observe(rssi: -95), .scheduleLock)
        XCTAssertEqual(gate.authenticatedBleConnectionChanged(false), .none)

        XCTAssertEqual(gate.authenticatedBleConnectionChanged(true), .cancelPendingLock)
        XCTAssertEqual(gate.observe(rssi: -95), .none)
        XCTAssertEqual(gate.observe(rssi: -95), .scheduleLock)
        XCTAssertEqual(gate.observe(rssi: -70), .none)
        XCTAssertEqual(gate.observe(rssi: -80), .none)
        XCTAssertTrue(gate.isAway)
        XCTAssertEqual(gate.observe(rssi: -70), .none)
        XCTAssertEqual(gate.observe(rssi: -70), .cancelPendingLock)
        XCTAssertFalse(gate.shouldLock)
    }

    func testMacAutoLockGateDoesNothingWhileScreenIsLocked() {
        var gate = MacAutoLockProximityGate()
        _ = gate.authenticatedBleConnectionChanged(true)
        gate.screenDidLock()

        XCTAssertEqual(gate.authenticatedBleConnectionChanged(false), .none)
        XCTAssertFalse(gate.shouldLock)

        gate.screenDidUnlock()
        XCTAssertFalse(gate.hasSeenNearbyWhileUnlocked)
        XCTAssertFalse(gate.shouldLock)
    }

    func testMacAutoLockGateDetectsNearbyReturnWhileScreenIsLocked() {
        var gate = MacAutoLockProximityGate(
            farRSSIThreshold: -65,
            nearRSSIThreshold: -60,
            requiredFarSamples: 1,
            requiredNearSamples: 2
        )
        _ = gate.authenticatedBleConnectionChanged(true)
        XCTAssertEqual(gate.observe(rssi: -70), .scheduleLock)
        gate.screenDidLock()

        XCTAssertEqual(gate.observe(rssi: -55), .none)
        XCTAssertEqual(gate.observe(rssi: -55), .cancelPendingLock)
        XCTAssertFalse(gate.isAway)
        XCTAssertFalse(gate.hasSeenNearbyWhileUnlocked)
    }

    func testReminderSnapshotPageRoundTrip() throws {
        let message = Message.reminderSnapshotPage(
            syncId: "reminder-sync-1",
            pageIndex: 0,
            pageCount: 2,
            generatedAt: 1_788_000_000_000,
            lists: [ReminderListInfo(listId: "home", title: "Дом")],
            reminders: [
                ReminderInfo(
                    reminderId: "reminder-42", listId: "home", listTitle: "Дом",
                    title: "Полить цветы", notes: "На балконе", dueAt: 1_788_003_600_000,
                    dueHasTime: true, dueTimeZoneId: "Europe/Moscow", completed: true,
                    completedAt: 1_788_003_000_000, priority: 1, updatedAt: 1_788_000_100_000
                ),
            ],
            error: nil
        )

        XCTAssertEqual(try MessageCodec.decode(MessageCodec.encode(message)), message)
    }
}

private func makeNoiseImage(width: Int, height: Int) throws -> Data {
    let representation = try XCTUnwrap(NSBitmapImageRep(
        bitmapDataPlanes: nil,
        pixelsWide: width,
        pixelsHigh: height,
        bitsPerSample: 8,
        samplesPerPixel: 4,
        hasAlpha: true,
        isPlanar: false,
        colorSpaceName: .deviceRGB,
        bytesPerRow: 0,
        bitsPerPixel: 0
    ))
    for y in 0 ..< height {
        for x in 0 ..< width {
            var value = UInt32(truncatingIfNeeded: y * width + x)
            value = value &* 1_103_515_245 &+ 12_345
            value ^= value >> 16
            representation.setColor(
                NSColor(
                    calibratedRed: CGFloat((value >> 16) & 0xFF) / 255,
                    green: CGFloat((value >> 8) & 0xFF) / 255,
                    blue: CGFloat(value & 0xFF) / 255,
                    alpha: 1
                ),
                atX: x,
                y: y
            )
        }
    }
    return try XCTUnwrap(representation.representation(using: .png, properties: [:]))
}
