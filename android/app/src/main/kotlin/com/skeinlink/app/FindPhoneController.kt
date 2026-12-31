package com.skeinlink.app

import android.Manifest
import android.app.ActivityManager
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.hardware.camera2.CameraCharacteristics
import android.hardware.camera2.CameraManager
import android.media.AudioAttributes
import android.media.Ringtone
import android.media.RingtoneManager
import android.os.VibrationEffect
import android.os.VibratorManager
import androidx.core.app.NotificationCompat
import androidx.core.content.ContextCompat
import com.skeinlink.core.protocol.Message
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.util.LinkedHashSet
import java.util.UUID

private const val FIND_PHONE_TIMEOUT_MS = 60_000L
private const val FIND_PHONE_CHANNEL_ID = "find_phone_alarm_v1"
private const val FIND_PHONE_NOTIFICATION_ID = 63
private const val MAX_SEEN_REQUESTS = 128
private const val TORCH_PULSE_MS = 450L

internal data class FindPhoneUiState(
    val active: Boolean = false,
    val sessionId: String = "",
    val expiresAt: Long = 0,
)

internal object FindPhoneStateHolder {
    private val mutableState = MutableStateFlow(FindPhoneUiState())
    val state = mutableState.asStateFlow()

    fun set(value: FindPhoneUiState) {
        mutableState.value = value
    }
}

internal enum class FindPhoneEffect {
    START,
    STOP,
    NONE,
}

internal data class FindPhoneDecision(
    val state: Message.FindPhoneState,
    val effect: FindPhoneEffect,
)

internal class FindPhoneCommandProcessor {
    private val seenRequestIds = LinkedHashSet<String>()
    private var activeSessionId: String? = null

    fun apply(command: Message.FindPhoneCommand): FindPhoneDecision {
        val duplicate = !remember(command.requestId)
        if (duplicate) return currentState(command.requestId)
        return when (command.action) {
            "start" -> start(command.requestId)
            "stop" -> stop(command.requestId, command.sessionId)
            else ->
                FindPhoneDecision(
                    Message.FindPhoneState(
                        requestId = command.requestId,
                        sessionId = activeSessionId.orEmpty(),
                        active = activeSessionId != null,
                        error = "bad_action",
                    ),
                    FindPhoneEffect.NONE,
                )
        }
    }

    fun stopLocally(requestId: String): FindPhoneDecision {
        val sessionId = activeSessionId.orEmpty()
        activeSessionId = null
        return FindPhoneDecision(
            Message.FindPhoneState(requestId, sessionId, active = false),
            if (sessionId.isEmpty()) FindPhoneEffect.NONE else FindPhoneEffect.STOP,
        )
    }

    fun timeout(sessionId: String): FindPhoneDecision? {
        if (activeSessionId != sessionId) return null
        activeSessionId = null
        return FindPhoneDecision(
            Message.FindPhoneState(sessionId, sessionId, active = false),
            FindPhoneEffect.STOP,
        )
    }

    private fun start(requestId: String): FindPhoneDecision {
        val existing = activeSessionId
        if (existing != null) return currentState(requestId)
        activeSessionId = requestId
        return FindPhoneDecision(
            Message.FindPhoneState(requestId, requestId, active = true),
            FindPhoneEffect.START,
        )
    }

    private fun stop(
        requestId: String,
        requestedSessionId: String,
    ): FindPhoneDecision =
        when (val current = activeSessionId) {
            null ->
                FindPhoneDecision(
                    Message.FindPhoneState(requestId, requestedSessionId, active = false),
                    FindPhoneEffect.NONE,
                )
            else ->
                if (requestedSessionId.isNotEmpty() && requestedSessionId != current) {
                    FindPhoneDecision(
                        Message.FindPhoneState(requestId, current, active = true, error = "stale_session"),
                        FindPhoneEffect.NONE,
                    )
                } else {
                    activeSessionId = null
                    FindPhoneDecision(
                        Message.FindPhoneState(requestId, current, active = false),
                        FindPhoneEffect.STOP,
                    )
                }
        }

    private fun currentState(requestId: String): FindPhoneDecision =
        FindPhoneDecision(
            Message.FindPhoneState(requestId, activeSessionId.orEmpty(), activeSessionId != null),
            FindPhoneEffect.NONE,
        )

    private fun remember(requestId: String): Boolean {
        if (requestId.isEmpty() || !seenRequestIds.add(requestId)) return false
        if (seenRequestIds.size > MAX_SEEN_REQUESTS) {
            seenRequestIds.remove(seenRequestIds.first())
        }
        return true
    }
}

internal class FindPhoneController(
    context: Context,
    private val scope: CoroutineScope,
    private val sendState: suspend (Message.FindPhoneState) -> Unit,
    private val signal: FindPhoneSignal = AndroidFindPhoneSignal(context, scope),
) {
    private val processor = FindPhoneCommandProcessor()
    private val mutex = Mutex()
    private var timeoutJob: Job? = null

    suspend fun handle(command: Message.FindPhoneCommand) {
        val decision = mutex.withLock { processor.apply(command) }
        apply(decision)
    }

    suspend fun stopLocally() {
        val decision = mutex.withLock { processor.stopLocally(UUID.randomUUID().toString()) }
        apply(decision)
    }

    fun close() {
        timeoutJob?.cancel()
        timeoutJob = null
        signal.stop()
        FindPhoneStateHolder.set(FindPhoneUiState())
    }

    private suspend fun apply(decision: FindPhoneDecision) {
        when (decision.effect) {
            FindPhoneEffect.START -> startSignal(decision.state.sessionId)
            FindPhoneEffect.STOP -> stopSignal()
            FindPhoneEffect.NONE -> Unit
        }
        sendState(decision.state)
    }

    private fun startSignal(sessionId: String) {
        val expiresAt = System.currentTimeMillis() + FIND_PHONE_TIMEOUT_MS
        FindPhoneStateHolder.set(FindPhoneUiState(active = true, sessionId = sessionId, expiresAt = expiresAt))
        signal.start(sessionId)
        timeoutJob?.cancel()
        timeoutJob =
            scope.launch {
                delay(FIND_PHONE_TIMEOUT_MS)
                val decision = mutex.withLock { processor.timeout(sessionId) } ?: return@launch
                apply(decision)
            }
    }

    private fun stopSignal() {
        timeoutJob?.cancel()
        timeoutJob = null
        signal.stop()
        FindPhoneStateHolder.set(FindPhoneUiState())
    }
}

internal interface FindPhoneSignal {
    fun start(sessionId: String)

    fun stop()
}

private class AndroidFindPhoneSignal(
    context: Context,
    private val scope: CoroutineScope,
) : FindPhoneSignal {
    private val context = context.applicationContext
    private val notificationManager = context.getSystemService(NotificationManager::class.java)
    private val cameraManager = context.getSystemService(CameraManager::class.java)
    private val vibrator = context.getSystemService(VibratorManager::class.java).defaultVibrator
    private var torchJob: Job? = null
    private var torchId: String? = null
    private var fallbackRingtone: Ringtone? = null

    override fun start(sessionId: String) {
        createAlarmChannel()
        notificationManager.notify(FIND_PHONE_NOTIFICATION_ID, buildNotification(sessionId))
        if (!notificationManager.areNotificationsEnabled()) startFallbackAlarm()
        @Suppress("DEPRECATION")
        vibrator.vibrate(
            VibrationEffect.createWaveform(longArrayOf(0, 700, 300), 0),
            alarmAudioAttributes(),
        )
        startTorch()
        launchScreenWhenAppIsForeground()
    }

    override fun stop() {
        notificationManager.cancel(FIND_PHONE_NOTIFICATION_ID)
        fallbackRingtone?.stop()
        fallbackRingtone = null
        vibrator.cancel()
        torchJob?.cancel()
        torchJob = null
        torchId?.let { id -> runCatching { cameraManager.setTorchMode(id, false) } }
        torchId = null
    }

    private fun createAlarmChannel() {
        val alarmUri = defaultAlarmUri()
        val channel =
            NotificationChannel(
                FIND_PHONE_CHANNEL_ID,
                context.getString(R.string.find_phone_notification_channel_name),
                NotificationManager.IMPORTANCE_HIGH,
            ).apply {
                description = context.getString(R.string.find_phone_notification_channel_description)
                setSound(alarmUri, alarmAudioAttributes())
                enableVibration(false)
                lockscreenVisibility = Notification.VISIBILITY_PUBLIC
                if (notificationManager.isNotificationPolicyAccessGranted) setBypassDnd(true)
            }
        notificationManager.createNotificationChannel(channel)
    }

    private fun startFallbackAlarm() {
        fallbackRingtone =
            RingtoneManager.getRingtone(context, defaultAlarmUri())?.apply {
                audioAttributes = alarmAudioAttributes()
                isLooping = true
                play()
            }
    }

    private fun defaultAlarmUri() =
        RingtoneManager.getDefaultUri(RingtoneManager.TYPE_ALARM)
            ?: RingtoneManager.getDefaultUri(RingtoneManager.TYPE_RINGTONE)

    private fun alarmAudioAttributes(): AudioAttributes =
        AudioAttributes
            .Builder()
            .setUsage(AudioAttributes.USAGE_ALARM)
            .setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION)
            .build()

    private fun buildNotification(sessionId: String): Notification {
        val screenIntent =
            Intent(context, FindPhoneActivity::class.java)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP)
        val screenPendingIntent =
            PendingIntent.getActivity(
                context,
                sessionId.hashCode(),
                screenIntent,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
            )
        val stopPendingIntent =
            PendingIntent.getService(
                context,
                FIND_PHONE_NOTIFICATION_ID,
                Intent(context, ConnectionService::class.java).setAction(ConnectionService.ACTION_STOP_FIND_PHONE),
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
            )
        return NotificationCompat
            .Builder(context, FIND_PHONE_CHANNEL_ID)
            .setSmallIcon(com.skeinlink.design.R.drawable.skeinlink_status_icon)
            .setContentTitle(
                context.getString(
                    R.string.find_phone_title,
                    com.skeinlink.core.pairing.ActivePeerPlatformHolder.currentLabel,
                ),
            ).setContentText(context.getString(R.string.find_phone_notification_body))
            .setCategory(NotificationCompat.CATEGORY_ALARM)
            .setPriority(NotificationCompat.PRIORITY_MAX)
            .setVisibility(NotificationCompat.VISIBILITY_PUBLIC)
            .setFullScreenIntent(screenPendingIntent, true)
            .setContentIntent(screenPendingIntent)
            .addAction(0, context.getString(R.string.find_phone_stop), stopPendingIntent)
            .setOngoing(true)
            .build()
            .apply { flags = flags or Notification.FLAG_INSISTENT }
    }

    private fun startTorch() {
        if (
            ContextCompat.checkSelfPermission(context, Manifest.permission.CAMERA) !=
            PackageManager.PERMISSION_GRANTED
        ) {
            return
        }
        torchId =
            runCatching {
                cameraManager.cameraIdList.firstOrNull { id ->
                    val characteristics = cameraManager.getCameraCharacteristics(id)
                    characteristics.get(CameraCharacteristics.FLASH_INFO_AVAILABLE) == true
                }
            }.getOrNull()
        val id = torchId ?: return
        torchJob =
            scope.launch {
                var enabled = true
                while (true) {
                    runCatching { cameraManager.setTorchMode(id, enabled) }
                    enabled = !enabled
                    delay(TORCH_PULSE_MS)
                }
            }
    }

    private fun launchScreenWhenAppIsForeground() {
        val processInfo = ActivityManager.RunningAppProcessInfo()
        ActivityManager.getMyMemoryState(processInfo)
        if (processInfo.importance > ActivityManager.RunningAppProcessInfo.IMPORTANCE_FOREGROUND) return
        runCatching {
            context.startActivity(
                Intent(context, FindPhoneActivity::class.java)
                    .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP),
            )
        }
    }
}
