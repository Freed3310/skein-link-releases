package com.skeinlink.features.media

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat

private const val PROMPT_CHANNEL_ID = "android_media_permission"
private const val PROMPT_NOTIFICATION_ID = 63

internal fun notifyCapturePermissionRequired(context: Context) {
    if (!NotificationManagerCompat.from(context).areNotificationsEnabled()) return
    val manager = context.getSystemService(NotificationManager::class.java)
    manager.createNotificationChannel(
        NotificationChannel(
            PROMPT_CHANNEL_ID,
            context.getString(R.string.media_permission_channel),
            NotificationManager.IMPORTANCE_HIGH,
        ),
    )
    val open =
        context.packageManager.getLaunchIntentForPackage(context.packageName)?.let { intent ->
            PendingIntent.getActivity(
                context,
                PROMPT_NOTIFICATION_ID,
                intent,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
            )
        }
    val peerLabel = com.skeinlink.core.pairing.ActivePeerPlatformHolder.currentLabel
    val body = context.getString(R.string.media_permission_body_microphone, peerLabel)
    val notification =
        NotificationCompat
            .Builder(context, PROMPT_CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_media_device_status)
            .setContentTitle(context.getString(R.string.media_permission_title, peerLabel))
            .setContentText(body)
            .setStyle(NotificationCompat.BigTextStyle().bigText(body))
            .setContentIntent(open)
            .setAutoCancel(true)
            .build()
    manager.notify(PROMPT_NOTIFICATION_ID, notification)
}
