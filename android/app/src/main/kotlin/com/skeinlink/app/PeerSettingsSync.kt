package com.skeinlink.app

import android.content.Context
import android.graphics.Bitmap
import android.os.Build
import android.provider.Settings
import androidx.core.graphics.drawable.toBitmap
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.TransportPriority
import com.skeinlink.core.transport.TransportKind
import com.skeinlink.features.notifications.InstalledAppsRepository
import java.io.ByteArrayOutputStream
import java.util.UUID

private const val SETTINGS_SYNC_PREFS = "peer_settings_sync"
private const val HISTORY_LIMIT_KEY = "history_limit"
private const val CLIPBOARD_SYNC_ENABLED_KEY = "clipboard_sync_enabled"
private const val NOTIFICATIONS_ENABLED_KEY = "notifications_enabled"
private const val DISABLED_APPS_KEY = "disabled_apps"
private const val UPDATED_AT_KEY = "updated_at"
private const val ORIGIN_DEVICE_ID_KEY = "origin_device_id"
private const val TRANSPORT_PRIORITY_KEY = "transport_priority"
private const val AUTO_HOTSPOT_KEY = "auto_hotspot_when_no_lan"
private const val CLOUD_FALLBACK_KEY = "cloud_fallback_enabled"
private const val CALENDAR_SYNC_ENABLED_KEY = "calendar_sync_enabled"
private const val REMINDER_SYNC_ENABLED_KEY = "reminder_sync_enabled"
private const val CALENDAR_SYNC_INTERVAL_KEY = "calendar_sync_interval_minutes"
private const val ANDROID_MICROPHONE_ENABLED_KEY = "android_microphone_enabled"
private const val MEDIA_IMPORT_ENABLED_KEY = "media_import_enabled"
private const val MEDIA_IMPORT_MODE_KEY = "media_import_mode"
private const val ONE_TIME_CODE_ENABLED_KEY = "one_time_code_enabled"
private const val MEDIA_IMPORT_SINCE_KEY = "media_import_since"
private const val CATALOG_PAGE_TARGET_BYTES = 40 * 1024

private const val CATALOG_ICON_SIZE_PX = 128

internal data class PeerSettingsSnapshot(
    val historyLimit: Int,
    val clipboardSyncEnabled: Boolean,
    val notificationsEnabled: Boolean,
    val disabledNotificationAppIds: Set<String>,
    val transportPriority: List<String> = TransportPriority.DEFAULT,
    val autoHotspotWhenNoLan: Boolean = false,
    val cloudFallbackEnabled: Boolean = true,
    val calendarSyncEnabled: Boolean = false,
    val reminderSyncEnabled: Boolean = false,
    val calendarSyncIntervalMinutes: Int = CalendarSyncSettingsStore.DEFAULT_INTERVAL_MINUTES,
    val androidMicrophoneEnabled: Boolean = false,
    val androidMicrophoneError: String? = null,
    val mediaImportEnabled: Boolean = false,
    val mediaImportMode: String = MediaImportMode.NEW.wireValue,
    val mediaImportSince: Long = 0,
    val oneTimeCodeEnabled: Boolean = false,
)

internal class PeerSettingsVersionStore(
    context: Context,
    namespace: String? = null,
) {
    private val preferences =
        context.applicationContext.getSharedPreferences(SETTINGS_SYNC_PREFS + namespace.orEmpty(), Context.MODE_PRIVATE)

    @Synchronized
    fun outgoingMessage(
        snapshot: PeerSettingsSnapshot,
        localOriginDeviceId: String,
    ): Message.SyncSettings {
        val stored = storedSnapshot()
        if (stored != snapshot) {
            val nextTimestamp = maxOf(System.currentTimeMillis(), preferences.getLong(UPDATED_AT_KEY, 0L) + 1L)
            persist(snapshot, nextTimestamp, localOriginDeviceId)
        }
        return Message.SyncSettings(
            historyLimit = snapshot.historyLimit,
            clipboardSyncEnabled = snapshot.clipboardSyncEnabled,
            notificationsEnabled = snapshot.notificationsEnabled,
            disabledNotificationAppIds = snapshot.disabledNotificationAppIds.sorted(),
            updatedAt = preferences.getLong(UPDATED_AT_KEY, 0L),
            originDeviceId = preferences.getString(ORIGIN_DEVICE_ID_KEY, localOriginDeviceId) ?: localOriginDeviceId,
            transportPriority = snapshot.transportPriority,
            autoHotspotWhenNoLan = snapshot.autoHotspotWhenNoLan,
            cloudFallbackEnabled = snapshot.cloudFallbackEnabled,
            calendarSyncEnabled = snapshot.calendarSyncEnabled,
            reminderSyncEnabled = snapshot.reminderSyncEnabled,
            calendarSyncIntervalMinutes = snapshot.calendarSyncIntervalMinutes,
            androidMicrophoneEnabled = snapshot.androidMicrophoneEnabled,
            androidMicrophoneError = snapshot.androidMicrophoneError,
            mediaImportEnabled = snapshot.mediaImportEnabled,
            mediaImportMode = snapshot.mediaImportMode,
            mediaImportSince = snapshot.mediaImportSince,
            oneTimeCodeEnabled = snapshot.oneTimeCodeEnabled,
        )
    }

    @Synchronized
    fun shouldApply(message: Message.SyncSettings): Boolean {
        val localTimestamp = preferences.getLong(UPDATED_AT_KEY, 0L)
        val localOrigin = preferences.getString(ORIGIN_DEVICE_ID_KEY, "").orEmpty()
        return message.updatedAt > localTimestamp ||
            (message.updatedAt == localTimestamp && message.originDeviceId > localOrigin)
    }

    @Synchronized
    fun recordRemote(
        message: Message.SyncSettings,
        resolvedSnapshot: PeerSettingsSnapshot = message.snapshot(),
    ) {
        persist(resolvedSnapshot, message.updatedAt, message.originDeviceId)
    }

    private fun storedSnapshot(): PeerSettingsSnapshot? {
        if (!preferences.contains(HISTORY_LIMIT_KEY)) return null
        return PeerSettingsSnapshot(
            historyLimit = preferences.getInt(HISTORY_LIMIT_KEY, 20),
            clipboardSyncEnabled = preferences.getBoolean(CLIPBOARD_SYNC_ENABLED_KEY, true),
            notificationsEnabled = preferences.getBoolean(NOTIFICATIONS_ENABLED_KEY, true),
            disabledNotificationAppIds = preferences.getStringSet(DISABLED_APPS_KEY, emptySet()).orEmpty().toSet(),
            transportPriority =
                preferences
                    .getString(TRANSPORT_PRIORITY_KEY, null)
                    ?.split(',')
                    ?.filter(String::isNotBlank)
                    ?.let(TransportPriority::normalize)
                    ?: TransportPriority.DEFAULT,
            autoHotspotWhenNoLan = preferences.getBoolean(AUTO_HOTSPOT_KEY, false),
            cloudFallbackEnabled = preferences.getBoolean(CLOUD_FALLBACK_KEY, true),
            calendarSyncEnabled = preferences.getBoolean(CALENDAR_SYNC_ENABLED_KEY, false),
            reminderSyncEnabled = preferences.getBoolean(REMINDER_SYNC_ENABLED_KEY, false),
            calendarSyncIntervalMinutes =
                preferences.getInt(CALENDAR_SYNC_INTERVAL_KEY, CalendarSyncSettingsStore.DEFAULT_INTERVAL_MINUTES),
            androidMicrophoneEnabled = preferences.getBoolean(ANDROID_MICROPHONE_ENABLED_KEY, false),
            mediaImportEnabled = preferences.getBoolean(MEDIA_IMPORT_ENABLED_KEY, false),
            mediaImportMode =
                preferences.getString(MEDIA_IMPORT_MODE_KEY, MediaImportMode.NEW.wireValue)
                    ?: MediaImportMode.NEW.wireValue,
            mediaImportSince = preferences.getLong(MEDIA_IMPORT_SINCE_KEY, 0),
            oneTimeCodeEnabled = preferences.getBoolean(ONE_TIME_CODE_ENABLED_KEY, false),
        )
    }

    private fun persist(
        snapshot: PeerSettingsSnapshot,
        updatedAt: Long,
        originDeviceId: String,
    ) {
        preferences
            .edit()
            .putInt(HISTORY_LIMIT_KEY, snapshot.historyLimit)
            .putBoolean(CLIPBOARD_SYNC_ENABLED_KEY, snapshot.clipboardSyncEnabled)
            .putBoolean(NOTIFICATIONS_ENABLED_KEY, snapshot.notificationsEnabled)
            .putStringSet(DISABLED_APPS_KEY, snapshot.disabledNotificationAppIds.toSet())
            .putLong(UPDATED_AT_KEY, updatedAt)
            .putString(ORIGIN_DEVICE_ID_KEY, originDeviceId)
            .putString(TRANSPORT_PRIORITY_KEY, snapshot.transportPriority.joinToString(","))
            .putBoolean(AUTO_HOTSPOT_KEY, snapshot.autoHotspotWhenNoLan)
            .putBoolean(CLOUD_FALLBACK_KEY, snapshot.cloudFallbackEnabled)
            .putBoolean(CALENDAR_SYNC_ENABLED_KEY, snapshot.calendarSyncEnabled)
            .putBoolean(REMINDER_SYNC_ENABLED_KEY, snapshot.reminderSyncEnabled)
            .putInt(CALENDAR_SYNC_INTERVAL_KEY, snapshot.calendarSyncIntervalMinutes)
            .putBoolean(ANDROID_MICROPHONE_ENABLED_KEY, snapshot.androidMicrophoneEnabled)
            .putBoolean(MEDIA_IMPORT_ENABLED_KEY, snapshot.mediaImportEnabled)
            .putString(MEDIA_IMPORT_MODE_KEY, snapshot.mediaImportMode)
            .putLong(MEDIA_IMPORT_SINCE_KEY, snapshot.mediaImportSince)
            .putBoolean(ONE_TIME_CODE_ENABLED_KEY, snapshot.oneTimeCodeEnabled)
            .apply()
    }
}

internal fun Message.SyncSettings.snapshot(
    currentCalendarSyncEnabled: Boolean = false,
    currentReminderSyncEnabled: Boolean = false,
    currentCalendarSyncIntervalMinutes: Int = CalendarSyncSettingsStore.DEFAULT_INTERVAL_MINUTES,
    currentAndroidMicrophoneEnabled: Boolean = false,
    currentCloudFallbackEnabled: Boolean = true,
    currentMediaImport: MediaImportSettings = MediaImportSettings(),
    currentOneTimeCodeEnabled: Boolean = false,
): PeerSettingsSnapshot =
    PeerSettingsSnapshot(
        historyLimit = historyLimit,
        clipboardSyncEnabled = clipboardSyncEnabled,
        notificationsEnabled = notificationsEnabled,
        disabledNotificationAppIds = disabledNotificationAppIds.toSet(),
        transportPriority =
            transportPriority.takeIf { it.isNotEmpty() }?.let(TransportPriority::normalize)
                ?: TransportPriority.DEFAULT,
        autoHotspotWhenNoLan = autoHotspotWhenNoLan,
        cloudFallbackEnabled = cloudFallbackEnabled ?: currentCloudFallbackEnabled,
        calendarSyncEnabled = calendarSyncEnabled ?: currentCalendarSyncEnabled,
        reminderSyncEnabled = reminderSyncEnabled ?: currentReminderSyncEnabled,
        calendarSyncIntervalMinutes =
            calendarSyncIntervalMinutes
                ?.takeIf(CalendarSyncSettingsStore.ALLOWED_INTERVAL_MINUTES::contains)
                ?: currentCalendarSyncIntervalMinutes,
        androidMicrophoneEnabled = androidMicrophoneEnabled ?: currentAndroidMicrophoneEnabled,
        mediaImportEnabled = mediaImportEnabled ?: currentMediaImport.enabled,
        mediaImportMode = mediaImportMode?.takeIf { it == "all" || it == "new" } ?: currentMediaImport.mode.wireValue,
        mediaImportSince = mediaImportSince?.takeIf { it >= 0 } ?: currentMediaImport.sinceMillis,
        oneTimeCodeEnabled = oneTimeCodeEnabled ?: currentOneTimeCodeEnabled,
    )

internal fun buildNotificationAppCatalog(context: Context): List<Message.NotificationAppCatalog> {
    val items =
        InstalledAppsRepository(context).load().map { app ->
            Message.NotificationAppInfo(
                appId = app.packageName,
                appName = app.label,
                iconPng =
                    app.icon
                        ?.let { drawable ->
                            ByteArrayOutputStream().use { output ->
                                drawable
                                    .toBitmap(CATALOG_ICON_SIZE_PX, CATALOG_ICON_SIZE_PX, Bitmap.Config.ARGB_8888)
                                    .compress(Bitmap.CompressFormat.PNG, 100, output)
                                output.toByteArray()
                            }
                        } ?: byteArrayOf(),
            )
        }

    val pages = mutableListOf<MutableList<Message.NotificationAppInfo>>()
    var currentPage = mutableListOf<Message.NotificationAppInfo>()
    var currentBytes = 0
    items.forEach { item ->
        val estimatedBytes = item.iconPng.size + item.appId.length + item.appName.length + 256
        if (currentPage.isNotEmpty() && currentBytes + estimatedBytes > CATALOG_PAGE_TARGET_BYTES) {
            pages += currentPage
            currentPage = mutableListOf()
            currentBytes = 0
        }
        currentPage += item
        currentBytes += estimatedBytes
    }
    if (currentPage.isNotEmpty() || pages.isEmpty()) pages += currentPage

    val catalogId = UUID.randomUUID().toString()
    val deviceName = androidDeviceName(context)
    return pages.mapIndexed { pageIndex, apps ->
        Message.NotificationAppCatalog(
            catalogId = catalogId,
            deviceName = deviceName,
            pageIndex = pageIndex,
            pageCount = pages.size,
            apps = apps,
        )
    }
}

internal fun androidDeviceName(context: Context): String =
    Settings.Global
        .getString(context.contentResolver, Settings.Global.DEVICE_NAME)
        ?.takeIf(String::isNotBlank)
        ?: Build.MODEL.takeIf(String::isNotBlank)
        ?: "Android"

internal fun shouldSendCatalog(
    kind: TransportKind,
    lastSentAt: Long?,
    now: Long,
): Boolean = kind != TransportKind.CLOUD || lastSentAt == null || now - lastSentAt >= 300_000L
