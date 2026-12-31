package com.skeinlink.features.mirror

import android.app.Activity
import android.content.Context
import android.content.Intent
import android.view.Surface
import androidx.core.content.ContextCompat
import com.skeinlink.core.mirror.AdaptiveMirrorQuality
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.protocol.Message
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

enum class ScreenMirrorStage {
    IDLE,
    CONNECTING,
    STREAMING,
    ERROR,
}

data class ScreenMirrorState(
    val stage: ScreenMirrorStage = ScreenMirrorStage.IDLE,
    val deviceName: String = "",
    val startedAtMillis: Long? = null,
    val error: String? = null,
)

object ScreenMirrorController {
    @Volatile internal var qualityController: AdaptiveMirrorQuality? = null

    fun applyQualityFeedback(feedback: Message.MirrorFeedback) {
        qualityController?.accept(feedback, android.os.SystemClock.elapsedRealtime())
    }

    private val mutableState = MutableStateFlow(ScreenMirrorState())
    val state: StateFlow<ScreenMirrorState> = mutableState.asStateFlow()

    @Volatile private var previewSurface: Surface? = null

    fun start(
        context: Context,
        resultCode: Int,
        resultData: Intent,
        device: DeviceInfo,
    ) {
        require(resultCode == Activity.RESULT_OK) { "MediaProjection consent was not granted" }
        mutableState.value =
            ScreenMirrorState(
                stage = ScreenMirrorStage.CONNECTING,
                deviceName = device.name,
            )
        ContextCompat.startForegroundService(
            context,
            ScreenMirrorService.startIntent(context, resultCode, resultData, device),
        )
    }

    fun stop(context: Context) {
        context.startService(ScreenMirrorService.stopIntent(context))
    }

    internal fun update(state: ScreenMirrorState) {
        mutableState.value = state
    }

    internal fun attachPreviewSurface(surface: Surface) {
        previewSurface = surface
    }

    internal fun detachPreviewSurface(surface: Surface) {
        if (previewSurface === surface) previewSurface = null
    }

    internal fun currentPreviewSurface(): Surface? = previewSurface?.takeIf { it.isValid }
}
