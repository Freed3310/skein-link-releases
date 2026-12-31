package com.skeinlink.app

import com.skeinlink.core.protocol.Message
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class PeerSettingsSyncTest {
    @Test
    fun `new only starts at pairing and switching back keeps the original cutoff`() {
        val previous =
            Message.SyncSettings(
                historyLimit = 20,
                clipboardSyncEnabled = true,
                notificationsEnabled = true,
                disabledNotificationAppIds = emptyList(),
                updatedAt = 5,
                originDeviceId = "phone",
                mediaImportEnabled = true,
                mediaImportMode = "new",
                mediaImportSince = 456,
                oneTimeCodeEnabled = true,
            )
        val fresh = previous.forNewDesktop(pairedAt = 2000)
        assertEquals(2000L, fresh.mediaImportSince)
        assertEquals(true, fresh.mediaImportEnabled)
        assertEquals("new", fresh.mediaImportMode)
        assertEquals(false, fresh.oneTimeCodeEnabled)
        assertTrue(fresh.clipboardSyncEnabled)
        assertEquals(456L, previous.mediaImportSince)
        val all = previous.copy(mediaImportMode = "all")
        assertEquals(all.copy(oneTimeCodeEnabled = false), all.forNewDesktop(2000))
        val disabled = previous.copy(mediaImportEnabled = false)
        assertEquals(false, disabled.forNewDesktop(2000).mediaImportEnabled)
    }

    @Test
    fun `legacy message preserves local calendar and reminder switches`() {
        val message =
            Message.SyncSettings(
                historyLimit = 20,
                clipboardSyncEnabled = true,
                notificationsEnabled = true,
                disabledNotificationAppIds = emptyList(),
                updatedAt = 1,
                originDeviceId = "legacy-peer",
            )

        val snapshot =
            message.snapshot(
                currentCalendarSyncEnabled = true,
                currentReminderSyncEnabled = true,
                currentCloudFallbackEnabled = false,
            )

        assertTrue(snapshot.calendarSyncEnabled)
        assertTrue(snapshot.reminderSyncEnabled)
        assertFalse(snapshot.cloudFallbackEnabled)
    }

    @Test
    fun `explicit remote switches override local values`() {
        val message =
            Message.SyncSettings(
                historyLimit = 20,
                clipboardSyncEnabled = true,
                notificationsEnabled = true,
                disabledNotificationAppIds = emptyList(),
                updatedAt = 2,
                originDeviceId = "new-peer",
                cloudFallbackEnabled = false,
                calendarSyncEnabled = false,
                reminderSyncEnabled = true,
            )

        val snapshot =
            message.snapshot(
                currentCalendarSyncEnabled = true,
                currentReminderSyncEnabled = false,
                currentCloudFallbackEnabled = true,
            )

        assertFalse(snapshot.cloudFallbackEnabled)
        assertFalse(snapshot.calendarSyncEnabled)
        assertTrue(snapshot.reminderSyncEnabled)
    }

    @Test
    fun `invalid remote interval preserves the local interval`() {
        val message =
            Message.SyncSettings(
                historyLimit = 20,
                clipboardSyncEnabled = true,
                notificationsEnabled = true,
                disabledNotificationAppIds = emptyList(),
                updatedAt = 3,
                originDeviceId = "peer",
                calendarSyncIntervalMinutes = 2,
            )

        assertEquals(30, message.snapshot(currentCalendarSyncIntervalMinutes = 30).calendarSyncIntervalMinutes)
    }

    @Test
    fun `legacy message preserves local media import settings`() {
        val message =
            Message.SyncSettings(
                historyLimit = 20,
                clipboardSyncEnabled = true,
                notificationsEnabled = true,
                disabledNotificationAppIds = emptyList(),
                updatedAt = 4,
                originDeviceId = "legacy-peer",
            )
        val local = MediaImportSettings(enabled = true, mode = MediaImportMode.ALL, sinceMillis = 123)

        val snapshot = message.snapshot(currentMediaImport = local)

        assertTrue(snapshot.mediaImportEnabled)
        assertEquals("all", snapshot.mediaImportMode)
        assertEquals(123, snapshot.mediaImportSince)
    }

    @Test
    fun `remote media import mode and cutoff are applied`() {
        val message =
            Message.SyncSettings(
                historyLimit = 20,
                clipboardSyncEnabled = true,
                notificationsEnabled = true,
                disabledNotificationAppIds = emptyList(),
                updatedAt = 5,
                originDeviceId = "peer",
                mediaImportEnabled = true,
                mediaImportMode = "new",
                mediaImportSince = 456,
            )

        val snapshot = message.snapshot()

        assertTrue(snapshot.mediaImportEnabled)
        assertEquals("new", snapshot.mediaImportMode)
        assertEquals(456, snapshot.mediaImportSince)
    }

    @Test
    fun `remote code switch is independent and omitted legacy value preserves it`() {
        val legacy =
            Message.SyncSettings(
                historyLimit = 20,
                clipboardSyncEnabled = false,
                notificationsEnabled = false,
                disabledNotificationAppIds = emptyList(),
                updatedAt = 6,
                originDeviceId = "mac",
            )

        assertTrue(legacy.snapshot(currentOneTimeCodeEnabled = true).oneTimeCodeEnabled)
        assertFalse(
            legacy.copy(oneTimeCodeEnabled = false).snapshot(currentOneTimeCodeEnabled = true).oneTimeCodeEnabled,
        )
        val enabled = legacy.copy(oneTimeCodeEnabled = true).snapshot()
        assertTrue(enabled.oneTimeCodeEnabled)
        assertFalse(enabled.clipboardSyncEnabled)
        assertFalse(enabled.notificationsEnabled)
    }
}
