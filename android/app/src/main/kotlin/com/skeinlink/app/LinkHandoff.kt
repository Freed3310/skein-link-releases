package com.skeinlink.app

import android.app.ActivityManager
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.util.Log
import androidx.core.app.NotificationCompat
import com.skeinlink.core.protocol.Message
import java.net.URI
import java.util.LinkedHashSet

private const val TAG = "LinkHandoff"
private const val CHANNEL_ID = "link_handoff_v1"
private const val MAX_LINK_CHARS = 4_096
private const val MAX_AGE_MS = 120_000L
private val SHARED_WEB_URL = Regex("https?://\\S+", RegexOption.IGNORE_CASE)

internal fun validWebLink(value: String): String? {
    val text = value.trim()
    val parsed = text.takeIf { it.length in 1..MAX_LINK_CHARS }?.let { runCatching { URI(it) }.getOrNull() }
    return text.takeIf {
        parsed?.scheme?.lowercase() in setOf("http", "https") &&
            !parsed?.host.isNullOrBlank() &&
            parsed?.rawUserInfo == null
    }
}

internal fun sharedWebLink(text: String): String? =
    validWebLink(text) ?: SHARED_WEB_URL
        .find(text)
        ?.value
        ?.trimEnd('.', ',', ')', ']')
        ?.let(::validWebLink)

internal fun prefersSharedWebLink(
    mimeType: String?,
    hasExplicitStream: Boolean,
): Boolean = mimeType?.startsWith("text/", ignoreCase = true) == true || !hasExplicitStream

internal class LinkHandoffGate {
    private val seen = LinkedHashSet<String>()

    @Synchronized
    @Suppress("ReturnCount")
    fun accept(
        message: Message.LinkHandoff,
        now: Long,
    ): String? {
        val url = validWebLink(message.url) ?: return null
        if (
            message.requestId.length !in 1..64 ||
            message.createdAt !in (now - MAX_AGE_MS)..(now + 10_000)
        ) {
            return null
        }
        if (!seen.add(message.requestId)) return null
        if (seen.size > 128) seen.remove(seen.first())
        return url
    }
}

internal class LinkHandoffReceiver(
    private val context: Context,
) {
    private val gate = LinkHandoffGate()

    @Suppress("ReturnCount")
    fun accept(message: Message.LinkHandoff) {
        val url = gate.accept(message, System.currentTimeMillis()) ?: return

        val viewIntent = Intent(Intent.ACTION_VIEW, Uri.parse(url)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        val processInfo = ActivityManager.RunningAppProcessInfo()
        ActivityManager.getMyMemoryState(processInfo)
        if (processInfo.importance <= ActivityManager.RunningAppProcessInfo.IMPORTANCE_FOREGROUND) {
            if (runCatching { context.startActivity(viewIntent) }.isSuccess) return
        }
        val notificationManager = context.getSystemService(NotificationManager::class.java)
        if (!notificationManager.areNotificationsEnabled()) {
            Log.w(TAG, "Link received but notifications are disabled; background browser launch is unavailable")
            return
        }
        val openAction =
            PendingIntent.getActivity(
                context,
                message.requestId.hashCode(),
                viewIntent,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
            )
        notificationManager.createNotificationChannel(
            NotificationChannel(
                CHANNEL_ID,
                context.getString(R.string.link_handoff_channel_name),
                NotificationManager.IMPORTANCE_HIGH,
            ),
        )
        notificationManager.notify(
            message.requestId.hashCode(),
            NotificationCompat
                .Builder(context, CHANNEL_ID)
                .setSmallIcon(com.skeinlink.design.R.drawable.skeinlink_status_icon)
                .setContentTitle(
                    context.getString(
                        R.string.link_handoff_notification_title,
                        com.skeinlink.core.pairing.ActivePeerPlatformHolder.currentLabel,
                    ),
                ).setContentText(url)
                .setContentIntent(openAction)
                .setAutoCancel(true)
                .setPriority(NotificationCompat.PRIORITY_HIGH)
                .build(),
        )
    }
}
