package com.skeinlink.features.notifications

import android.app.Notification
import android.app.NotificationManager
import android.content.pm.PackageManager
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import android.util.Log
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.launch
import java.util.concurrent.atomic.AtomicReference

private const val TAG = "SkeinNotificationListener"

class SkeinNotificationListenerService : NotificationListenerService() {
    private val serviceScope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private val settingsSnapshot = AtomicReference(NotificationMirrorSettings())
    private lateinit var forwardingPolicy: NotificationForwardingPolicy
    private lateinit var outbox: NotificationOutbox
    private lateinit var oneTimeCodeOutbox: OneTimeCodeOutbox

    override fun onCreate() {
        super.onCreate()
        NotificationActionRegistry.bind(this)
        forwardingPolicy = NotificationForwardingPolicy(applicationContext.packageName)
        outbox = NotificationOutbox.getInstance(applicationContext)
        oneTimeCodeOutbox = OneTimeCodeOutbox.getInstance(applicationContext)
        val settingsStore = NotificationMirrorSettingsStore.getInstance(applicationContext)
        serviceScope.launch {
            settingsStore.settings.collectLatest(settingsSnapshot::set)
        }
    }

    override fun onNotificationPosted(sbn: StatusBarNotification) {
        val candidate =
            sbn.toCandidate(
                packageManager = packageManager,
                isDoNotDisturbActive = isDoNotDisturbActive(),
            )
        val settings = settingsSnapshot.get()
        if (oneTimeCodeOutbox.enabled.value && forwardingPolicy.isEligible(candidate, settings.copy(enabled = true))) {
            val code =
                OneTimeCodeExtractor.extractNotification(
                    candidate.title.take(MAX_NOTIFICATION_TITLE_LENGTH),
                    candidate.body.take(MAX_NOTIFICATION_BODY_LENGTH),
                )
            if (code != null) {
                oneTimeCodeOutbox.offer(code)
                return
            }
        }
        val message = forwardingPolicy.toMessage(candidate, settings) ?: return
        if (outbox.offer(message)) {
            sbn.notification.contentIntent?.let { intent ->
                NotificationActionRegistry.remember(message.notificationId, intent)
            }
        }
    }

    override fun onListenerConnected() {
        super.onListenerConnected()
        MusicSessionBridge.attach(this)
    }

    override fun onListenerDisconnected() {
        MusicSessionBridge.detach(this)
        super.onListenerDisconnected()
    }

    override fun onDestroy() {
        MusicSessionBridge.detach(this)
        NotificationActionRegistry.unbind(this)
        serviceScope.cancel()
        super.onDestroy()
    }

    internal fun contentIntentFor(notificationId: String) =
        try {
            activeNotifications?.firstOrNull { it.key == notificationId }?.notification?.contentIntent
        } catch (error: SecurityException) {
            Log.w(TAG, "Could not inspect active notifications for a remote action", error)
            null
        }

    internal fun replyActionFor(notificationId: String): Notification.Action? {
        return try {
            val active = activeNotifications?.firstOrNull { it.key == notificationId } ?: return null
            val candidate =
                active.toCandidate(packageManager, isDoNotDisturbActive())
            if (forwardingPolicy.isEligible(candidate, settingsSnapshot.get())) {
                active.notification.freeFormReplyAction()
            } else {
                null
            }
        } catch (error: SecurityException) {
            Log.w(TAG, "Could not inspect active notification reply action", error)
            null
        }
    }

    internal fun quickActionFor(
        notificationId: String,
        action: String,
        sourcePostTime: Long,
    ): Notification.Action? =
        try {
            val active = activeNotifications?.firstOrNull { it.key == notificationId }
            if (active == null || active.postTime != sourcePostTime) {
                null
            } else {
                val candidate = active.toCandidate(packageManager, isDoNotDisturbActive())
                if (forwardingPolicy.isEligible(candidate, settingsSnapshot.get())) {
                    active.notification.semanticActionFor(action)
                } else {
                    null
                }
            }
        } catch (error: SecurityException) {
            Log.w(TAG, "Could not inspect active notification quick action", error)
            null
        }

    @Suppress("TooGenericExceptionCaught")
    internal fun dismissNotification(
        notificationId: String,
        sourcePostTime: Long,
    ): Boolean =
        try {
            val active = activeNotifications?.firstOrNull { it.key == notificationId }
            if (active == null) {
                false
            } else if (active.postTime != sourcePostTime || !active.isClearable) {
                false
            } else if (active.notification.semanticActionFor("mark_read") != null) {
                false
            } else {
                val candidate = active.toCandidate(packageManager, isDoNotDisturbActive())
                if (forwardingPolicy.isEligible(candidate, settingsSnapshot.get())) {
                    cancelNotification(active.key)
                    Log.i(TAG, "Dismissed active notification $notificationId from Mac")
                    true
                } else {
                    false
                }
            }
        } catch (error: SecurityException) {
            Log.w(TAG, "Could not dismiss active notification", error)
            false
        } catch (error: RuntimeException) {
            Log.w(TAG, "Active notification dismissal failed", error)
            false
        }
}

internal fun Notification.freeFormReplyAction(): Notification.Action? =
    actions?.firstOrNull { action ->
        action.actionIntent != null && action.remoteInputs?.any { it.allowFreeFormInput } == true
    }

internal fun Notification.semanticActionFor(action: String): Notification.Action? {
    val semantic =
        when (action) {
            "mark_read" -> Notification.Action.SEMANTIC_ACTION_MARK_AS_READ
            "archive" -> Notification.Action.SEMANTIC_ACTION_ARCHIVE
            else -> return null
        }
    return actions?.firstOrNull { it.semanticAction == semantic && it.actionIntent != null }
}

private fun StatusBarNotification.toCandidate(
    packageManager: PackageManager,
    isDoNotDisturbActive: Boolean,
): NotificationCandidate {
    val extras = notification.extras
    val title =
        extras.getCharSequence(Notification.EXTRA_TITLE_BIG)
            ?: extras.getCharSequence(Notification.EXTRA_TITLE)
    val body =
        extras.getCharSequence(Notification.EXTRA_BIG_TEXT)
            ?: extras.getCharSequence(Notification.EXTRA_TEXT)
            ?: extras.getCharSequenceArray(Notification.EXTRA_TEXT_LINES)?.joinToString("\n")

    return NotificationCandidate(
        notificationKey = key,
        packageName = packageName,
        appName = packageManager.resolveApplicationLabel(packageName),
        title = title?.toString().orEmpty(),
        body = body?.toString().orEmpty(),
        postTime = postTime,
        canOpenOnPhone = notification.contentIntent != null,
        canReply = notification.freeFormReplyAction() != null,
        canMarkRead = notification.semanticActionFor("mark_read") != null,
        canArchive = notification.semanticActionFor("archive") != null,
        isDoNotDisturbActive = isDoNotDisturbActive,
        isOngoing = isOngoing,
        isGroupSummary = notification.flags and Notification.FLAG_GROUP_SUMMARY != 0,
        isMediaNotification = notification.isMediaNotification(),
    )
}

private fun Notification.isMediaNotification(): Boolean {
    val template = extras.getString(Notification.EXTRA_TEMPLATE)
    return category == Notification.CATEGORY_TRANSPORT ||
        extras.containsKey(Notification.EXTRA_MEDIA_SESSION) ||
        template == Notification.MediaStyle::class.java.name ||
        template == Notification.DecoratedMediaCustomViewStyle::class.java.name
}

private fun NotificationListenerService.isDoNotDisturbActive(): Boolean =
    when (currentInterruptionFilter) {
        NotificationManager.INTERRUPTION_FILTER_PRIORITY,
        NotificationManager.INTERRUPTION_FILTER_ALARMS,
        NotificationManager.INTERRUPTION_FILTER_NONE,
        -> true
        NotificationManager.INTERRUPTION_FILTER_ALL,
        NotificationManager.INTERRUPTION_FILTER_UNKNOWN,
        -> false
        else -> false
    }

private fun PackageManager.resolveApplicationLabel(packageName: String): String =
    try {
        getApplicationLabel(getApplicationInfo(packageName, 0)).toString()
    } catch (e: PackageManager.NameNotFoundException) {
        Log.w(TAG, "Could not resolve app label for $packageName, falling back to the package name", e)
        packageName
    }
