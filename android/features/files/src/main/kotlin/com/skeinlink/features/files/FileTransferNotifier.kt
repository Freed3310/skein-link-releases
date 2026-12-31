package com.skeinlink.features.files

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.os.Build
import android.os.SystemClock
import androidx.core.app.NotificationCompat
import androidx.core.graphics.drawable.IconCompat
import java.util.concurrent.ConcurrentHashMap

private const val FILE_TRANSFER_CHANNEL_ID = "file_transfers"
private const val NOTIFICATION_PROGRESS_INTERVAL_MS = 400L
private val ACTIVE_TRANSFER_STATES =
    setOf(FileTransferState.IN_PROGRESS, FileTransferState.QUEUED, FileTransferState.PAUSED, FileTransferState.WAITING)

internal fun shouldPromoteFileTransfer(
    state: FileTransferState,
    sdkInt: Int,
): Boolean = state == FileTransferState.IN_PROGRESS && sdkInt >= 36

private fun shouldSkipProgressNotification(
    previousAt: Long?,
    now: Long,
    percent: Int,
    state: FileTransferState,
): Boolean {
    if (previousAt == null || percent >= 100) return false
    return state == FileTransferState.IN_PROGRESS && now - previousAt < NOTIFICATION_PROGRESS_INTERVAL_MS
}

internal class FileTransferNotifier(
    private val context: Context,
) {
    private val lastProgressAt = ConcurrentHashMap<Int, Long>()

    fun completed(item: FileTransferItem) {
        val notificationId = item.id.hashCode()
        lastProgressAt.remove(notificationId)
        val manager = context.getSystemService(NotificationManager::class.java)
        manager.createNotificationChannel(
            NotificationChannel(
                FILE_TRANSFER_CHANNEL_ID,
                context.getString(R.string.files_notification_channel),
                NotificationManager.IMPORTANCE_LOW,
            ),
        )
        val launchIntent =
            receivedFileChooser(context, item)
                ?: context.packageManager.getLaunchIntentForPackage(context.packageName)
        val pendingIntent =
            launchIntent?.let {
                PendingIntent.getActivity(
                    context,
                    item.id.hashCode(),
                    it,
                    PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
                )
            }
        val textResource =
            when (item.direction) {
                FileTransferDirection.SENT -> R.string.files_notification_sent
                FileTransferDirection.RECEIVED -> R.string.files_notification_received
            }
        val notification =
            builder(pendingIntent)
                .setContentText(context.getString(textResource, item.fileName))
                .setOngoing(false)
                .setAutoCancel(true)
        if (item.direction == FileTransferDirection.RECEIVED && pendingIntent != null) {
            notification.addAction(0, context.getString(R.string.files_open), pendingIntent)
        }
        manager.notify(item.id.hashCode(), notification.build())
    }

    fun progress(item: FileTransferItem) {
        if (item.state !in ACTIVE_TRANSFER_STATES) return
        val notificationId = item.id.hashCode()
        val now = SystemClock.elapsedRealtime()
        val percent = (item.progress * 100).toInt().coerceIn(0, 100)
        val previous = lastProgressAt[notificationId]
        if (shouldSkipProgressNotification(previous, now, percent, item.state)) return
        lastProgressAt[notificationId] = now
        val manager = context.getSystemService(NotificationManager::class.java)
        manager.createNotificationChannel(
            NotificationChannel(
                FILE_TRANSFER_CHANNEL_ID,
                context.getString(R.string.files_notification_channel),
                NotificationManager.IMPORTANCE_LOW,
            ),
        )
        val launchIntent = context.packageManager.getLaunchIntentForPackage(context.packageName)
        val pendingIntent =
            launchIntent?.let {
                PendingIntent.getActivity(
                    context,
                    item.id.hashCode(),
                    it,
                    PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
                )
            }
        val text =
            when (item.state) {
                FileTransferState.WAITING -> context.getString(R.string.files_waiting_connection)
                FileTransferState.QUEUED -> context.getString(R.string.files_notification_queued)
                FileTransferState.PAUSED -> context.getString(R.string.files_notification_paused)
                else -> context.getString(R.string.files_notification_progress, percent)
            }
        val notification =
            builder(pendingIntent)
                .setContentText("${item.fileName} · $text")
                .setOngoing(true)
                .setOnlyAlertOnce(true)
        if (item.state == FileTransferState.IN_PROGRESS) {
            configureActiveProgress(notification, item.direction, percent)
        } else {
            notification.setProgress(100, percent, false)
        }
        notification.setRequestPromotedOngoing(shouldPromoteFileTransfer(item.state, Build.VERSION.SDK_INT))
        manager.notify(notificationId, notification.build())
    }

    private fun configureActiveProgress(
        notification: NotificationCompat.Builder,
        direction: FileTransferDirection,
        percent: Int,
    ) {
        val titleResource =
            when (direction) {
                FileTransferDirection.SENT -> R.string.files_notification_sending
                FileTransferDirection.RECEIVED -> R.string.files_notification_receiving
            }
        val trackerIcon =
            when (direction) {
                FileTransferDirection.SENT -> R.drawable.ic_file_upload_tracker
                FileTransferDirection.RECEIVED -> R.drawable.ic_file_download
            }
        val style = NotificationCompat.ProgressStyle()
        style.setProgress(percent)
        style.setProgressTrackerIcon(IconCompat.createWithResource(context, trackerIcon))
        notification.setContentTitle(context.getString(titleResource))
        notification.setStyle(style)
    }

    fun cancelled(item: FileTransferItem) {
        val notificationId = item.id.hashCode()
        lastProgressAt.remove(notificationId)
        context.getSystemService(NotificationManager::class.java).cancel(notificationId)
    }

    fun failed(item: FileTransferItem) = cancelled(item)

    private fun builder(pendingIntent: PendingIntent?): NotificationCompat.Builder =
        NotificationCompat
            .Builder(context, FILE_TRANSFER_CHANNEL_ID)
            .setSmallIcon(com.skeinlink.design.R.drawable.skeinlink_status_icon)
            .setContentTitle(context.getString(R.string.files_notification_title))
            .setContentIntent(pendingIntent)
}
