import XCTest
@testable import SkeinLinkMac

final class GoldenFixtureTests: XCTestCase {
    func testLanPeerCheckMatchesAndroidBytes() throws {
        let challenge = Data(0..<32)
        let hello = try androidFixture("lan-peer-check/hello")
        let proof = try androidFixture("lan-peer-check/proof")
        let enrolled = try androidFixture("lan-peer-check/enrolled")
        let notEnrolled = try androidFixture("lan-peer-check/not_enrolled")
        XCTAssertEqual(try LanPeerCheck.hello(macId: "mac-0001", challenge: challenge), hello)
        XCTAssertNoThrow(try LanPeerCheck.verifyProof(proof, challenge: challenge))
        XCTAssertThrowsError(try LanPeerCheck.verifyProof(proof, challenge: Data(repeating: 0, count: 32)))
        XCTAssertThrowsError(try LanPeerCheck.verifyProof(proof + Data([0]), challenge: challenge))
        XCTAssertEqual(LanPeerCheck.result(enrolled: true, challenge: challenge), enrolled)
        XCTAssertEqual(LanPeerCheck.result(enrolled: false, challenge: challenge), notEnrolled)
    }

    func testStagedEnrollmentAndActivationMatchAndroidBytes() throws {
        let challenge = Data(0..<32)
        let nonce = Data(32..<64)
        let androidKey = Data(64..<96)
        let macKey = Data(96..<128)
        let prepare = try androidFixture("lan-peer-check/prepare")
        let abort = try androidFixture("lan-peer-check/abort")
        let activate = try androidFixture("lan-peer-check/activate")
        XCTAssertEqual(
            try LanPeerCheck.preparationCommand(prepare, challenge: challenge),
            .prepare(nonce: nonce, androidPublicKey: androidKey, expectedMacPublicKey: macKey)
        )
        XCTAssertEqual(try LanPeerCheck.preparationCommand(abort, challenge: challenge), .abort(nonce: nonce))
        XCTAssertEqual(
            LanPeerCheck.preparationResult(.prepared, challenge: challenge),
            try androidFixture("lan-peer-check/prepared")
        )
        let activation = try LanPeerCheck.activation(activate, challenge: challenge, nonce: nonce)
        XCTAssertEqual(activation.revision, 37)
        XCTAssertEqual(activation.ready, try androidFixture("lan-peer-check/ready"))
        XCTAssertThrowsError(try LanPeerCheck.activation(activate, challenge: nonce, nonce: nonce))
        let discovery = BleGattProfile.discovery(for: nonce)
        let discoveryBytes = withExtendedLifetime(discovery) { Array(discovery.data) }
        XCTAssertEqual(discoveryBytes, Array(try androidFixture("lan-peer-check/ble_discovery")))
    }

    private func hexToData(_ hex: String) -> Data {
        var data = Data(capacity: hex.count / 2)
        var index = hex.startIndex
        while index < hex.endIndex {
            let next = hex.index(index, offsetBy: 2)
            data.append(UInt8(hex[index..<next], radix: 16)!)
            index = next
        }
        return data
    }

    func testRevocationFramesMatchAndroidBytes() throws {
        let challenge = Data(0..<32)
        let nonce = Data(32..<64)
        let legacy = try androidFixture("lan-peer-check/revoke_legacy")
        let modern = try androidFixture("lan-peer-check/revoke_modern")
        let revoked = try androidFixture("lan-peer-check/revoked")
        XCTAssertNil(try LanPeerCheck.revocationNonce(legacy, challenge: challenge))
        XCTAssertEqual(try LanPeerCheck.revocationNonce(modern, challenge: challenge), nonce)
        XCTAssertThrowsError(try LanPeerCheck.revocationNonce(modern, challenge: nonce))
        XCTAssertThrowsError(try LanPeerCheck.revocationNonce(modern + Data([0]), challenge: challenge))
        XCTAssertEqual(LanPeerCheck.revocationResult(revoked: true, challenge: challenge), revoked)
    }

    // Обе платформы проверяют одни и те же байты.
    private func androidFixture(_ name: String) throws -> Data {
        let macRoot = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
        let androidRoot = ProcessInfo.processInfo.environment["SKEINLINK_ANDROID_ROOT"].map {
            URL(fileURLWithPath: $0)
        } ?? macRoot.deletingLastPathComponent().appendingPathComponent("android")
        let url = androidRoot
            .appendingPathComponent("core/src/test/resources/golden")
            .appendingPathComponent("\(name).hex")
        let hex = try String(contentsOf: url, encoding: .utf8)
            .trimmingCharacters(in: .whitespacesAndNewlines)
        return hexToData(hex)
    }

    func testRemoteScannerModesAndPDFReferenceMatchAndroidBytes() throws {
        let fixtures: [(String, Message)] = [
            ("message_remote_scan_code_v1", .remoteScanRequest(requestId: "scan-1", expiresAt: 1_700_000_060_000)),
            ("message_remote_scan_document_v1", .remoteScanRequest(requestId: "scan-1", expiresAt: 1_700_000_600_000, mode: "document")),
            ("message_remote_scan_pdf_v1", .remoteScanResult(requestId: "scan-1", kind: "document", format: "PDF", value: "scan-1", error: nil)),
        ]
        for (name, message) in fixtures {
            let expected = try androidFixture(name)
            XCTAssertEqual(MessageCodec.encode(message), expected)
            XCTAssertEqual(try MessageCodec.decode(expected), message)
        }
    }

    func testMessageClipboardGoldenFixture() throws {
        let expected = try androidFixture("message_clipboard_v1")

        let message = Message.clipboard(text: "hello", timestamp: 1_700_000_000_000, eventId: "evt-0001", originDeviceId: "mac-0001")
        XCTAssertEqual(MessageCodec.encode(message), expected)

        let decoded = try MessageCodec.decode(expected)
        XCTAssertEqual(decoded, message)
    }

    func testMessageClipboardImageGoldenFixture() throws {
        let expected = try androidFixture("message_clipboard_image_v1")
        let message = Message.clipboardImage(
            data: Data([0x89, 0x50, 0x4E, 0x47, 0x01, 0x02]),
            mimeType: "image/png",
            timestamp: 1_700_000_000_000,
            eventId: "evt-image-0001",
            originDeviceId: "android-0001"
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageNotificationGoldenFixture() throws {
        let expected = try androidFixture("message_notification_v1")

        let message = Message.notification(
            appId: "com.example.chat",
            appName: "Chat App",
            title: "New message",
            body: "Hey there",
            timestamp: 1_700_000_000_000,
            notificationId: "",
            canOpenOnPhone: false,
            canReply: false,
            isDoNotDisturbActive: false
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)

        let decoded = try MessageCodec.decode(expected)
        XCTAssertEqual(decoded, message)
    }

    func testMessageReplyCapableNotificationGoldenFixture() throws {
        let expected = try androidFixture("message_notification_reply_capable_v1")
        let message = Message.notification(
            appId: "com.example.chat",
            appName: "Chat App",
            title: "New message",
            body: "Hey there",
            timestamp: 1_700_000_000_000,
            notificationId: "notification-key",
            canOpenOnPhone: true,
            canReply: true,
            isDoNotDisturbActive: false
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageNotificationReplyGoldenFixtures() throws {
        let reply = Message.notificationReply(
            notificationId: "notification-key",
            requestId: "reply-1",
            createdAt: 1_700_000_000_000,
            text: "Hello"
        )
        let result = Message.notificationReplyResult(requestId: "reply-1", accepted: true, error: "")
        let replyFixture = try androidFixture("message_notification_reply_v1")
        let resultFixture = try androidFixture("message_notification_reply_result_v1")
        XCTAssertEqual(MessageCodec.encode(reply), replyFixture)
        XCTAssertEqual(try MessageCodec.decode(replyFixture), reply)
        XCTAssertEqual(MessageCodec.encode(result), resultFixture)
        XCTAssertEqual(try MessageCodec.decode(resultFixture), result)
    }

    func testMessageOneTimeCodeGoldenFixture() throws {
        let expected = try androidFixture("message_one_time_code_v1")
        let message = Message.oneTimeCode(
            code: "123456",
            requestId: "otp-0001",
            createdAt: 1_700_000_000_000,
            expiresAt: 1_700_000_180_000
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageSyncFolderBatchGoldenFixture() throws {
        let expected = try androidFixture("message_sync_folder_batch_v1")
        let message = Message.syncFolderBatch(
            batchId: "sync-batch-0001",
            originDeviceId: "android-device",
            createdAt: 1_700_000_000_000,
            entries: [
                SyncFolderEntry(
                    relativePath: "Documents/hello.txt",
                    sizeBytes: 5,
                    modifiedAt: 1_700_000_000_000,
                    sha256: "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824",
                    baseSha256: nil,
                    versionId: "version-0001",
                    deleted: false
                ),
            ]
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessagePeerStatusGoldenFixture() throws {
        let expected = try androidFixture("message_peer_status_v1")

        let message = Message.peerStatus(batteryLevel: 82, timestamp: 1_700_000_000_000)
        XCTAssertEqual(MessageCodec.encode(message), expected)

        let decoded = try MessageCodec.decode(expected)
        XCTAssertEqual(decoded, message)
    }

    func testMinimalRemoteControlDecodesWithOmittedDefaults() throws {
        let expected = try androidFixture("message_remote_control_minimal_v1")

        let decoded = try MessageCodec.decode(expected)

        guard case let .remoteControl(requestId, action, startX, startY, endX, endY, durationMs, text) = decoded else {
            return XCTFail("expected remoteControl, got \(decoded)")
        }
        XCTAssertEqual(requestId, "")
        XCTAssertEqual(action, "mac_probe")
        XCTAssertEqual([startX, startY, endX, endY, durationMs], [0, 0, 0, 0, 0])
        XCTAssertEqual(text, "")
    }

    func testOmittedGestureEndDefaultsToItsStart() throws {
        let decoded = try MessageCodec.decode(
            MessageCodec.encode(
                .remoteControl(
                    requestId: "tap-1",
                    action: "tap",
                    startX: 120,
                    startY: 340,
                    endX: 120,
                    endY: 340,
                    durationMs: 0,
                    text: ""
                )
            )
        )

        guard case let .remoteControl(_, _, startX, startY, endX, endY, _, _) = decoded else {
            return XCTFail("expected remoteControl, got \(decoded)")
        }
        XCTAssertEqual([endX, endY], [startX, startY])
    }

    func testMessageUnpairGoldenFixture() throws {
        let expected = try androidFixture("message_unpair_v1")
        XCTAssertEqual(MessageCodec.encode(.unpair), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), .unpair)
    }

    func testMessageSyncSettingsGoldenFixture() throws {
        let expected = try androidFixture("message_sync_settings_v1")
        let message = Message.syncSettings(
            historyLimit: 50,
            clipboardSyncEnabled: false,
            notificationsEnabled: false,
            disabledNotificationAppIds: ["com.example.chat"],
            updatedAt: 42,
            originDeviceId: "android-0001",
            transportPriority: [],
            autoHotspotWhenNoLan: false,
            cloudFallbackEnabled: nil,
            calendarSyncEnabled: nil,
            reminderSyncEnabled: nil,
            calendarSyncIntervalMinutes: nil,
            androidMicrophoneEnabled: nil,
            androidMicrophoneError: nil
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageSyncSettingsPhase15GoldenFixture() throws {
        let expected = try androidFixture("message_sync_settings_phase15_v1")
        let message = Message.syncSettings(
            historyLimit: 20,
            clipboardSyncEnabled: true,
            notificationsEnabled: true,
            disabledNotificationAppIds: [],
            updatedAt: 84,
            originDeviceId: "mac-0001",
            transportPriority: [],
            autoHotspotWhenNoLan: false,
            cloudFallbackEnabled: nil,
            calendarSyncEnabled: true,
            reminderSyncEnabled: false,
            calendarSyncIntervalMinutes: nil,
            androidMicrophoneEnabled: nil,
            androidMicrophoneError: nil
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageSyncSettingsCalendarIntervalGoldenFixture() throws {
        let expected = try androidFixture("message_sync_settings_interval_v1")
        let message = Message.syncSettings(
            historyLimit: 20,
            clipboardSyncEnabled: true,
            notificationsEnabled: true,
            disabledNotificationAppIds: [],
            updatedAt: 84,
            originDeviceId: "mac-0001",
            transportPriority: [],
            autoHotspotWhenNoLan: false,
            cloudFallbackEnabled: nil,
            calendarSyncEnabled: true,
            reminderSyncEnabled: false,
            calendarSyncIntervalMinutes: 15,
            androidMicrophoneEnabled: nil,
            androidMicrophoneError: nil
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageSyncSettingsCloudFallbackGoldenFixture() throws {
        let expected = try androidFixture("message_sync_settings_cloud_fallback_v1")
        let message = Message.syncSettings(
            historyLimit: 20,
            clipboardSyncEnabled: true,
            notificationsEnabled: true,
            disabledNotificationAppIds: [],
            updatedAt: 85,
            originDeviceId: "android-0001",
            transportPriority: [],
            autoHotspotWhenNoLan: false,
            cloudFallbackEnabled: false,
            calendarSyncEnabled: nil,
            reminderSyncEnabled: nil,
            calendarSyncIntervalMinutes: nil,
            androidMicrophoneEnabled: nil,
            androidMicrophoneError: nil
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageSyncSettingsOneTimeCodeGoldenFixture() throws {
        let expected = try androidFixture("message_sync_settings_one_time_code_v1")
        let message = Message.syncSettings(
            historyLimit: 20,
            clipboardSyncEnabled: true,
            notificationsEnabled: true,
            disabledNotificationAppIds: [],
            updatedAt: 85,
            originDeviceId: "android-0001",
            transportPriority: [],
            autoHotspotWhenNoLan: false,
            cloudFallbackEnabled: nil,
            calendarSyncEnabled: nil,
            reminderSyncEnabled: nil,
            calendarSyncIntervalMinutes: nil,
            androidMicrophoneEnabled: nil,
            androidMicrophoneError: nil,
            oneTimeCodeEnabled: true
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageCalendarSyncScheduleGoldenFixture() throws {
        let expected = try androidFixture("message_calendar_sync_schedule_v1")
        let message = Message.calendarSyncSchedule(nextSyncAt: 1_788_003_600_000)
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageNotificationAppCatalogGoldenFixture() throws {
        let expected = try androidFixture("message_notification_app_catalog_v1")
        let message = Message.notificationAppCatalog(
            catalogId: "catalog-0001",
            deviceName: "Galaxy S24",
            pageIndex: 0,
            pageCount: 1,
            apps: [
                NotificationAppInfo(
                    appId: "com.example.chat",
                    appName: "Chat App",
                    iconPng: Data([0x89, 0x50, 0x4e, 0x47])
                )
            ]
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageFileOfferGoldenFixture() throws {
        let expected = try androidFixture("message_file_offer_v1")
        let message = Message.fileOffer(
            transferId: "transfer-0001",
            fileName: "roadmap.pdf",
            mimeType: "application/pdf",
            sizeBytes: 4_194_304,
            downloadToken: "token-0001",
            serverPort: 57_997
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageFileResultGoldenFixture() throws {
        let expected = try androidFixture("message_file_result_v1")
        let message = Message.fileResult(transferId: "transfer-0001", success: true, error: nil)
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageStorageListRequestGoldenFixture() throws {
        let expected = try androidFixture("message_storage_list_request_v1")
        let message = Message.storageListRequest(
            requestId: "list-0001",
            directoryId: "dir-0001",
            offset: 250,
            limit: 250
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageStorageListResponseGoldenFixture() throws {
        let expected = try androidFixture("message_storage_list_response_v1")
        let message = Message.storageListResponse(
            requestId: "list-0001",
            directoryId: "dir-0001",
            parentDirectoryId: "volume-0001",
            directoryName: "Download",
            offset: 0,
            totalCount: 1,
            entries: [
                StorageEntry(
                    entryId: "file-0001",
                    name: "roadmap.pdf",
                    mimeType: "application/pdf",
                    sizeBytes: 4_194_304,
                    modifiedAt: 1_700_000_000_000,
                    isDirectory: false
                )
            ],
            error: nil
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageStorageDownloadRequestGoldenFixture() throws {
        let expected = try androidFixture("message_storage_download_request_v1")
        let message = Message.storageDownloadRequest(
            requestId: "download-0001",
            transferId: "transfer-0001",
            entryId: "file-0001",
            previewOnly: false,
            silent: false
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageStorageDownloadPreviewRequestGoldenFixture() throws {
        let expected = try androidFixture("message_storage_download_preview_request_v1")
        let message = Message.storageDownloadRequest(
            requestId: "preview-0001",
            transferId: "transfer-0001",
            entryId: "file-0001",
            previewOnly: true,
            silent: false
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageStorageDownloadSilentRequestGoldenFixture() throws {
        let expected = try androidFixture("message_storage_download_silent_request_v1")
        let message = Message.storageDownloadRequest(
            requestId: "import-0001",
            transferId: "transfer-0001",
            entryId: "file-0001",
            previewOnly: false,
            silent: true
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageStorageDownloadResultGoldenFixture() throws {
        let expected = try androidFixture("message_storage_download_result_v1")
        let message = Message.storageDownloadResult(
            requestId: "download-0001",
            transferId: "transfer-0001",
            success: true,
            error: nil
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageStorageThumbnailRequestGoldenFixture() throws {
        let expected = try androidFixture("message_storage_thumbnail_request_v1")
        let message = Message.storageThumbnailRequest(
            requestId: "thumbnail-0001",
            entryId: "file-0001",
            maxPixelSize: 320
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageStorageThumbnailResultGoldenFixture() throws {
        let expected = try androidFixture("message_storage_thumbnail_result_v1")
        let message = Message.storageThumbnailResult(
            requestId: "thumbnail-0001",
            entryId: "file-0001",
            imageData: Data([0xFF, 0xD8, 0xFF]),
            mimeType: "image/jpeg",
            error: nil
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageStorageMutationRequestGoldenFixture() throws {
        let expected = try androidFixture("message_storage_mutation_request_v1")
        let message = Message.storageMutationRequest(
            requestId: "mutation-0001",
            action: "copy",
            entryIds: ["file-0001", "file-0002"],
            destinationDirectoryId: "dir-0001",
            newName: ""
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageStorageMutationResultGoldenFixture() throws {
        let expected = try androidFixture("message_storage_mutation_result_v1")
        let message = Message.storageMutationResult(requestId: "mutation-0001", success: true, error: nil)
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageCalendarSnapshotRequestGoldenFixture() throws {
        let expected = try androidFixture("message_calendar_snapshot_request_v1")
        let message = Message.calendarSnapshotRequest(requestId: "calendar-request-0001")
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageCalendarSnapshotPageGoldenFixture() throws {
        let expected = try androidFixture("message_calendar_snapshot_page_v1")
        let message = Message.calendarSnapshotPage(
            syncId: "calendar-sync-0001", pageIndex: 0, pageCount: 1,
            generatedAt: 1_700_000_000_000,
            calendars: [CalendarInfo(calendarId: "work", title: "Work")],
            events: [CalendarEventInfo(
                eventId: "event-0001", calendarId: "work", calendarTitle: "Work",
                title: "Planning", notes: "Room 3", location: "Office",
                startAt: 1_700_003_600_000, endAt: 1_700_007_200_000,
                allDay: false, timeZoneId: "Europe/Moscow", updatedAt: 1_700_000_100_000
            )],
            error: nil
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageReminderSnapshotRequestGoldenFixture() throws {
        let expected = try androidFixture("message_reminder_snapshot_request_v1")
        let message = Message.reminderSnapshotRequest(requestId: "reminder-request-0001")
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageReminderSnapshotPageGoldenFixture() throws {
        let expected = try androidFixture("message_reminder_snapshot_page_v1")
        let message = Message.reminderSnapshotPage(
            syncId: "reminder-sync-0001", pageIndex: 0, pageCount: 1,
            generatedAt: 1_700_000_000_000,
            lists: [ReminderListInfo(listId: "personal", title: "Personal")],
            reminders: [ReminderInfo(
                reminderId: "reminder-0001", listId: "personal", listTitle: "Personal",
                title: "Buy milk", notes: "Two bottles", dueAt: 1_700_003_600_000,
                dueHasTime: true, dueTimeZoneId: "Europe/Moscow", completed: false,
                completedAt: nil, priority: 5, updatedAt: 1_700_000_100_000
            )],
            error: nil
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageContactListGoldenFixture() throws {
        let expected = try androidFixture("message_contact_list_v1")
        let message = Message.contactList(
            requestId: "contacts-0001",
            contacts: [ContactInfo(
                contactId: "contact-1", displayName: "Anna",
                phones: [ContactPhone(label: "Mobile", number: "+1 555 0100")]
            )], error: nil
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageSmsThreadGoldenFixture() throws {
        let expected = try androidFixture("message_sms_thread_v1")
        let message = Message.smsThread(
            requestId: "sms-0001", threadId: "thread-1", address: "+15550100",
            displayName: "Anna",
            messages: [SmsItem(messageId: "message-1", body: "Hello", timestamp: 1_700_000_000_000, outgoing: false)],
            error: nil
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testMessageCallStateGoldenFixture() throws {
        let expected = try androidFixture("message_call_state_v1")
        let message = Message.callState(
            state: "ringing",
            phoneNumber: "+15550100",
            displayName: "Anna",
            startedAt: 0,
            isDoNotDisturbActive: false
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
        XCTAssertEqual(try MessageCodec.decode(expected), message)
    }

    func testPairingPayloadGoldenFixture() throws {
        let expected = try androidFixture("pairing_payload_v1")

        let fingerprintBytes = (0...31).map { UInt8($0) }
        let nonceBytes = (32...63).map { UInt8($0) }
        let payload = try PairingPayload(
            protocolVersion: 1,
            macDeviceId: "mac-0001",
            macName: "MacBook Pro",
            macHost: "192.168.1.42",
            macPort: 53100,
            macCertFingerprint: HexColon.encode(fingerprintBytes),
            pairingNonce: HexColon.encode(nonceBytes),
            expiresAt: 1_700_000_000_000
        )
        XCTAssertEqual(payload.encoded(), expected)

        let decoded = try PairingPayload.decode(expected)
        XCTAssertEqual(decoded.macDeviceId, "mac-0001")
        XCTAssertEqual(decoded.macCertFingerprint, HexColon.encode(fingerprintBytes))
        XCTAssertEqual(decoded.pairingNonce, HexColon.encode(nonceBytes))
    }
    func testMessageSendMmsGoldenFixture() throws {
        let expected = try androidFixture("message_send_mms_v1")

        let message = Message.sendMms(
            requestId: "mms-0001",
            address: "+15551234567",
            text: "Photo from the Mac",
            downloadToken: "token-0001",
            fileName: "shot.jpg",
            mimeType: "image/jpeg",
            sizeBytes: 204_800,
            serverPort: 57_997
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
    }

    func testMessageContactSaveGoldenFixture() throws {
        let expected = try androidFixture("message_contact_save_v1")

        let message = Message.contactSave(
            requestId: "save-0001",
            contactId: "contact-0001",
            displayName: "Ada Lovelace",
            phones: [ContactPhone(label: "mobile", number: "+15551234567")]
        )
        XCTAssertEqual(MessageCodec.encode(message), expected)
    }

    func testMessagePlaceCallGoldenFixture() throws {
        let expected = try androidFixture("message_place_call_v1")

        let message = Message.placeCall(requestId: "call-0001", number: "+15551234567")
        XCTAssertEqual(MessageCodec.encode(message), expected)
    }

}
