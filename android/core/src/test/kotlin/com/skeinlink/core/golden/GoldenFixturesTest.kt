package com.skeinlink.core.golden

import com.skeinlink.core.pairing.LanPairingPreparation
import com.skeinlink.core.pairing.LanPeerActivation
import com.skeinlink.core.pairing.LanPeerCheckResult
import com.skeinlink.core.pairing.LanPeerCheckWire
import com.skeinlink.core.pairing.PairingPayload
import com.skeinlink.core.pairing.PairingPayloadCodec
import com.skeinlink.core.pairing.pairingBleDiscoveryUuid
import com.skeinlink.core.pairing.toHexFingerprint
import com.skeinlink.core.pairing.toHexNonce
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.io.IOException

class GoldenFixturesTest {
    private val fixturesDir = File("src/test/resources/golden")

    @Test
    fun `LAN peer check reads the Swift hello and result fixtures`() {
        val challenge = ByteArray(32) { it.toByte() }
        val (macId, receivedChallenge) = LanPeerCheckWire.readHello(readPeerCheckFixture("hello"))
        assertEquals("mac-0001", macId)
        assertArrayEquals(challenge, receivedChallenge)
        assertArrayEquals(readPeerCheckFixture("proof"), LanPeerCheckWire.proof(receivedChallenge))
        assertEquals(
            LanPeerCheckResult.ENROLLED,
            LanPeerCheckWire.readResult(readPeerCheckFixture("enrolled"), receivedChallenge),
        )
        assertEquals(
            LanPeerCheckResult.NOT_ENROLLED,
            LanPeerCheckWire.readResult(readPeerCheckFixture("not_enrolled"), receivedChallenge),
        )
    }

    private fun readPeerCheckFixture(name: String): ByteArray {
        val hex = fixturesDir.resolve("lan-peer-check/$name.hex").readText().trim()
        return hex.chunked(2).map { it.toInt(16).toByte() }.toByteArray()
    }

    @Test
    fun `revocation agrees with Swift and rejects a different challenge`() {
        val challenge = ByteArray(32) { it.toByte() }
        val nonce = ByteArray(32) { (it + 32).toByte() }
        assertArrayEquals(readPeerCheckFixture("revoke_legacy"), LanPeerCheckWire.revoke(challenge, null))
        assertArrayEquals(readPeerCheckFixture("revoke_modern"), LanPeerCheckWire.revoke(challenge, nonce))
        assertTrue(LanPeerCheckWire.readRevocation(readPeerCheckFixture("revoked"), challenge))
        assertThrows(IOException::class.java) {
            LanPeerCheckWire.readRevocation(readPeerCheckFixture("revoked"), nonce)
        }
    }

    @Test
    fun `LAN enrollment and activation agree with Swift fixtures`() {
        val challenge = ByteArray(32) { it.toByte() }
        val nonce = ByteArray(32) { (it + 32).toByte() }
        val androidKey = ByteArray(32) { (it + 64).toByte() }
        val macKey = ByteArray(32) { (it + 96).toByte() }
        assertArrayEquals(
            readPeerCheckFixture("prepare"),
            LanPeerCheckWire.prepare(challenge, nonce, androidKey, macKey),
        )
        assertArrayEquals(readPeerCheckFixture("abort"), LanPeerCheckWire.abort(challenge, nonce))
        assertEquals(
            LanPairingPreparation.PREPARED,
            LanPeerCheckWire.readPreparation(readPeerCheckFixture("prepared"), challenge),
        )
        assertThrows(IOException::class.java) {
            LanPeerCheckWire.readPreparation(readPeerCheckFixture("prepared"), nonce)
        }

        val activation = LanPeerActivation("mac-0001", nonce.toHexNonce(), 37, ByteArray(0))
        assertArrayEquals(readPeerCheckFixture("activate"), activation.request(challenge))
        assertArrayEquals(
            readPeerCheckFixture("ble_discovery"),
            pairingBleDiscoveryUuid(nonce.toHexNonce())
                .toString()
                .replace("-", "")
                .chunked(2)
                .map { it.toInt(16).toByte() }
                .toByteArray(),
        )
    }

    private fun checkGolden(
        name: String,
        bytes: ByteArray,
    ) {
        val file = File(fixturesDir, name)
        val hex = bytes.joinToString("") { "%02x".format(it) }
        if (System.getProperty(UPDATE_GOLDENS_PROPERTY) == "true") {
            file.parentFile.mkdirs()
            file.writeText(hex)
        }
        assertTrue(
            "Missing golden fixture $file — normal tests never create protocol baselines. " +
                "Run ./gradlew :core:updateGoldenFixtures only for an intentional wire-format change.",
            file.exists(),
        )
        assertEquals(
            "Wire format for $name changed — this breaks compatibility with any Swift " +
                "implementation built against the checked-in fixture. If the change is " +
                "intentional, run ./gradlew :core:updateGoldenFixtures and review the diff.",
            file.readText().trim(),
            hex,
        )
    }

    @Test
    fun `remote scanner modes and PDF reference keep stable wire format`() {
        checkGolden(
            "message_remote_scan_code_v1.hex",
            MessageCodec.encode(Message.RemoteScanRequest("scan-1", 1_700_000_060_000)),
        )
        checkGolden(
            "message_remote_scan_document_v1.hex",
            MessageCodec.encode(Message.RemoteScanRequest("scan-1", 1_700_000_600_000, "document")),
        )
        checkGolden(
            "message_remote_scan_pdf_v1.hex",
            MessageCodec.encode(Message.RemoteScanResult("scan-1", "document", "PDF", "scan-1")),
        )
    }

    @Test
    fun `PairingPayload v1 golden fixture`() {
        val payload =
            PairingPayload(
                protocolVersion = 1,
                macDeviceId = "mac-0001",
                macName = "MacBook Pro",
                macHost = "192.168.1.42",
                macPort = 53100,
                macCertFingerprint = ByteArray(32) { it.toByte() }.toHexFingerprint(),
                pairingNonce = ByteArray(32) { (it + 32).toByte() }.toHexNonce(),
                expiresAt = 1_700_000_000_000L,
            )
        checkGolden("pairing_payload_v1.hex", PairingPayloadCodec.encode(payload))
    }

    @Test
    fun `Message Clipboard golden fixture`() {
        val message =
            Message.Clipboard(
                text = "hello",
                timestamp = 1_700_000_000_000L,
                eventId = "evt-0001",
                originDeviceId = "mac-0001",
            )
        checkGolden("message_clipboard_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message ClipboardImage golden fixture`() {
        val message =
            Message.ClipboardImage(
                data = byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47, 0x01, 0x02),
                mimeType = "image/png",
                timestamp = 1_700_000_000_000L,
                eventId = "evt-image-0001",
                originDeviceId = "android-0001",
            )
        checkGolden("message_clipboard_image_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message Notification golden fixture`() {
        val message =
            Message.Notification(
                appId = "com.example.chat",
                appName = "Chat App",
                title = "New message",
                body = "Hey there",
                timestamp = 1_700_000_000_000L,
            )
        checkGolden("message_notification_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message reply-capable Notification golden fixture`() {
        val message =
            Message.Notification(
                appId = "com.example.chat",
                appName = "Chat App",
                title = "New message",
                body = "Hey there",
                timestamp = 1_700_000_000_000L,
                notificationId = "notification-key",
                canOpenOnPhone = true,
                canReply = true,
            )
        checkGolden("message_notification_reply_capable_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message NotificationReply golden fixtures`() {
        checkGolden(
            "message_notification_reply_v1.hex",
            MessageCodec.encode(Message.NotificationReply("notification-key", "reply-1", 1_700_000_000_000L, "Hello")),
        )
        checkGolden(
            "message_notification_reply_result_v1.hex",
            MessageCodec.encode(Message.NotificationReplyResult("reply-1", accepted = true)),
        )
    }

    @Test
    fun `Message OneTimeCode golden fixture`() {
        val message =
            Message.OneTimeCode(
                code = "123456",
                requestId = "otp-0001",
                createdAt = 1_700_000_000_000L,
                expiresAt = 1_700_000_180_000L,
            )
        checkGolden("message_one_time_code_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message SyncFolderBatch golden fixture`() {
        val message =
            Message.SyncFolderBatch(
                batchId = "sync-batch-0001",
                originDeviceId = "android-device",
                createdAt = 1_700_000_000_000L,
                entries =
                    listOf(
                        Message.SyncFolderEntry(
                            relativePath = "Documents/hello.txt",
                            sizeBytes = 5,
                            modifiedAt = 1_700_000_000_000L,
                            sha256 = "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824",
                            versionId = "version-0001",
                        ),
                    ),
            )
        checkGolden("message_sync_folder_batch_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message PeerStatus golden fixture`() {
        val message = Message.PeerStatus(batteryLevel = 82, timestamp = 1_700_000_000_000L)
        checkGolden("message_peer_status_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `minimal remote control keeps wire format`() {
        val message = Message.RemoteControl(requestId = "", action = "mac_probe")

        checkGolden("message_remote_control_minimal_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message Unpair golden fixture`() {
        checkGolden("message_unpair_v1.hex", MessageCodec.encode(Message.Unpair))
    }

    @Test
    fun `Message SyncSettings golden fixture`() {
        val message =
            Message.SyncSettings(
                historyLimit = 50,
                clipboardSyncEnabled = false,
                notificationsEnabled = false,
                disabledNotificationAppIds = listOf("com.example.chat"),
                updatedAt = 42L,
                originDeviceId = "android-0001",
            )
        checkGolden("message_sync_settings_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message SyncSettings phase 15 golden fixture`() {
        val message =
            Message.SyncSettings(
                historyLimit = 20,
                clipboardSyncEnabled = true,
                notificationsEnabled = true,
                disabledNotificationAppIds = emptyList(),
                updatedAt = 84L,
                originDeviceId = "mac-0001",
                calendarSyncEnabled = true,
                reminderSyncEnabled = false,
            )
        checkGolden("message_sync_settings_phase15_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message SyncSettings calendar interval golden fixture`() {
        val message =
            Message.SyncSettings(
                historyLimit = 20,
                clipboardSyncEnabled = true,
                notificationsEnabled = true,
                disabledNotificationAppIds = emptyList(),
                updatedAt = 84L,
                originDeviceId = "mac-0001",
                calendarSyncEnabled = true,
                reminderSyncEnabled = false,
                calendarSyncIntervalMinutes = 15,
            )
        checkGolden("message_sync_settings_interval_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message SyncSettings cloud fallback golden fixture`() {
        val message =
            Message.SyncSettings(
                historyLimit = 20,
                clipboardSyncEnabled = true,
                notificationsEnabled = true,
                disabledNotificationAppIds = emptyList(),
                updatedAt = 85L,
                originDeviceId = "android-0001",
                cloudFallbackEnabled = false,
            )
        checkGolden("message_sync_settings_cloud_fallback_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message SyncSettings one time code golden fixture`() {
        val message =
            Message.SyncSettings(
                historyLimit = 20,
                clipboardSyncEnabled = true,
                notificationsEnabled = true,
                disabledNotificationAppIds = emptyList(),
                updatedAt = 85L,
                originDeviceId = "android-0001",
                oneTimeCodeEnabled = true,
            )
        checkGolden("message_sync_settings_one_time_code_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message CalendarSyncSchedule golden fixture`() {
        val message = Message.CalendarSyncSchedule(nextSyncAt = 1_788_003_600_000L)
        checkGolden("message_calendar_sync_schedule_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message NotificationAppCatalog golden fixture`() {
        val message =
            Message.NotificationAppCatalog(
                catalogId = "catalog-0001",
                deviceName = "Galaxy S24",
                pageIndex = 0,
                pageCount = 1,
                apps =
                    listOf(
                        Message.NotificationAppInfo(
                            appId = "com.example.chat",
                            appName = "Chat App",
                            iconPng = byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47),
                        ),
                    ),
            )
        checkGolden("message_notification_app_catalog_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message FileOffer golden fixture`() {
        val message =
            Message.FileOffer(
                transferId = "transfer-0001",
                fileName = "roadmap.pdf",
                mimeType = "application/pdf",
                sizeBytes = 4_194_304L,
                downloadToken = "token-0001",
                serverPort = 57_997,
            )
        checkGolden("message_file_offer_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message FileResult golden fixture`() {
        val message = Message.FileResult(transferId = "transfer-0001", success = true)
        checkGolden("message_file_result_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message StorageListRequest golden fixture`() {
        val message =
            Message.StorageListRequest(
                requestId = "list-0001",
                directoryId = "dir-0001",
                offset = 250,
                limit = 250,
            )
        checkGolden("message_storage_list_request_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message StorageListResponse golden fixture`() {
        val message =
            Message.StorageListResponse(
                requestId = "list-0001",
                directoryId = "dir-0001",
                parentDirectoryId = "volume-0001",
                directoryName = "Download",
                offset = 0,
                totalCount = 1,
                entries =
                    listOf(
                        Message.StorageEntry(
                            entryId = "file-0001",
                            name = "roadmap.pdf",
                            mimeType = "application/pdf",
                            sizeBytes = 4_194_304,
                            modifiedAt = 1_700_000_000_000,
                            isDirectory = false,
                        ),
                    ),
            )
        checkGolden("message_storage_list_response_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message StorageDownloadRequest golden fixture`() {
        val message =
            Message.StorageDownloadRequest(
                requestId = "download-0001",
                transferId = "transfer-0001",
                entryId = "file-0001",
            )
        checkGolden("message_storage_download_request_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message preview StorageDownloadRequest golden fixture`() {
        val message =
            Message.StorageDownloadRequest(
                requestId = "preview-0001",
                transferId = "transfer-0001",
                entryId = "file-0001",
                previewOnly = true,
            )
        checkGolden("message_storage_download_preview_request_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message silent StorageDownloadRequest golden fixture`() {
        val message =
            Message.StorageDownloadRequest(
                requestId = "import-0001",
                transferId = "transfer-0001",
                entryId = "file-0001",
                silent = true,
            )
        checkGolden("message_storage_download_silent_request_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message StorageDownloadResult golden fixture`() {
        val message =
            Message.StorageDownloadResult(
                requestId = "download-0001",
                transferId = "transfer-0001",
                success = true,
            )
        checkGolden("message_storage_download_result_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message StorageThumbnailRequest golden fixture`() {
        val message =
            Message.StorageThumbnailRequest(
                requestId = "thumbnail-0001",
                entryId = "file-0001",
                maxPixelSize = 320,
            )
        checkGolden("message_storage_thumbnail_request_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message StorageThumbnailResult golden fixture`() {
        val message =
            Message.StorageThumbnailResult(
                requestId = "thumbnail-0001",
                entryId = "file-0001",
                imageData = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte()),
            )
        checkGolden("message_storage_thumbnail_result_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message StorageMutationRequest golden fixture`() {
        val message =
            Message.StorageMutationRequest(
                requestId = "mutation-0001",
                action = "copy",
                entryIds = listOf("file-0001", "file-0002"),
                destinationDirectoryId = "dir-0001",
            )
        checkGolden("message_storage_mutation_request_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message StorageMutationResult golden fixture`() {
        val message = Message.StorageMutationResult(requestId = "mutation-0001", success = true)
        checkGolden("message_storage_mutation_result_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message CalendarSnapshotRequest golden fixture`() {
        val message = Message.CalendarSnapshotRequest(requestId = "calendar-request-0001")
        checkGolden("message_calendar_snapshot_request_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message CalendarSnapshotPage golden fixture`() {
        val message =
            Message.CalendarSnapshotPage(
                syncId = "calendar-sync-0001",
                pageIndex = 0,
                pageCount = 1,
                generatedAt = 1_700_000_000_000L,
                calendars = listOf(Message.CalendarInfo("work", "Work")),
                events =
                    listOf(
                        Message.CalendarEventInfo(
                            eventId = "event-0001",
                            calendarId = "work",
                            calendarTitle = "Work",
                            title = "Planning",
                            notes = "Room 3",
                            location = "Office",
                            startAt = 1_700_003_600_000L,
                            endAt = 1_700_007_200_000L,
                            timeZoneId = "Europe/Moscow",
                            updatedAt = 1_700_000_100_000L,
                        ),
                    ),
            )
        checkGolden("message_calendar_snapshot_page_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message ReminderSnapshotRequest golden fixture`() {
        val message = Message.ReminderSnapshotRequest(requestId = "reminder-request-0001")
        checkGolden("message_reminder_snapshot_request_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message ReminderSnapshotPage golden fixture`() {
        val message =
            Message.ReminderSnapshotPage(
                syncId = "reminder-sync-0001",
                pageIndex = 0,
                pageCount = 1,
                generatedAt = 1_700_000_000_000L,
                lists = listOf(Message.ReminderListInfo("personal", "Personal")),
                reminders =
                    listOf(
                        Message.ReminderInfo(
                            reminderId = "reminder-0001",
                            listId = "personal",
                            listTitle = "Personal",
                            title = "Buy milk",
                            notes = "Two bottles",
                            dueAt = 1_700_003_600_000L,
                            dueHasTime = true,
                            dueTimeZoneId = "Europe/Moscow",
                            priority = 5,
                            updatedAt = 1_700_000_100_000L,
                        ),
                    ),
            )
        checkGolden("message_reminder_snapshot_page_v1.hex", MessageCodec.encode(message))
    }

    private companion object {
        const val UPDATE_GOLDENS_PROPERTY = "skeinlink.updateGoldenFixtures"
    }

    @Test
    fun `Message SendMms golden fixture`() {
        val message =
            Message.SendMms(
                requestId = "mms-0001",
                address = "+15551234567",
                text = "Photo from the Mac",
                downloadToken = "token-0001",
                fileName = "shot.jpg",
                mimeType = "image/jpeg",
                sizeBytes = 204_800,
                serverPort = 57_997,
            )
        checkGolden("message_send_mms_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message ContactSave golden fixture`() {
        val message =
            Message.ContactSave(
                requestId = "save-0001",
                contactId = "contact-0001",
                displayName = "Ada Lovelace",
                phones = listOf(Message.ContactPhone(label = "mobile", number = "+15551234567")),
            )
        checkGolden("message_contact_save_v1.hex", MessageCodec.encode(message))
    }

    @Test
    fun `Message PlaceCall golden fixture`() {
        val message = Message.PlaceCall(requestId = "call-0001", number = "+15551234567")
        checkGolden("message_place_call_v1.hex", MessageCodec.encode(message))
    }
}
