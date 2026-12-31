package com.skeinlink.features.notifications

import android.app.NotificationManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.provider.Settings

fun isNotificationAccessGranted(context: Context): Boolean {
    val listener = ComponentName(context, SkeinNotificationListenerService::class.java)
    return context
        .getSystemService(NotificationManager::class.java)
        .isNotificationListenerAccessGranted(listener)
}

fun openNotificationAccessSettings(context: Context) {
    context.startActivity(
        Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
    )
}
