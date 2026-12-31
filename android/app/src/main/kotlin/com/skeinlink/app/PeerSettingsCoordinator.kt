package com.skeinlink.app

import android.content.Context
import android.util.Log
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import com.skeinlink.core.protocol.TransportPriority
import com.skeinlink.core.transport.DeliveryPolicy
import com.skeinlink.core.transport.Transport
import com.skeinlink.core.transport.TransportRouter
import com.skeinlink.features.clipboard.ClipboardSyncSettingsStore
import com.skeinlink.features.clipboard.history.ALLOWED_HISTORY_LIMITS
import com.skeinlink.features.clipboard.history.ClipboardHistoryRepository
import com.skeinlink.features.media.AndroidMediaDeviceController
import com.skeinlink.features.notifications.NotificationMirrorSettings
import com.skeinlink.features.notifications.NotificationMirrorSettingsStore
import com.skeinlink.features.notifications.OneTimeCodeOutbox
import com.skeinlink.features.pairing.LocalDeviceIdentity
import com.skeinlink.features.pairing.PairedDeviceDataStore
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withTimeoutOrNull

private data class PeerSettingsEmission(
    val transport: Transport?,
    val historyLimit: Int,
    val clipboardSyncEnabled: Boolean,
    val notificationSettings: NotificationMirrorSettings,
    val transportPriority: List<String> = TransportPriority.DEFAULT,
    val autoHotspotWhenNoLan: Boolean = false,
    val cloudFallbackEnabled: Boolean = true,
    val relay: RelaySetting? = null,
    val calendarSyncEnabled: Boolean = false,
    val reminderSyncEnabled: Boolean = false,
    val calendarSyncIntervalMinutes: Int = CalendarSyncSettingsStore.DEFAULT_INTERVAL_MINUTES,
    val androidMicrophoneEnabled: Boolean = false,
    val androidMicrophoneError: String? = null,
    val mediaImport: MediaImportSettings = MediaImportSettings(),
    val oneTimeCodeEnabled: Boolean = false,
)

internal class PeerSettingsCoordinator(
    context: Context,
    private var historyRepository: ClipboardHistoryRepository,
    private val clipboardSettings: ClipboardSyncSettingsStore,
    private val notificationSettings: NotificationMirrorSettingsStore,
    private val calendarSettings: CalendarSyncSettingsStore,
    private val reminderSettings: ReminderSyncSettingsStore,
    private val localIdentity: LocalDeviceIdentity,
) {
    private val context = context.applicationContext
    private var versions = PeerSettingsVersionStore(this.context)

    fun selectProfile(
        namespace: String?,
        history: ClipboardHistoryRepository,
    ) {
        historyRepository = history
        versions = PeerSettingsVersionStore(context, namespace)
    }

    private val applyMutex = Mutex()

    private val applyingRemote = MutableStateFlow(false)
    private val mediaImportSettings = MediaImportSettingsStore.getInstance(context)
    private val oneTimeCodes = OneTimeCodeOutbox.getInstance(context)

    suspend fun sync(
        router: TransportRouter,
        sendMutex: Mutex,
    ) {
        val localOriginDeviceId = localIdentity.getOrCreateId()
        settingsFlow(router)
            .combine(applyingRemote) { emission, applying -> emission to applying }
            .collect { (emission, applying) ->
                if (emission.transport == null || applying) return@collect
                val message =
                    versions
                        .outgoingMessage(emission.snapshot(), localOriginDeviceId)
                        .withRelay(emission.relay)
                sendMutex.withLock {
                    router.send(MessageCodec.encode(message), DeliveryPolicy.LATEST_STATE)
                }
            }
    }

    suspend fun outgoingMessage(): Message.SyncSettings {
        val notifications = notificationSettings.settings.first()
        return versions
            .outgoingMessage(
                PeerSettingsSnapshot(
                    historyLimit = historyRepository.limit.first(),
                    clipboardSyncEnabled = clipboardSettings.enabled.first(),
                    notificationsEnabled = notifications.enabled,
                    disabledNotificationAppIds = notifications.disabledPackages,
                    transportPriority = TransportPriorityStore.order.value,
                    autoHotspotWhenNoLan = TransportPriorityStore.autoHotspotWhenNoLan.value,
                    cloudFallbackEnabled = TransportPriorityStore.cloudFallbackEnabled.value,
                    calendarSyncEnabled = calendarSettings.enabled.value,
                    reminderSyncEnabled = reminderSettings.enabled.value,
                    calendarSyncIntervalMinutes = calendarSettings.intervalMinutes.value,
                    androidMicrophoneEnabled = AndroidMediaDeviceController.state.value.microphoneEnabled,
                    androidMicrophoneError = AndroidMediaDeviceController.state.value.microphoneError,
                    mediaImportEnabled = mediaImportSettings.settings.value.enabled,
                    mediaImportMode = mediaImportSettings.settings.value.mode.wireValue,
                    mediaImportSince = mediaImportSettings.settings.value.sinceMillis,
                    oneTimeCodeEnabled = oneTimeCodes.enabled.value,
                ),
                localIdentity.getOrCreateId(),
            ).withRelay(TransportPriorityStore.relaySetting.value)
    }

    suspend fun apply(message: Message.SyncSettings): Boolean {
        if (message.historyLimit !in ALLOWED_HISTORY_LIMITS || message.originDeviceId.isBlank()) {
            Log.w(TAG, "Dropping invalid peer settings snapshot")
            return false
        }
        return applyMutex.withLock {
            applyingRemote.value = true
            try {
                val relayChanged =
                    TransportPriorityStore.applyRemoteRelay(
                        context,
                        message.relayAddress,
                        message.relayUpdatedAt,
                    )
                if (!versions.shouldApply(message)) return@withLock relayChanged
                val target =
                    message.snapshot(
                        currentCalendarSyncEnabled = calendarSettings.enabled.value,
                        currentReminderSyncEnabled = reminderSettings.enabled.value,
                        currentCalendarSyncIntervalMinutes = calendarSettings.intervalMinutes.value,
                        currentAndroidMicrophoneEnabled = AndroidMediaDeviceController.state.value.microphoneEnabled,
                        currentCloudFallbackEnabled = TransportPriorityStore.cloudFallbackEnabled.value,
                        currentMediaImport = mediaImportSettings.settings.value,
                        currentOneTimeCodeEnabled = oneTimeCodes.enabled.value,
                    )
                val ranCloudTransport = TransportPriorityStore.cloudFallbackEnabled.value
                applySnapshot(target)
                if (withTimeoutOrNull(APPLY_TIMEOUT_MILLIS) { awaitSnapshot(target) } == null) {
                    Log.w(TAG, "Peer settings did not converge in time; publishing the real state")
                }
                versions.recordRemote(message, target)
                relayChanged ||
                    ranCloudTransport != TransportPriorityStore.cloudFallbackEnabled.value
            } finally {
                applyingRemote.value = false
            }
        }
    }

    suspend fun restoreProfile(message: Message.SyncSettings) =
        applyMutex.withLock {
            val target =
                message.snapshot(
                    currentCalendarSyncEnabled = calendarSettings.enabled.value,
                    currentReminderSyncEnabled = reminderSettings.enabled.value,
                    currentCalendarSyncIntervalMinutes = calendarSettings.intervalMinutes.value,
                    currentAndroidMicrophoneEnabled = false,
                    currentCloudFallbackEnabled = TransportPriorityStore.cloudFallbackEnabled.value,
                    currentMediaImport = mediaImportSettings.settings.value,
                )
            applySnapshot(target.copy(androidMicrophoneEnabled = false))
        }

    private fun settingsFlow(router: TransportRouter) =
        combine(
            combine(
                router.activeTransport(payloadSize = 0, deliveryPolicy = DeliveryPolicy.LATEST_STATE),
                historyRepository.limit,
                clipboardSettings.enabled,
                notificationSettings.settings,
                oneTimeCodes.enabled,
            ) { transport, historyLimit, clipboardEnabled, notifications, codesEnabled ->
                PeerSettingsEmission(
                    transport,
                    historyLimit,
                    clipboardEnabled,
                    notifications,
                    oneTimeCodeEnabled = codesEnabled,
                )
            },
            TransportPriorityStore.order,
            TransportPriorityStore.autoHotspotWhenNoLan,
            TransportPriorityStore.cloudFallbackEnabled,
            TransportPriorityStore.relaySetting,
        ) { base, priority, autoHotspot, cloudFallbackEnabled, relay ->
            base.copy(
                transportPriority = priority,
                autoHotspotWhenNoLan = autoHotspot,
                cloudFallbackEnabled = cloudFallbackEnabled,
                relay = relay,
            )
        }.let { transportSettings ->
            combine(
                transportSettings,
                calendarSettings.enabled,
                reminderSettings.enabled,
                calendarSettings.intervalMinutes,
            ) { base, calendarEnabled, remindersEnabled, intervalMinutes ->
                base.copy(
                    calendarSyncEnabled = calendarEnabled,
                    reminderSyncEnabled = remindersEnabled,
                    calendarSyncIntervalMinutes = intervalMinutes,
                )
            }
        }.let { calendarSettingsFlow ->
            combine(calendarSettingsFlow, AndroidMediaDeviceController.state) { base, media ->
                base.copy(
                    androidMicrophoneEnabled = media.microphoneEnabled,
                    androidMicrophoneError = media.microphoneError,
                )
            }
        }.let { mediaDeviceFlow ->
            combine(mediaDeviceFlow, mediaImportSettings.settings) { base, mediaImport ->
                base.copy(mediaImport = mediaImport)
            }
        }

    private fun PeerSettingsEmission.snapshot() =
        PeerSettingsSnapshot(
            historyLimit = historyLimit,
            clipboardSyncEnabled = clipboardSyncEnabled,
            notificationsEnabled = notificationSettings.enabled,
            disabledNotificationAppIds = notificationSettings.disabledPackages,
            transportPriority = transportPriority,
            autoHotspotWhenNoLan = autoHotspotWhenNoLan,
            cloudFallbackEnabled = cloudFallbackEnabled,
            calendarSyncEnabled = calendarSyncEnabled,
            reminderSyncEnabled = reminderSyncEnabled,
            calendarSyncIntervalMinutes = calendarSyncIntervalMinutes,
            androidMicrophoneEnabled = androidMicrophoneEnabled,
            androidMicrophoneError = androidMicrophoneError,
            mediaImportEnabled = mediaImport.enabled,
            mediaImportMode = mediaImport.mode.wireValue,
            mediaImportSince = mediaImport.sinceMillis,
            oneTimeCodeEnabled = oneTimeCodeEnabled,
        )

    private suspend fun applySnapshot(target: PeerSettingsSnapshot) {
        oneTimeCodes.setEnabled(target.oneTimeCodeEnabled)
        historyRepository.setLimit(target.historyLimit)
        clipboardSettings.setEnabled(target.clipboardSyncEnabled)
        calendarSettings.setEnabled(target.calendarSyncEnabled)
        reminderSettings.setEnabled(target.reminderSyncEnabled)
        calendarSettings.setIntervalMinutes(target.calendarSyncIntervalMinutes)
        TransportPriorityStore.setOrder(context, target.transportPriority)
        TransportPriorityStore.setAutoHotspot(
            context,
            target.autoHotspotWhenNoLan && TransportPriorityStore.asksAboutAutoHotspot,
        )
        TransportPriorityStore.setCloudFallbackEnabled(context, target.cloudFallbackEnabled)
        notificationSettings.replace(
            NotificationMirrorSettings(target.notificationsEnabled, target.disabledNotificationAppIds),
        )
        mediaImportSettings.applyRemote(
            target.mediaImportEnabled,
            MediaImportMode.fromWire(target.mediaImportMode),
            target.mediaImportSince,
        )
        if (AndroidMediaDeviceController.state.value.microphoneEnabled != target.androidMicrophoneEnabled) {
            val device = PairedDeviceDataStore(context).load()
            if (device == null) {
                AndroidMediaDeviceController.setMicrophoneDesiredEnabled(target.androidMicrophoneEnabled)
            } else {
                AndroidMediaDeviceController.setMicrophoneEnabled(
                    context,
                    device,
                    target.androidMicrophoneEnabled,
                )
            }
        }
    }

    private suspend fun awaitSnapshot(target: PeerSettingsSnapshot) {
        val baseApplied =
            combine(
                historyRepository.limit,
                clipboardSettings.enabled,
                notificationSettings.settings,
                oneTimeCodes.enabled,
            ) { limit, clipboardEnabled, notifications, codesEnabled ->
                PeerSettingsSnapshot(
                    historyLimit = limit,
                    clipboardSyncEnabled = clipboardEnabled,
                    notificationsEnabled = notifications.enabled,
                    disabledNotificationAppIds = notifications.disabledPackages,
                    transportPriority = TransportPriorityStore.order.value,
                    autoHotspotWhenNoLan = TransportPriorityStore.autoHotspotWhenNoLan.value,
                    cloudFallbackEnabled = TransportPriorityStore.cloudFallbackEnabled.value,
                    oneTimeCodeEnabled = codesEnabled,
                )
            }
        combine(
            baseApplied,
            calendarSettings.enabled,
            reminderSettings.enabled,
            calendarSettings.intervalMinutes,
        ) { base, calendarEnabled, remindersEnabled, intervalMinutes ->
            base.copy(
                calendarSyncEnabled = calendarEnabled,
                reminderSyncEnabled = remindersEnabled,
                calendarSyncIntervalMinutes = intervalMinutes,
            )
        }.let { calendarSettingsFlow ->
            combine(calendarSettingsFlow, AndroidMediaDeviceController.state) { base, media ->
                base.copy(
                    androidMicrophoneEnabled = media.microphoneEnabled,
                )
            }
        }.let { mediaDeviceFlow ->
            combine(mediaDeviceFlow, mediaImportSettings.settings) { base, mediaImport ->
                base.copy(
                    mediaImportEnabled = mediaImport.enabled,
                    mediaImportMode = mediaImport.mode.wireValue,
                    mediaImportSince = mediaImport.sinceMillis,
                )
            }
        }.first { it.matchesApplied(target) }
    }

    private fun PeerSettingsSnapshot.matchesApplied(target: PeerSettingsSnapshot): Boolean =
        copy(androidMicrophoneError = null) ==
            target.copy(androidMicrophoneError = null)

    private companion object {
        const val TAG = "PeerSettings"

        const val APPLY_TIMEOUT_MILLIS = 5_000L
    }
}
