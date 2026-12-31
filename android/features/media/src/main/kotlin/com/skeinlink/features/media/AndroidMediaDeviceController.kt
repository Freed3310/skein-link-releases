package com.skeinlink.features.media

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.util.Log
import androidx.core.content.ContextCompat
import com.skeinlink.core.pairing.DeviceInfo
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

data class AndroidMediaDeviceState(
    val microphoneEnabled: Boolean = false,
    val microphoneStreaming: Boolean = false,
    val microphoneError: String? = null,
)

object AndroidMediaDeviceController {
    private val mutableState = MutableStateFlow(AndroidMediaDeviceState())
    val state: StateFlow<AndroidMediaDeviceState> = mutableState.asStateFlow()

    fun setMicrophoneEnabled(
        context: Context,
        device: DeviceInfo,
        enabled: Boolean,
    ) {
        val next = mutableState.value.copy(microphoneEnabled = enabled, microphoneError = null)
        mutableState.value = next
        apply(context, device, next)
    }

    fun setMicrophoneDesiredEnabled(enabled: Boolean) {
        mutableState.value =
            mutableState.value.copy(
                microphoneEnabled = enabled,
                microphoneStreaming = if (enabled) mutableState.value.microphoneStreaming else false,
                microphoneError = null,
            )
    }

    fun stop(context: Context) {
        mutableState.value = AndroidMediaDeviceState()
        context.startService(AndroidMediaDeviceService.stopIntent(context))
    }

    internal fun streamingStarted() {
        mutableState.value = mutableState.value.copy(microphoneStreaming = true, microphoneError = null)
    }

    internal fun captureRefused(error: Throwable) {
        streamingStopped(if (error is SecurityException) PERMISSION_REQUIRED else BACKGROUND_START_REFUSED)
    }

    internal fun streamingStopped(error: String? = null) {
        mutableState.value =
            mutableState.value.copy(
                microphoneEnabled = error == null && mutableState.value.microphoneEnabled,
                microphoneStreaming = false,
                microphoneError = error,
            )
    }

    internal fun reset() {
        mutableState.value = AndroidMediaDeviceState()
    }

    private fun apply(
        context: Context,
        device: DeviceInfo,
        state: AndroidMediaDeviceState,
    ) {
        if (!state.microphoneEnabled) {
            context.startService(AndroidMediaDeviceService.stopIntent(context))
            return
        }
        val permission = ContextCompat.checkSelfPermission(context, Manifest.permission.RECORD_AUDIO)
        if (permission != PackageManager.PERMISSION_GRANTED) {
            notifyCapturePermissionRequired(context)
            streamingStopped(PERMISSION_REQUIRED)
            context.startService(AndroidMediaDeviceService.stopIntent(context))
            return
        }
        val intent = AndroidMediaDeviceService.startIntent(context, device)
        try {
            ContextCompat.startForegroundService(context, intent)
        } catch (error: IllegalStateException) {
            Log.w(TAG, "Android refused to start capture from the background", error)
            streamingStopped(BACKGROUND_START_REFUSED)
        }
    }
}

private const val TAG = "MediaDevice"

internal const val BACKGROUND_START_REFUSED = "background_start_not_allowed"

internal const val PERMISSION_REQUIRED = "permission_required"
