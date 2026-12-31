package com.skeinlink.features.mirror

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.IBinder
import android.util.Log
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import com.skeinlink.core.pairing.DeviceInfo
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch

private const val TAG = "MacScreenMirrorService"
private const val ACTION_START = "com.skeinlink.features.mirror.START_MAC_VIEWER"
private const val ACTION_STOP = "com.skeinlink.features.mirror.STOP_MAC_VIEWER"
private const val EXTRA_HOST = "host"
private const val EXTRA_FINGERPRINT = "fingerprint"
private const val EXTRA_DEVICE_NAME = "device_name"
private const val EXTRA_STARTED_AT = "started_at"
private const val NOTIFICATION_CHANNEL_ID = "mac_screen_mirror"
private const val NOTIFICATION_ID = 62
private const val OPEN_MIRROR_ACTION = "com.skeinlink.app.action.OPEN_MIRROR"
private const val MIRROR_DIRECTION_EXTRA = "com.skeinlink.app.extra.MIRROR_DIRECTION"
private const val MAC_TO_ANDROID = "mac_to_android"

class MacScreenMirrorService : Service() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private var job: Job? = null
    private var receiver: MacScreenMirrorReceiver? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        getSystemService(NotificationManager::class.java).createNotificationChannel(
            NotificationChannel(
                NOTIFICATION_CHANNEL_ID,
                getString(R.string.mac_mirror_notification_channel),
                NotificationManager.IMPORTANCE_LOW,
            ).apply { setShowBadge(false) },
        )
    }

    override fun onStartCommand(
        intent: Intent?,
        flags: Int,
        startId: Int,
    ): Int {
        when (intent?.action) {
            ACTION_STOP -> stopViewer()
            ACTION_START -> {
                val deviceName = intent.getStringExtra(EXTRA_DEVICE_NAME).orEmpty()
                startViewerForeground(deviceName)
                job?.cancel()
                job =
                    scope.launch {
                        runViewer(
                            intent,
                            deviceName,
                            intent.getLongExtra(EXTRA_STARTED_AT, 0).takeIf { it > 0 },
                        )
                    }
            }
        }
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        job?.cancel()
        receiver?.release()
        scope.cancel()
        super.onDestroy()
    }

    private suspend fun runViewer(
        intent: Intent,
        deviceName: String,
        startedAtMillis: Long?,
    ) {
        var current: MacScreenMirrorReceiver? = null
        try {
            val session = MacScreenMirrorReceiver(this)
            current = session
            receiver = session
            session.run(
                host = intent.getStringExtra(EXTRA_HOST).orEmpty(),
                fingerprint = intent.getStringExtra(EXTRA_FINGERPRINT).orEmpty(),
            ) { width, height ->
                MacScreenMirrorController.update(
                    MacScreenMirrorState(
                        stage = ScreenMirrorStage.STREAMING,
                        deviceName = deviceName,
                        width = width,
                        height = height,
                        startedAtMillis = startedAtMillis ?: System.currentTimeMillis(),
                    ),
                )
            }
        } catch (error: CancellationException) {
            throw error
        } catch (
            @Suppress("TooGenericExceptionCaught") error: Exception,
        ) {
            currentCoroutineContext().ensureActive()
            Log.e(TAG, "Mac screen viewer stopped", error)
            MacScreenMirrorController.update(
                MacScreenMirrorState(
                    stage = ScreenMirrorStage.ERROR,
                    deviceName = deviceName,
                    error = error.message ?: error.javaClass.simpleName,
                ),
            )
        } finally {
            current?.release()
            if (receiver === current) receiver = null
            ServiceCompat.stopForeground(this, ServiceCompat.STOP_FOREGROUND_REMOVE)
            stopSelf()
        }
    }

    private fun startViewerForeground(deviceName: String) {
        val stop =
            PendingIntent.getService(
                this,
                0,
                stopIntent(this),
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
            )
        val notification =
            NotificationCompat
                .Builder(this, NOTIFICATION_CHANNEL_ID)
                .setSmallIcon(R.drawable.ic_screen_mirror_status)
                .setContentTitle(
                    getString(
                        R.string.mac_mirror_notification_title,
                        com.skeinlink.core.pairing.ActivePeerPlatformHolder.currentLabel,
                    ),
                ).setContentText(getString(R.string.mac_mirror_notification_body, deviceName))
                .setContentIntent(openMirrorPendingIntent())
                .setOngoing(true)
                .setOnlyAlertOnce(true)
                .addAction(0, getString(R.string.mirror_stop), stop)
                .build()
        ServiceCompat.startForeground(
            this,
            NOTIFICATION_ID,
            notification,
            ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE,
        )
    }

    private fun openMirrorPendingIntent(): PendingIntent {
        val intent =
            Intent()
                .setClassName(packageName, "com.skeinlink.app.MainActivity")
                .setAction(OPEN_MIRROR_ACTION)
                .putExtra(MIRROR_DIRECTION_EXTRA, MAC_TO_ANDROID)
                .addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)
        return PendingIntent.getActivity(
            this,
            NOTIFICATION_ID,
            intent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
    }

    private fun stopViewer() {
        job?.cancel()
        receiver?.release()
        MacScreenMirrorController.update(MacScreenMirrorState())
        ServiceCompat.stopForeground(this, ServiceCompat.STOP_FOREGROUND_REMOVE)
        stopSelf()
    }

    companion object {
        internal fun startIntent(
            context: Context,
            device: DeviceInfo,
            startedAtMillis: Long?,
        ): Intent =
            Intent(context, MacScreenMirrorService::class.java).apply {
                action = ACTION_START
                putExtra(EXTRA_HOST, device.host)
                putExtra(EXTRA_FINGERPRINT, device.tlsFingerprint)
                putExtra(EXTRA_DEVICE_NAME, device.name)
                startedAtMillis?.let { putExtra(EXTRA_STARTED_AT, it) }
            }

        internal fun stopIntent(context: Context): Intent =
            Intent(context, MacScreenMirrorService::class.java).setAction(ACTION_STOP)
    }
}
