package com.skeinlink.features.mirror

import android.app.Activity
import android.app.ActivityManager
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
import androidx.core.content.IntentCompat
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
import java.util.concurrent.atomic.AtomicBoolean

private const val TAG = "ScreenMirrorService"
private const val ACTION_START = "com.skeinlink.features.mirror.START"
private const val ACTION_STOP = "com.skeinlink.features.mirror.STOP"
private const val EXTRA_RESULT_CODE = "result_code"
private const val EXTRA_RESULT_DATA = "result_data"
private const val EXTRA_HOST = "host"
private const val EXTRA_FINGERPRINT = "fingerprint"
private const val EXTRA_DEVICE_NAME = "device_name"

private const val NOTIFICATION_CHANNEL_ID = "screen_mirror_v2"
private const val LEGACY_NOTIFICATION_CHANNEL_ID = "screen_mirror"
private const val NOTIFICATION_ID = 60

class ScreenMirrorService : Service() {
    private val serviceScope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private var captureJob: Job? = null
    private var captureSession: ScreenMirrorCapture? = null
    private val stopping = AtomicBoolean(false)

    private val streamingStarted = AtomicBoolean(false)

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        createNotificationChannel()
    }

    override fun onStartCommand(
        intent: Intent?,
        flags: Int,
        startId: Int,
    ): Int {
        when (intent?.action) {
            ACTION_STOP -> {
                stopCapture(resetState = true)
                stopSelf()
            }
            ACTION_START -> {
                val deviceName = intent.getStringExtra(EXTRA_DEVICE_NAME).orEmpty()
                startProjectionForeground(deviceName)
                captureJob?.cancel()
                captureJob = serviceScope.launch { runCapture(intent, deviceName) }
            }
        }
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        captureJob?.cancel()
        stopCapture(resetState = ScreenMirrorController.state.value.stage != ScreenMirrorStage.ERROR)
        serviceScope.cancel()
        super.onDestroy()
    }

    private suspend fun runCapture(
        intent: Intent,
        deviceName: String,
    ) {
        var session: ScreenMirrorCapture? = null
        try {
            stopping.set(false)
            streamingStarted.set(false)
            val resultCode = intent.getIntExtra(EXTRA_RESULT_CODE, Activity.RESULT_CANCELED)
            val resultData =
                IntentCompat.getParcelableExtra(intent, EXTRA_RESULT_DATA, Intent::class.java)
                    ?: error("Missing MediaProjection consent token")
            val host = intent.getStringExtra(EXTRA_HOST).orEmpty()
            val fingerprint = intent.getStringExtra(EXTRA_FINGERPRINT).orEmpty()
            val currentSession = ScreenMirrorCapture(this)
            session = currentSession
            captureSession = currentSession
            currentSession.run(
                resultCode = resultCode,
                resultData = resultData,
                host = host,
                fingerprint = fingerprint,
                onProjectionStopped = { handleProjectionStopped(deviceName) },
                onStreaming = { handleStreamingStarted(deviceName) },
            )
        } catch (e: CancellationException) {
            throw e
        } catch (
            @Suppress("TooGenericExceptionCaught") e: Exception,
        ) {
            currentCoroutineContext().ensureActive()
            stopping.set(true)
            if (streamingStarted.get()) {
                Log.i(TAG, "Screen mirroring ended by the Mac side", e)
                ScreenMirrorController.update(
                    ScreenMirrorState(
                        stage = ScreenMirrorStage.IDLE,
                        deviceName = deviceName,
                    ),
                )
            } else {
                Log.e(TAG, "Screen mirroring failed to start", e)
                ScreenMirrorController.update(
                    ScreenMirrorState(
                        stage = ScreenMirrorStage.ERROR,
                        deviceName = deviceName,
                        error = mirrorStartErrorMessage(e),
                    ),
                )
            }
            ServiceCompat.stopForeground(this, ServiceCompat.STOP_FOREGROUND_REMOVE)
            stopSelf()
        } finally {
            session?.release()
            if (captureSession === session) captureSession = null
        }
    }

    private fun handleProjectionStopped(deviceName: String) {
        if (stopping.get()) return
        ScreenMirrorController.update(
            ScreenMirrorState(
                stage = ScreenMirrorStage.IDLE,
                deviceName = deviceName,
            ),
        )
        stopSelf()
    }

    private fun handleStreamingStarted(deviceName: String) {
        streamingStarted.set(true)
        ScreenMirrorController.update(
            ScreenMirrorState(
                stage = ScreenMirrorStage.STREAMING,
                deviceName = deviceName,
                startedAtMillis = System.currentTimeMillis(),
            ),
        )
    }

    private fun startProjectionForeground(deviceName: String) {
        val stopIntent =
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
                .setContentTitle(getString(R.string.mirror_notification_title))
                .setContentText(getString(R.string.mirror_notification_body, deviceName))
                .setOngoing(true)
                .setOnlyAlertOnce(true)
                .addAction(0, getString(R.string.mirror_stop), stopIntent)
                .build()
        ServiceCompat.startForeground(
            this,
            NOTIFICATION_ID,
            notification,
            ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION,
        )
    }

    private fun createNotificationChannel() {
        val manager = getSystemService(NotificationManager::class.java)
        manager.createNotificationChannel(
            NotificationChannel(
                NOTIFICATION_CHANNEL_ID,
                getString(R.string.mirror_notification_channel),
                NotificationManager.IMPORTANCE_LOW,
            ).apply { setShowBadge(false) },
        )
        runCatching { manager.deleteNotificationChannel(LEGACY_NOTIFICATION_CHANNEL_ID) }
    }

    private fun stopCapture(resetState: Boolean) {
        if (!stopping.compareAndSet(false, true)) return
        captureJob?.cancel()
        captureSession?.release()
        if (resetState) ScreenMirrorController.update(ScreenMirrorState())
        ServiceCompat.stopForeground(this, ServiceCompat.STOP_FOREGROUND_REMOVE)
    }

    companion object {
        internal fun startIntent(
            context: Context,
            resultCode: Int,
            resultData: Intent,
            device: DeviceInfo,
        ): Intent =
            Intent(context, ScreenMirrorService::class.java).apply {
                action = ACTION_START
                putExtra(EXTRA_RESULT_CODE, resultCode)
                putExtra(EXTRA_RESULT_DATA, resultData)
                putExtra(EXTRA_HOST, device.host)
                putExtra(EXTRA_FINGERPRINT, device.tlsFingerprint)
                putExtra(EXTRA_DEVICE_NAME, device.name)
            }

        internal fun stopIntent(context: Context): Intent =
            Intent(context, ScreenMirrorService::class.java).setAction(ACTION_STOP)
    }
}

private fun Context.mirrorStartErrorMessage(error: Exception): String =
    if (error is SecurityException &&
        error.message.orEmpty().contains("FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION")
    ) {
        getString(
            if (getSystemService(ActivityManager::class.java).isBackgroundRestricted) {
                R.string.mirror_background_restricted
            } else {
                R.string.mirror_projection_service_unavailable
            },
        )
    } else {
        error.message ?: error.javaClass.simpleName
    }
