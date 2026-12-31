package com.skeinlink.features.media

import android.app.Notification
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
import kotlinx.coroutines.launch

private const val TAG = "AndroidMediaDevice"
private const val ACTION_START = "com.skeinlink.features.media.START"
private const val ACTION_STOP = "com.skeinlink.features.media.STOP"
private const val EXTRA_HOST = "host"
private const val EXTRA_FINGERPRINT = "fingerprint"
private const val EXTRA_DEVICE_NAME = "device_name"
private const val NOTIFICATION_CHANNEL_ID = "android_media_devices"
private const val NOTIFICATION_ID = 62

class AndroidMediaDeviceService : Service() {
    private val serviceScope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var microphoneJob: Job? = null
    private var microphoneCapture: MicrophoneStreamCapture? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        createMediaDeviceNotificationChannel()
    }

    override fun onStartCommand(
        intent: Intent?,
        flags: Int,
        startId: Int,
    ): Int {
        when (intent?.action) {
            ACTION_STOP -> stopEverything()
            ACTION_START -> applyRequestedState(intent)
        }
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        releaseMicrophone()
        serviceScope.cancel()
        AndroidMediaDeviceController.reset()
        super.onDestroy()
    }

    private fun applyRequestedState(intent: Intent) {
        val started =
            runCatching {
                startMediaDeviceForeground(
                    intent.getStringExtra(EXTRA_DEVICE_NAME).orEmpty(),
                )
            }
        started.exceptionOrNull()?.let { error ->
            if (error !is SecurityException && error !is IllegalStateException) throw error
            Log.w(TAG, "Android refused the media foreground service", error)
            AndroidMediaDeviceController.captureRefused(error)
            stopEverything()
            return
        }
        val host = intent.getStringExtra(EXTRA_HOST).orEmpty()
        val fingerprint = intent.getStringExtra(EXTRA_FINGERPRINT).orEmpty()
        check(host.isNotBlank() && fingerprint.isNotBlank()) { "Paired Mac endpoint is unavailable" }
        if (microphoneJob == null) startMicrophone(host, fingerprint)
    }

    private fun startMicrophone(
        host: String,
        fingerprint: String,
    ) {
        val capture = MicrophoneStreamCapture(this)
        microphoneCapture = capture
        microphoneJob =
            serviceScope.launch {
                try {
                    capture.run(host, fingerprint, { AndroidMediaDeviceController.streamingStarted() })
                } catch (error: CancellationException) {
                    throw error
                } catch (
                    @Suppress("TooGenericExceptionCaught") error: Exception,
                ) {
                    if (microphoneCapture !== capture) return@launch
                    Log.w(TAG, "Android microphone stream stopped", error)
                    AndroidMediaDeviceController.streamingStopped(
                        error = error.message ?: error.javaClass.simpleName,
                    )
                    ServiceCompat.stopForeground(this@AndroidMediaDeviceService, ServiceCompat.STOP_FOREGROUND_REMOVE)
                    stopSelf()
                } finally {
                    capture.release()
                    if (microphoneCapture === capture) {
                        microphoneCapture = null
                        microphoneJob = null
                    }
                }
            }
    }

    private fun releaseMicrophone() {
        microphoneJob?.cancel()
        microphoneJob = null
        microphoneCapture?.release()
        microphoneCapture = null
        AndroidMediaDeviceController.streamingStopped()
    }

    private fun stopEverything() {
        releaseMicrophone()
        runCatching {
            ServiceCompat.startForeground(
                this,
                NOTIFICATION_ID,
                stoppingNotification(),
                ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE,
            )
        }.onFailure { Log.w(TAG, "Could not close the foreground obligation", it) }
        ServiceCompat.stopForeground(this, ServiceCompat.STOP_FOREGROUND_REMOVE)
        stopSelf()
    }

    companion object {
        internal fun startIntent(
            context: Context,
            device: DeviceInfo,
        ): Intent =
            Intent(context, AndroidMediaDeviceService::class.java).apply {
                action = ACTION_START
                putExtra(EXTRA_HOST, device.host)
                putExtra(EXTRA_FINGERPRINT, device.tlsFingerprint)
                putExtra(EXTRA_DEVICE_NAME, device.name)
            }

        internal fun stopIntent(context: Context): Intent =
            Intent(context, AndroidMediaDeviceService::class.java).setAction(ACTION_STOP)
    }
}

private fun AndroidMediaDeviceService.startMediaDeviceForeground(deviceName: String) {
    val stopIntent =
        PendingIntent.getService(
            this,
            0,
            AndroidMediaDeviceService.stopIntent(this),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
    val notification =
        NotificationCompat
            .Builder(this, NOTIFICATION_CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_media_device_status)
            .setContentTitle(getString(R.string.media_device_notification_title))
            .setContentText(getString(R.string.media_device_notification_body, deviceName))
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .addAction(0, getString(R.string.media_device_stop), stopIntent)
            .build()
    ServiceCompat.startForeground(this, NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE)
}

private fun AndroidMediaDeviceService.createMediaDeviceNotificationChannel() {
    getSystemService(NotificationManager::class.java).createNotificationChannel(
        NotificationChannel(
            NOTIFICATION_CHANNEL_ID,
            getString(R.string.media_device_notification_channel),
            NotificationManager.IMPORTANCE_LOW,
        ).apply { setShowBadge(false) },
    )
}


private fun AndroidMediaDeviceService.stoppingNotification(): Notification =
    NotificationCompat
        .Builder(this, NOTIFICATION_CHANNEL_ID)
        .setSmallIcon(R.drawable.ic_media_device_status)
        .setContentTitle(getString(R.string.media_device_notification_title))
        .setOngoing(false)
        .build()
