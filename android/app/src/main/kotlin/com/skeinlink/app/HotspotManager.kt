package com.skeinlink.app

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.provider.Settings
import android.util.Log
import androidx.core.app.NotificationCompat

private const val TAG = "HotspotManager"
private const val ACTION_TETHER_SETTINGS = "android.settings.TETHER_SETTINGS"
private const val NOTIFICATION_CHANNEL_ID = "hotspot_request"
private const val NOTIFICATION_ID = 62

internal class HotspotManager(
    private val context: Context,
) {
    fun openSettings(): String? {
        for (intent in settingsIntents()) {
            try {
                context.startActivity(intent)
                return null
            } catch (error: ActivityNotFoundException) {
                Log.w(TAG, "Hotspot settings activity is unavailable: ${intent.action}", error)
            } catch (error: SecurityException) {
                Log.w(TAG, "Hotspot settings activity is blocked: ${intent.action}", error)
            }
        }
        return "hotspot_settings_unavailable"
    }

    fun preferredSettingsIntent(): Intent =
        settingsIntents().firstOrNull { intent ->
            intent.resolveActivity(context.packageManager) != null
        } ?: settingsIntents().last()

    fun showSettingsNotification() {
        val pendingIntent =
            PendingIntent.getActivity(
                context,
                NOTIFICATION_ID,
                preferredSettingsIntent(),
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
            )
        val notificationManager = context.getSystemService(NotificationManager::class.java)
        notificationManager.createNotificationChannel(
            NotificationChannel(
                NOTIFICATION_CHANNEL_ID,
                context.getString(R.string.hotspot_request_notification_channel_name),
                NotificationManager.IMPORTANCE_HIGH,
            ),
        )
        notificationManager.notify(
            NOTIFICATION_ID,
            NotificationCompat
                .Builder(context, NOTIFICATION_CHANNEL_ID)
                .setSmallIcon(com.skeinlink.design.R.drawable.skeinlink_status_icon)
                .setContentTitle(context.getString(R.string.hotspot_request_notification_title))
                .setContentText(
                    context.getString(
                        R.string.hotspot_request_notification_body,
                        com.skeinlink.core.pairing.ActivePeerPlatformHolder.currentLabel,
                    ),
                ).setContentIntent(pendingIntent)
                .setAutoCancel(true)
                .setPriority(NotificationCompat.PRIORITY_HIGH)
                .build(),
        )
    }

    fun dismissSettingsNotification() {
        context.getSystemService(NotificationManager::class.java).cancel(NOTIFICATION_ID)
    }

    private fun settingsIntents(): List<Intent> =
        listOf(ACTION_TETHER_SETTINGS, Settings.ACTION_WIRELESS_SETTINGS).map { action ->
            Intent(action).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
}
