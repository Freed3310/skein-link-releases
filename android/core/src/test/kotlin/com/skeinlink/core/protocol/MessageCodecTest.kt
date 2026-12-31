package com.skeinlink.core.protocol

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

class MessageCodecTest {
    @Test
    fun `round-trips a Clipboard message`() {
        val message =
            Message.Clipboard(
                text = "hello from Mac",
                timestamp = 12345L,
                eventId = "evt-1",
                originDeviceId = "mac-1",
            )

        assertEquals(message, MessageCodec.decode(MessageCodec.encode(message)))
    }

    @Test
    fun `round-trips a ClipboardImage as a CBOR byte string`() {
        val image = byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47, 0x01, 0x02)
        val encoded =
            MessageCodec.encode(
                Message.ClipboardImage(
                    data = image,
                    mimeType = "image/png",
                    timestamp = 12345L,
                    eventId = "evt-image-1",
                    originDeviceId = "android-1",
                ),
            )
        val decoded = MessageCodec.decode(encoded) as Message.ClipboardImage

        assertArrayEquals(image, decoded.data)
        assertEquals("image/png", decoded.mimeType)
        assertEquals("evt-image-1", decoded.eventId)
        assertEquals("android-1", decoded.originDeviceId)
        assertTrue(encoded.containsSubsequence(byteArrayOf(0x46) + image))
    }

    @Test
    fun `round-trips a Notification message`() {
        val message =
            Message.Notification(
                appId = "com.example.chat",
                appName = "Chat App",
                title = "New message",
                body = "Hey there",
                timestamp = 999L,
                notificationId = "notification-key",
                canOpenOnPhone = true,
                canReply = true,
                canMarkRead = true,
                canArchive = true,
                isDoNotDisturbActive = true,
            )

        assertEquals(message, MessageCodec.decode(MessageCodec.encode(message)))
    }

    @Test
    fun `round-trips a NotificationAction message`() {
        val message = Message.NotificationAction(notificationId = "notification-key")

        assertEquals(message, MessageCodec.decode(MessageCodec.encode(message)))
    }

    @Test
    fun `round-trips a live notification reply and result`() {
        val reply = Message.NotificationReply("notification-key", "reply-1", 1_700_000_000_000L, "Hello from Mac")
        val result = Message.NotificationReplyResult("reply-1", accepted = true)

        assertEquals(reply, MessageCodec.decode(MessageCodec.encode(reply)))
        assertEquals(result, MessageCodec.decode(MessageCodec.encode(result)))
    }

    @Test
    fun `round-trips semantic notification actions and result`() {
        val action =
            Message.NotificationQuickAction(
                "notification-key",
                "action-1",
                1_700_000_000_000L,
                1_699_999_999_000L,
                "mark_read",
            )
        val result = Message.NotificationQuickActionResult("action-1", accepted = true)

        assertEquals(action, MessageCodec.decode(MessageCodec.encode(action)))
        assertEquals(result, MessageCodec.decode(MessageCodec.encode(result)))
    }

    @Test
    fun `round-trips a live one-time code`() {
        val message =
            Message.OneTimeCode(
                code = "123456",
                requestId = "otp-1",
                createdAt = 1_700_000_000_000L,
                expiresAt = 1_700_000_180_000L,
            )

        assertEquals(message, MessageCodec.decode(MessageCodec.encode(message)))
    }

    @Test
    fun `round-trips live music state and command`() {
        val state =
            Message.MusicState(
                sessionId = "com.example.player:123",
                packageName = "com.example.player",
                appName = "Player",
                title = "Song",
                artist = "Artist",
                isPlaying = true,
                canPlayPause = true,
                canSkipPrevious = false,
                canSkipNext = true,
                canLike = true,
                canDislike = true,
                isLiked = true,
                canSeekTo = true,
                canSetVolume = true,
                volumeLevel = 8,
                volumeMin = 0,
                volumeMax = 25,
                positionMs = 5_000,
                durationMs = 180_000,
                artworkJpeg = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte(), 0xD9.toByte()),
            )
        val command = Message.MusicCommand(state.sessionId, "music-1", 1_700_000_000_000L, "next")
        val seek = Message.MusicCommand(state.sessionId, "music-2", 1_700_000_000_000L, "seek", positionMs = 64_000)
        val volume = Message.MusicCommand(state.sessionId, "music-3", 1_700_000_000_000L, "volume", volumeLevel = 12)

        val decodedState = MessageCodec.decode(MessageCodec.encode(state)) as Message.MusicState
        assertEquals(state.copy(artworkJpeg = decodedState.artworkJpeg), decodedState)
        assertArrayEquals(state.artworkJpeg, decodedState.artworkJpeg)
        assertEquals(command, MessageCodec.decode(MessageCodec.encode(command)))
        assertEquals(seek, MessageCodec.decode(MessageCodec.encode(seek)))
        assertEquals(volume, MessageCodec.decode(MessageCodec.encode(volume)))
    }

    @Test
    fun `round-trips a synchronized folder batch`() {
        val message =
            Message.SyncFolderBatch(
                batchId = "batch-1",
                originDeviceId = "android-1",
                createdAt = 1_700_000_000_000L,
                entries =
                    listOf(
                        Message.SyncFolderEntry(
                            relativePath = "Docs/note.txt",
                            sizeBytes = 5,
                            modifiedAt = 1_700_000_000_000L,
                            sha256 = "a".repeat(64),
                            versionId = "version-1",
                        ),
                        Message.SyncFolderEntry(
                            relativePath = "old.txt",
                            sizeBytes = 0,
                            modifiedAt = 1_700_000_010_000L,
                            baseSha256 = "b".repeat(64),
                            versionId = "version-2",
                            deleted = true,
                        ),
                    ),
            )

        assertEquals(message, MessageCodec.decode(MessageCodec.encode(message)))
    }

    @Test
    fun `round-trips a PeerStatus message with a null battery level`() {
        val message = Message.PeerStatus(batteryLevel = null, timestamp = 1L)

        assertEquals(message, MessageCodec.decode(MessageCodec.encode(message)))
    }

    @Test
    fun `round-trips peer power and phone mode state and command`() {
        val status = Message.PeerStatus(72, 123L, true, false, true, "vibrate")
        val command = Message.PhoneModeCommand("request-1", 123L, "ringer", "silent")

        assertEquals(status, MessageCodec.decode(MessageCodec.encode(status)))
        assertEquals(command, MessageCodec.decode(MessageCodec.encode(command)))
    }

    @Test
    fun `round-trips live phone finder messages`() {
        val messages =
            listOf(
                Message.FindPhoneCommand(requestId = "find-1", action = "start"),
                Message.FindPhoneCommand(requestId = "stop-1", action = "stop", sessionId = "find-1"),
                Message.FindPhoneState(requestId = "find-1", sessionId = "find-1", active = true),
                Message.FindPhoneState(
                    requestId = "stop-1",
                    sessionId = "find-1",
                    active = false,
                    error = "not_active",
                ),
            )

        messages.forEach { assertEquals(it, MessageCodec.decode(MessageCodec.encode(it))) }
    }

    @Test
    fun `round-trips BLE identity as a CBOR byte string compatible with the Mac peer`() {
        val key = ByteArray(32) { it.toByte() }

        val encoded = MessageCodec.encode(Message.BleIdentity(key))
        val decoded = MessageCodec.decode(encoded) as Message.BleIdentity

        assertArrayEquals(key, decoded.staticPublicKey)
        assertTrue(encoded.containsSubsequence(byteArrayOf(0x58, 0x20) + key))
    }

    @Test
    fun `round-trips a one-shot cloud data tunnel request`() {
        val message = Message.DataTunnelOpen(service = "files", requestId = "tunnel-1")

        assertEquals(message, MessageCodec.decode(MessageCodec.encode(message)))
    }

    @Test
    fun `round-trips an Unpair control message`() {
        assertEquals(Message.Unpair, MessageCodec.decode(MessageCodec.encode(Message.Unpair)))
    }

    @Test
    fun `round-trips a mirror request`() {
        val message = Message.MirrorRequest(requestId = "mirror-request-1", direction = "mac_to_android")

        assertEquals(message, MessageCodec.decode(MessageCodec.encode(message)))
    }

    @Test
    fun `round-trips mirror state`() {
        val message =
            Message.MirrorState(
                direction = "mac_to_android",
                state = "streaming",
                startedAt = 1_234,
                deviceName = "MacBook Pro",
            )

        assertEquals(message, MessageCodec.decode(MessageCodec.encode(message)))
    }

    @Test
    fun `round-trips explicit hotspot state`() {
        listOf(true, false).forEach { active ->
            val message = Message.HotspotStatus(active)
            assertEquals(message, MessageCodec.decode(MessageCodec.encode(message)))
        }
    }

    @Test
    fun `round-trips a preview-only storage download request`() {
        val message =
            Message.StorageDownloadRequest(
                requestId = "preview-request-1",
                transferId = "preview-transfer-1",
                entryId = "file-1",
                previewOnly = true,
            )

        assertEquals(message, MessageCodec.decode(MessageCodec.encode(message)))
    }

    @Test
    fun `round-trips a silent media import download request`() {
        val message =
            Message.StorageDownloadRequest(
                requestId = "import-request-1",
                transferId = "import-transfer-1",
                entryId = "photo-1",
                silent = true,
            )

        assertEquals(message, MessageCodec.decode(MessageCodec.encode(message)))
    }

    @Test
    fun `round-trips media import cutoff and insertion time`() {
        val request =
            Message.StorageListRequest(
                requestId = "media-page",
                directoryId = "media:all",
                offset = 100,
                limit = 100,
                mediaSyncSince = 1_700_000_000_000,
            )
        val entry =
            Message.StorageEntry(
                entryId = "photo-1",
                name = "photo.jpg",
                mimeType = "image/jpeg",
                sizeBytes = 42,
                modifiedAt = 50,
                isDirectory = false,
                addedAt = 60,
            )

        val response = Message.StorageListResponse("media-page", "media:all", "", "Photos", 100, 101, listOf(entry))

        assertEquals(request, MessageCodec.decode(MessageCodec.encode(request)))
        assertEquals(response, MessageCodec.decode(MessageCodec.encode(response)))
    }

    @Test
    fun `round-trips data permissions and a targeted storage upload`() {
        val messages =
            listOf(
                Message.DataPermissionStatusRequest("permission-1"),
                Message.DataPermissionStatus("permission-1", files = true, photos = false, contacts = true),
                Message.OpenAppSettings,
                Message.StorageUploadRequest(
                    requestId = "upload-1",
                    transferId = "transfer-1",
                    destinationDirectoryId = "folder-1",
                    fileName = "photo.jpg",
                    mimeType = "image/jpeg",
                    sizeBytes = 42,
                    downloadToken = "token-1",
                    serverPort = 57_997,
                ),
                Message.StorageUploadResult("upload-1", "transfer-1", success = true),
            )

        messages.forEach { assertEquals(it, MessageCodec.decode(MessageCodec.encode(it))) }
    }

    @Test
    fun `round-trips a normalized remote control gesture and result`() {
        val gesture =
            Message.RemoteControl(
                requestId = "gesture-1",
                action = "swipe",
                startX = 1_250,
                startY = 2_500,
                endX = 8_750,
                endY = 7_500,
                durationMs = 320,
                text = "Привет",
            )
        val result = Message.RemoteControlResult(requestId = "gesture-1", accepted = false, error = "disabled")

        assertEquals(gesture, MessageCodec.decode(MessageCodec.encode(gesture)))
        assertEquals(result, MessageCodec.decode(MessageCodec.encode(result)))
    }

    @Test
    fun `round-trips synchronized peer settings`() {
        val message =
            Message.SyncSettings(
                historyLimit = 50,
                clipboardSyncEnabled = false,
                notificationsEnabled = false,
                disabledNotificationAppIds = listOf("com.example.chat", "com.example.mail"),
                updatedAt = 42L,
                originDeviceId = "mac-1",
                cloudFallbackEnabled = false,
                calendarSyncEnabled = true,
                reminderSyncEnabled = false,
                mediaImportEnabled = true,
                mediaImportMode = "new",
                mediaImportSince = 1_700_000_000_000,
            )

        assertEquals(message, MessageCodec.decode(MessageCodec.encode(message)))
    }

    @Test
    fun `carries Android media device state and failure reasons`() {
        val message =
            Message.SyncSettings(
                historyLimit = 50,
                clipboardSyncEnabled = true,
                notificationsEnabled = true,
                disabledNotificationAppIds = emptyList(),
                updatedAt = 1L,
                originDeviceId = "android-1",
                androidMicrophoneEnabled = false,
                androidMicrophoneError = "permission_required",
                androidCameraEnabled = true,
                androidCameraError = "direct_transport_required",
            )

        val decoded = MessageCodec.decode(MessageCodec.encode(message)) as Message.SyncSettings

        assertEquals("permission_required", decoded.androidMicrophoneError)
        assertEquals(true, decoded.androidCameraEnabled)
        assertEquals("direct_transport_required", decoded.androidCameraError)
        assertEquals(message, decoded)
    }

    @Test
    fun `reads settings from a peer that predates Android media device fields`() {
        val older =
            Message.SyncSettings(
                historyLimit = 50,
                clipboardSyncEnabled = true,
                notificationsEnabled = true,
                disabledNotificationAppIds = emptyList(),
                updatedAt = 1L,
                originDeviceId = "mac-1",
            )

        val decoded = MessageCodec.decode(MessageCodec.encode(older)) as Message.SyncSettings

        assertEquals(null, decoded.androidMicrophoneError)
        assertEquals(null, decoded.androidCameraEnabled)
        assertEquals(null, decoded.androidCameraError)
    }

    @Test
    fun `round-trips the authoritative calendar sync deadline`() {
        val message = Message.CalendarSyncSchedule(nextSyncAt = 1_788_003_600_000L)

        assertEquals(message, MessageCodec.decode(MessageCodec.encode(message)))
    }

    @Test
    fun `round-trips a paged calendar snapshot`() {
        val message =
            Message.CalendarSnapshotPage(
                syncId = "calendar-sync-1",
                pageIndex = 1,
                pageCount = 3,
                generatedAt = 1_788_000_000_000L,
                calendars = listOf(Message.CalendarInfo("work-calendar", "Работа")),
                events =
                    listOf(
                        Message.CalendarEventInfo(
                            eventId = "event-42:1788003600000",
                            calendarId = "work-calendar",
                            calendarTitle = "Работа",
                            title = "Планирование",
                            notes = "Комната 3",
                            location = "Москва",
                            startAt = 1_788_003_600_000L,
                            endAt = 1_788_007_200_000L,
                            timeZoneId = "Europe/Moscow",
                            updatedAt = 1_788_000_100_000L,
                        ),
                    ),
            )

        assertEquals(message, MessageCodec.decode(MessageCodec.encode(message)))
    }

    @Test
    fun `round-trips a paged reminder snapshot`() {
        val message =
            Message.ReminderSnapshotPage(
                syncId = "reminder-sync-1",
                pageIndex = 0,
                pageCount = 2,
                generatedAt = 1_788_000_000_000L,
                lists = listOf(Message.ReminderListInfo("home", "Дом")),
                reminders =
                    listOf(
                        Message.ReminderInfo(
                            reminderId = "reminder-42",
                            listId = "home",
                            listTitle = "Дом",
                            title = "Полить цветы",
                            notes = "На балконе",
                            dueAt = 1_788_003_600_000L,
                            dueHasTime = true,
                            dueTimeZoneId = "Europe/Moscow",
                            completed = true,
                            completedAt = 1_788_003_000_000L,
                            priority = 1,
                            updatedAt = 1_788_000_100_000L,
                        ),
                    ),
            )

        assertEquals(message, MessageCodec.decode(MessageCodec.encode(message)))
    }

    @Test
    fun `round-trips a phase 11 contact list with a photo`() {
        val photo = byteArrayOf(0x01, 0x02, 0x03)
        val message =
            Message.ContactList(
                requestId = "contacts-1",
                contacts =
                    listOf(
                        Message.ContactInfo(
                            contactId = "42",
                            displayName = "Анна Ковалёва",
                            phones = listOf(Message.ContactPhone("Mobile", "+7 916 555-04-12")),
                            photoThumbnail = photo,
                        ),
                    ),
            )
        val encoded = MessageCodec.encode(message)
        val actual = MessageCodec.decode(encoded) as Message.ContactList

        assertTrue(encoded.containsSubsequence(byteArrayOf(0x43, 0x01, 0x02, 0x03)))
        assertEquals(
            message.contacts.single().copy(photoThumbnail = null),
            actual.contacts.single().copy(photoThumbnail = null),
        )
        assertArrayEquals(photo, actual.contacts.single().photoThumbnail)
    }

    @Test
    fun `round-trips phase 11 SMS messages and call controls`() {
        val photo = byteArrayOf(0x01, 0x02, 0x03)
        val conversations =
            Message.SmsThreads(
                requestId = "threads-1",
                threads =
                    listOf(
                        Message.SmsConversation(
                            threadId = "7",
                            address = "+79165550412",
                            displayName = "Анна Ковалёва",
                            preview = "Буду к семи",
                            timestamp = 123L,
                            unreadCount = 0,
                            photoThumbnail = photo,
                        ),
                    ),
            )
        val thread =
            Message.SmsThread(
                requestId = "thread-1",
                threadId = "7",
                address = "+79165550412",
                displayName = "Анна Ковалёва",
                messages = listOf(Message.SmsItem("99", "Буду к семи", 123L, outgoing = false)),
            )
        val call = Message.CallState("active", "+79165550412", "Анна Ковалёва", 456L, true)
        val action = Message.CallAction("call-1", "hang_up")

        listOf<Message>(conversations, thread, call, action).forEach { message ->
            val encoded = MessageCodec.encode(message)
            val decoded = MessageCodec.decode(encoded)
            if (message is Message.SmsThreads) {
                assertTrue(encoded.containsSubsequence(byteArrayOf(0x43, 0x01, 0x02, 0x03)))
                val actual = decoded as Message.SmsThreads
                assertEquals(
                    message.threads.single().copy(photoThumbnail = null),
                    actual.threads.single().copy(photoThumbnail = null),
                )
                assertArrayEquals(photo, actual.threads.single().photoThumbnail)
            } else {
                assertEquals(message, decoded)
            }
        }
    }

    @Test
    fun `round-trips phase 11 mutation messages and MMS thumbnail`() {
        val contact =
            Message.ContactInfo("42", "Анна", listOf(Message.ContactPhone("Mobile", "+79160000000")))
        val messages: List<Message> =
            listOf(
                Message.ContactSaveResult("save-1", "42", true, contact),
                Message.ContactDelete("delete-contact-1", "42"),
                Message.ContactDeleteResult("delete-contact-1", "42", true),
                Message.SmsDelete("delete-sms-1", "mms:64"),
                Message.SmsDeleteResult("delete-sms-1", "mms:64", true),
            )
        messages.forEach { message ->
            assertEquals(message, MessageCodec.decode(MessageCodec.encode(message)))
        }

        val thumbnail = byteArrayOf(1, 2, 3, 4)
        val item = Message.SmsItem("mms:64", "Фото", 123L, true, thumbnail, "image/jpeg", "photo.jpg")
        val encoded = MessageCodec.encode(Message.SmsThread("thread", "7", "+7", "Анна", listOf(item)))
        val decoded =
            (
                MessageCodec.decode(
                    encoded,
                ) as Message.SmsThread
            ).messages.single()
        assertTrue(encoded.containsSubsequence(byteArrayOf(0x44, 0x01, 0x02, 0x03, 0x04)))
        assertEquals(item.copy(attachmentData = null), decoded.copy(attachmentData = null))
        assertArrayEquals(thumbnail, decoded.attachmentData)
    }

    @Test
    fun `round-trips an app catalog page with PNG icon bytes`() {
        val icon = byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47)
        val encoded =
            MessageCodec.encode(
                Message.NotificationAppCatalog(
                    catalogId = "catalog-1",
                    deviceName = "Galaxy S24",
                    pageIndex = 0,
                    pageCount = 1,
                    apps =
                        listOf(
                            Message.NotificationAppInfo(
                                appId = "com.example.chat",
                                appName = "Chat",
                                iconPng = icon,
                            ),
                        ),
                ),
            )
        val decoded = MessageCodec.decode(encoded) as Message.NotificationAppCatalog

        assertEquals("Galaxy S24", decoded.deviceName)
        assertEquals("com.example.chat", decoded.apps.single().appId)
        assertArrayEquals(icon, decoded.apps.single().iconPng)
    }

    @Test
    fun `preserves the concrete Message subtype through the sealed interface`() {
        val message: Message = Message.Clipboard(text = "x", timestamp = 0L, eventId = "e", originDeviceId = "d")

        val decoded = MessageCodec.decode(MessageCodec.encode(message))

        assertTrue("expected Message.Clipboard, got ${decoded::class}", decoded is Message.Clipboard)
    }

    @Test
    fun `round-trips live remote scanner messages`() {
        val messages =
            listOf(
                Message.RemoteScanRequest("scan-1", 1_700_000_060_000),
                Message.RemoteScanRequest("document-1", 1_700_000_600_000, mode = "document"),
                Message.RemoteScanResult("document-1", "document", "PDF", "document-1"),
                Message.RemoteScanResult("scan-1", "url", "QR_CODE", "https://skein.link"),
                Message.RemoteScanResult("scan-2", error = "expired"),
            )

        messages.forEach { message ->
            assertEquals(message, MessageCodec.decode(MessageCodec.encode(message)))
        }
    }

    @Test
    fun `round-trips live link handoff`() {
        val message = Message.LinkHandoff("link-1", "https://example.com/path?q=1", 1_700_000_000_000)
        assertEquals(message, MessageCodec.decode(MessageCodec.encode(message)))
    }

    @Test
    fun `rejects an unsupported message envelope version`() {
        val bytes =
            MessageCodec.encodeForVersion(
                Message.PeerStatus(batteryLevel = 50, timestamp = 1L),
                CURRENT_MESSAGE_ENVELOPE_VERSION + 1,
            )

        val exception =
            assertThrows(UnsupportedMessageEnvelopeVersion::class.java) {
                MessageCodec.decode(bytes)
            }

        assertEquals(CURRENT_MESSAGE_ENVELOPE_VERSION + 1, exception.foundVersion)
    }

    @Test
    fun `document cancellation preserves request identity on the wire`() {
        val cancel = Message.RemoteScanRequest("8fd4d87a-1ae0-47fa-911f-9fc1ae3f8427", 1700000000000, "cancel_document")
        assertEquals(cancel, MessageCodec.decode(MessageCodec.encode(cancel)))
    }
}

private fun ByteArray.containsSubsequence(expected: ByteArray): Boolean =
    indices.any { start ->
        start + expected.size <= size && expected.indices.all { offset -> this[start + offset] == expected[offset] }
    }
