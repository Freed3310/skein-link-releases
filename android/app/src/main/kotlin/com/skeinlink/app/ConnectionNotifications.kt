package com.skeinlink.app

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.provider.Settings
import androidx.core.app.NotificationCompat
import com.skeinlink.core.transport.ConnectionState

private const val NOTIFICATION_CHANNEL_ID = "connection_v2"
private const val PERMISSIONS_CHANNEL_ID = "permissions_request"
private const val LEGACY_NOTIFICATION_CHANNEL_ID = "connection"
private const val MIRROR_REQUEST_CHANNEL_ID = "mirror_request"
internal const val CONNECTION_NOTIFICATION_ID = 1
internal const val MIRROR_REQUEST_NOTIFICATION_ID = 61
internal const val PERMISSIONS_REQUEST_NOTIFICATION_ID = 64

internal fun Context.postPermissionsRequest(intent: Intent) {
    val manager = getSystemService(NotificationManager::class.java)
    if (!manager.areNotificationsEnabled()) return
    manager.createNotificationChannel(
        NotificationChannel(
            PERMISSIONS_CHANNEL_ID,
            getString(R.string.settings_category_permissions),
            NotificationManager.IMPORTANCE_LOW,
        ),
    )
    val pending =
        PendingIntent.getActivity(
            this,
            PERMISSIONS_REQUEST_NOTIFICATION_ID,
            intent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
    val notification =
        NotificationCompat
            .Builder(this, PERMISSIONS_CHANNEL_ID)
            .setSmallIcon(com.skeinlink.design.R.drawable.skeinlink_status_icon)
            .setContentTitle(getString(R.string.settings_category_permissions))
            .setContentText(getString(R.string.permissions_request_body))
            .setContentIntent(pending)
            .setAutoCancel(true)
            .setTimeoutAfter(120_000L)
            .build()
    manager.notify(PERMISSIONS_REQUEST_NOTIFICATION_ID, notification)
}

internal fun Context.connectionNotificationEnabled(): Boolean {
    val manager = getSystemService(NotificationManager::class.java)
    return manager.areNotificationsEnabled() &&
        manager.getNotificationChannel(NOTIFICATION_CHANNEL_ID)?.importance != NotificationManager.IMPORTANCE_NONE
}

internal fun Context.connectionNotificationSettings(): Intent {
    val manager = getSystemService(NotificationManager::class.java)
    val intent =
        if (manager.areNotificationsEnabled()) {
            ensureConnectionChannel()
            Intent(Settings.ACTION_CHANNEL_NOTIFICATION_SETTINGS)
                .putExtra(Settings.EXTRA_CHANNEL_ID, NOTIFICATION_CHANNEL_ID)
        } else {
            Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS)
        }
    return intent.putExtra(Settings.EXTRA_APP_PACKAGE, packageName)
}

private fun Context.ensureConnectionChannel() {
    val channel =
        NotificationChannel(
            NOTIFICATION_CHANNEL_ID,
            getString(R.string.connection_notification_channel_name),
            NotificationManager.IMPORTANCE_LOW,
        ).apply {
            setShowBadge(false)
        }
    val notificationManager = getSystemService(NotificationManager::class.java)
    notificationManager.createNotificationChannel(channel)
}

internal fun Service.buildConnectionNotification(
    deviceName: String,
    connectionState: ConnectionState,
): Notification {
    ensureConnectionChannel()
    val notificationManager = getSystemService(NotificationManager::class.java)
    runCatching { notificationManager.deleteNotificationChannel(LEGACY_NOTIFICATION_CHANNEL_ID) }

    val openHomeIntent =
        Intent(this, MainActivity::class.java)
            .setAction(MainActivity.ACTION_OPEN_HOME)
            .addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)
    val openHomePendingIntent =
        PendingIntent.getActivity(
            this,
            0,
            openHomeIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )

    val statusIcon =
        if (connectionState == ConnectionState.CONNECTED) {
            com.skeinlink.design.R.drawable.skeinlink_status_icon
        } else {
            com.skeinlink.design.R.drawable.skeinlink_status_icon_disconnected
        }
    return NotificationCompat
        .Builder(this, NOTIFICATION_CHANNEL_ID)
        .setContentTitle(getString(R.string.connection_notification_title))
        .setContentText(connectionNotificationText(connectionState, deviceName))
        .setSmallIcon(statusIcon)
        .setContentIntent(openHomePendingIntent)
        .setOngoing(true)
        .build()
}

internal fun Service.showMirrorRequest(
    requestId: String,
    deviceName: String,
    direction: String = "android_to_mac",
) {
    if (direction == "android_to_mac") {
        PreauthorizedProjectionRequest.start(this) {
            postMirrorRequest(requestId, deviceName, direction)
        }
    } else {
        postMirrorRequest(requestId, deviceName, direction)
    }
}

private fun Service.postMirrorRequest(
    requestId: String,
    deviceName: String,
    direction: String,
) {
    val openMirrorIntent =
        Intent(this, MainActivity::class.java)
            .setAction(MainActivity.ACTION_OPEN_MIRROR)
            .putExtra(MainActivity.EXTRA_MIRROR_DIRECTION, direction)
            .addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)
    val pendingIntent =
        PendingIntent.getActivity(
            this,
            requestId.hashCode(),
            openMirrorIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
    val notificationManager = getSystemService(NotificationManager::class.java)
    notificationManager.createNotificationChannel(
        NotificationChannel(
            MIRROR_REQUEST_CHANNEL_ID,
            getString(R.string.mirror_request_notification_channel_name),
            NotificationManager.IMPORTANCE_HIGH,
        ),
    )
    val notification =
        NotificationCompat
            .Builder(this, MIRROR_REQUEST_CHANNEL_ID)
            .setSmallIcon(com.skeinlink.design.R.drawable.skeinlink_status_icon)
            .setContentTitle(
                if (direction == "mac_to_android") {
                    getString(
                        R.string.mac_mirror_request_notification_title,
                        com.skeinlink.core.pairing.ActivePeerPlatformHolder.currentLabel,
                    )
                } else {
                    getString(R.string.mirror_request_notification_title)
                },
            ).setContentText(
                getString(
                    if (direction == "mac_to_android") {
                        R.string.mac_mirror_request_notification_body
                    } else {
                        R.string.mirror_request_notification_body
                    },
                    deviceName,
                ),
            ).setContentIntent(pendingIntent)
            .setAutoCancel(true)
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .build()
    notificationManager.notify(MIRROR_REQUEST_NOTIFICATION_ID, notification)
}

private fun Service.connectionNotificationText(
    state: ConnectionState,
    deviceName: String,
): String =
    when (connectionNotificationTextRes(state)) {
        R.string.connection_notification_text ->
            getString(R.string.connection_notification_text, deviceName)
        else -> getString(R.string.connection_notification_disconnected)
    }
