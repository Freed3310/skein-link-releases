package com.skeinlink.features.notifications

import android.app.ActivityOptions
import android.app.PendingIntent
import android.app.RemoteInput
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.Bundle
import android.util.Log
import java.lang.ref.WeakReference

private const val TAG = "NotificationAction"
private const val MAX_ACTIONS = 256
private const val MAX_REPLY_REQUESTS = 256
private const val REPLY_TTL_MS = 3 * 60 * 1_000L
private const val MAX_REPLY_LENGTH = 4_096

data class NotificationReplyDispatchResult(
    val accepted: Boolean,
    val error: String = "",
)

internal object NotificationReplyRules {
    fun isValid(
        notificationId: String,
        requestId: String,
        createdAt: Long,
        text: String,
        now: Long,
    ): Boolean =
        notificationId.isNotBlank() &&
            requestId.length in 1..128 &&
            createdAt in (now - REPLY_TTL_MS)..(now + 30_000L) &&
            text.isNotBlank() &&
            text.length <= MAX_REPLY_LENGTH
}

internal object NotificationQuickActionRules {
    fun isValid(
        notificationId: String,
        requestId: String,
        createdAt: Long,
        sourcePostTime: Long,
        action: String,
        now: Long,
    ): Boolean =
        notificationId.isNotBlank() &&
            requestId.length in 1..128 &&
            createdAt in (now - REPLY_TTL_MS)..(now + 30_000L) &&
            sourcePostTime > 0 &&
            action in setOf("mark_read", "archive", "close")
}

private data class CachedReplyResult(
    val expiresAt: Long,
    val result: NotificationReplyDispatchResult,
)

object NotificationActionRegistry {
    private val intents = LinkedHashMap<String, PendingIntent>(MAX_ACTIONS, 0.75f, true)
    private val recentReplies = LinkedHashMap<String, CachedReplyResult>(MAX_REPLY_REQUESTS, 0.75f, true)
    private val recentQuickActions = LinkedHashMap<String, CachedReplyResult>(MAX_REPLY_REQUESTS, 0.75f, true)
    private var listener = WeakReference<SkeinNotificationListenerService>(null)

    @Synchronized
    internal fun bind(service: SkeinNotificationListenerService) {
        listener = WeakReference(service)
    }

    @Synchronized
    internal fun unbind(service: SkeinNotificationListenerService) {
        if (listener.get() === service) listener.clear()
    }

    @Synchronized
    fun remember(
        notificationId: String,
        intent: PendingIntent,
    ) {
        if (notificationId.isBlank()) return
        intents[notificationId] = intent
        while (intents.size > MAX_ACTIONS) {
            intents.remove(intents.entries.first().key)
        }
    }

    @Synchronized
    fun open(
        context: Context,
        notificationId: String,
    ): Boolean {
        val intent = intents[notificationId] ?: listener.get()?.contentIntentFor(notificationId) ?: return false
        return try {
            if (Build.VERSION.SDK_INT >= 34) {
                val backgroundStartMode =
                    if (Build.VERSION.SDK_INT >= 36) {
                        ActivityOptions.MODE_BACKGROUND_ACTIVITY_START_ALLOW_ALWAYS
                    } else {
                        @Suppress("DEPRECATION")
                        ActivityOptions.MODE_BACKGROUND_ACTIVITY_START_ALLOWED
                    }
                val options =
                    ActivityOptions
                        .makeBasic()
                        .setPendingIntentBackgroundActivityStartMode(backgroundStartMode)
                        .toBundle()
                intent.send(context, 0, null, null, null, null, options)
            } else {
                intent.send()
            }
            Log.i(TAG, "Opened source notification action $notificationId")
            true
        } catch (error: PendingIntent.CanceledException) {
            intents.remove(notificationId)
            Log.w(TAG, "Source notification action is no longer valid", error)
            false
        }
    }

    @Synchronized
    fun reply(
        context: Context,
        notificationId: String,
        requestId: String,
        createdAt: Long,
        text: String,
    ): NotificationReplyDispatchResult {
        val now = System.currentTimeMillis()
        return if (NotificationReplyRules.isValid(notificationId, requestId, createdAt, text, now)) {
            dispatchReply(context, notificationId, requestId, text, now)
        } else {
            NotificationReplyDispatchResult(false, "invalid_request")
        }
    }

    @Suppress("TooGenericExceptionCaught")
    private fun dispatchReply(
        context: Context,
        notificationId: String,
        requestId: String,
        text: String,
        now: Long,
    ): NotificationReplyDispatchResult {
        recentReplies.entries.removeAll { it.value.expiresAt <= now }
        val cached = recentReplies[requestId]
        if (cached != null) return cached.result
        val action = listener.get()?.replyActionFor(notificationId)
        val remoteInput = action?.remoteInputs?.firstOrNull { it.allowFreeFormInput }
        val result =
            if (action?.actionIntent == null || remoteInput == null) {
                NotificationReplyDispatchResult(false, "not_available")
            } else {
                try {
                    val fillInIntent = Intent()
                    val values = Bundle().apply { putCharSequence(remoteInput.resultKey, text) }
                    RemoteInput.addResultsToIntent(arrayOf(remoteInput), fillInIntent, values)
                    RemoteInput.setResultsSource(fillInIntent, RemoteInput.SOURCE_FREE_FORM_INPUT)
                    action.actionIntent.send(context, 0, fillInIntent)
                    Log.i(TAG, "Dispatched reply to active notification $notificationId")
                    NotificationReplyDispatchResult(true)
                } catch (error: PendingIntent.CanceledException) {
                    Log.w(TAG, "Source notification reply action was canceled", error)
                    NotificationReplyDispatchResult(false, "not_available")
                } catch (error: SecurityException) {
                    Log.w(TAG, "Source notification refused remote reply", error)
                    NotificationReplyDispatchResult(false, "send_failed")
                } catch (error: RuntimeException) {
                    Log.w(TAG, "Source notification reply action failed", error)
                    NotificationReplyDispatchResult(false, "send_failed")
                }
            }
        recentReplies[requestId] = CachedReplyResult(now + REPLY_TTL_MS, result)
        while (recentReplies.size > MAX_REPLY_REQUESTS) {
            recentReplies.remove(recentReplies.entries.first().key)
        }
        return result
    }

    @Synchronized
    @Suppress("ReturnCount", "TooGenericExceptionCaught")
    fun quickAction(
        context: Context,
        notificationId: String,
        requestId: String,
        createdAt: Long,
        sourcePostTime: Long,
        action: String,
    ): NotificationReplyDispatchResult {
        val now = System.currentTimeMillis()
        if (!NotificationQuickActionRules.isValid(notificationId, requestId, createdAt, sourcePostTime, action, now)) {
            return NotificationReplyDispatchResult(false, "invalid_request")
        }
        recentQuickActions.entries.removeAll { it.value.expiresAt <= now }
        recentQuickActions[requestId]?.let { return it.result }
        val result =
            if (action == "close") {
                if (listener.get()?.dismissNotification(notificationId, sourcePostTime) == true) {
                    NotificationReplyDispatchResult(true)
                } else {
                    NotificationReplyDispatchResult(false, "not_available")
                }
            } else {
                val sourceAction = listener.get()?.quickActionFor(notificationId, action, sourcePostTime)
                if (sourceAction?.actionIntent == null) {
                    NotificationReplyDispatchResult(false, "not_available")
                } else {
                    try {
                        sourceAction.actionIntent.send(context, 0, null)
                        Log.i(TAG, "Dispatched $action to active notification $notificationId")
                        NotificationReplyDispatchResult(true)
                    } catch (error: PendingIntent.CanceledException) {
                        Log.w(TAG, "Source notification action was canceled", error)
                        NotificationReplyDispatchResult(false, "not_available")
                    } catch (error: SecurityException) {
                        Log.w(TAG, "Source notification action was refused", error)
                        NotificationReplyDispatchResult(false, "send_failed")
                    } catch (error: RuntimeException) {
                        Log.w(TAG, "Source notification action failed", error)
                        NotificationReplyDispatchResult(false, "send_failed")
                    }
                }
            }
        recentQuickActions[requestId] = CachedReplyResult(now + REPLY_TTL_MS, result)
        while (recentQuickActions.size > MAX_REPLY_REQUESTS) {
            recentQuickActions.remove(recentQuickActions.entries.first().key)
        }
        return result
    }

    @Synchronized
    internal fun clearForTesting() {
        intents.clear()
        recentReplies.clear()
        recentQuickActions.clear()
        listener.clear()
    }
}
