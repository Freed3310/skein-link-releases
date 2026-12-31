package com.skeinlink.features.mirror

import android.content.Context
import android.view.Surface
import androidx.core.content.ContextCompat
import com.skeinlink.core.pairing.DeviceInfo
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

data class MacScreenMirrorState(
    val stage: ScreenMirrorStage = ScreenMirrorStage.IDLE,
    val requestPending: Boolean = false,
    val deviceName: String = "",
    val width: Int = 0,
    val height: Int = 0,
    val startedAtMillis: Long? = null,
    val error: String? = null,
)

object MacScreenMirrorController {
    private val mutableState = MutableStateFlow(MacScreenMirrorState())
    val state: StateFlow<MacScreenMirrorState> = mutableState.asStateFlow()

    @Volatile private var previewSurface: Surface? = null

    fun start(
        context: Context,
        device: DeviceInfo,
        startedAtMillis: Long? = null,
    ) {
        if (mutableState.value.stage == ScreenMirrorStage.STREAMING ||
            mutableState.value.stage == ScreenMirrorStage.CONNECTING
        ) {
            return
        }
        mutableState.value =
            MacScreenMirrorState(
                stage = ScreenMirrorStage.CONNECTING,
                deviceName = device.name,
                startedAtMillis = startedAtMillis,
            )
        ContextCompat.startForegroundService(
            context,
            MacScreenMirrorService.startIntent(context, device, startedAtMillis),
        )
    }

    fun markRequested(deviceName: String) {
        if (mutableState.value.stage.isActive) return
        mutableState.value = MacScreenMirrorState(requestPending = true, deviceName = deviceName)
    }

    fun stop(context: Context) {
        context.startService(MacScreenMirrorService.stopIntent(context))
    }

    fun remoteStopped(
        context: Context,
        error: String? = null,
    ) {
        if (mutableState.value.stage != ScreenMirrorStage.IDLE) {
            context.startService(MacScreenMirrorService.stopIntent(context))
        }
        mutableState.value =
            if (error == null) {
                MacScreenMirrorState()
            } else {
                MacScreenMirrorState(stage = ScreenMirrorStage.ERROR, error = error)
            }
    }

    internal fun update(state: MacScreenMirrorState) {
        mutableState.value = state
    }

    internal fun attachPreviewSurface(surface: Surface) {
        previewSurface = surface
    }

    internal fun detachPreviewSurface(surface: Surface) {
        if (previewSurface === surface) previewSurface = null
    }

    internal fun currentPreviewSurface(): Surface? = previewSurface?.takeIf { it.isValid }

    private val ScreenMirrorStage.isActive: Boolean
        get() = this == ScreenMirrorStage.CONNECTING || this == ScreenMirrorStage.STREAMING
}
