package com.skeinlink.app

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.telecom.TelecomManager
import android.telephony.TelephonyManager
import androidx.core.content.ContextCompat
import com.skeinlink.core.protocol.Message
import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow

object PersonalDataEvents {
    private val mainHandler = Handler(Looper.getMainLooper())
    private val emitSmsChanged =
        Runnable {
            emit(Message.SmsChanged(System.currentTimeMillis()))
        }
    val outgoing =
        MutableSharedFlow<Message>(
            extraBufferCapacity = 16,
            onBufferOverflow = BufferOverflow.DROP_OLDEST,
        )

    val callState = MutableStateFlow(Message.CallState(state = "idle"))

    fun emit(message: Message) {
        if (message is Message.CallState) {
            callState.value = message
        } else {
            outgoing.tryEmit(message)
        }
    }

    fun scheduleSmsChanged(delayMillis: Long = 650L) {
        mainHandler.removeCallbacks(emitSmsChanged)
        mainHandler.postDelayed(emitSmsChanged, delayMillis)
    }

    fun rememberCallState(
        context: Context,
        state: Message.CallState,
    ) {
        callState.value = state
        val editor = context.getSharedPreferences(CALL_PREFS, Context.MODE_PRIVATE).edit()
        if (state.state == "idle") {
            editor.clear().apply()
        } else {
            editor
                .putString(CALL_STATE, state.state)
                .putString(CALL_NUMBER, state.phoneNumber)
                .putString(CALL_NAME, state.displayName)
                .putLong(CALL_STARTED_AT, state.startedAt)
                .putBoolean(CALL_DND_ACTIVE, state.isDoNotDisturbActive)
                .apply()
        }
    }

    fun restoreCallState(context: Context): Message.CallState {
        val preferences = context.getSharedPreferences(CALL_PREFS, Context.MODE_PRIVATE)
        return Message
            .CallState(
                state = preferences.getString(CALL_STATE, "idle").orEmpty().ifBlank { "idle" },
                phoneNumber = preferences.getString(CALL_NUMBER, "").orEmpty(),
                displayName = preferences.getString(CALL_NAME, "").orEmpty(),
                startedAt = preferences.getLong(CALL_STARTED_AT, 0),
                isDoNotDisturbActive = preferences.getBoolean(CALL_DND_ACTIVE, false),
            ).also { callState.value = it }
    }

    @Suppress("DEPRECATION")
    fun reconcileWithSystem(context: Context): Message.CallState {
        val remembered = restoreCallState(context)
        val hasPermission =
            ContextCompat.checkSelfPermission(context, Manifest.permission.READ_PHONE_STATE) ==
                PackageManager.PERMISSION_GRANTED
        if (remembered.state == "idle" || !hasPermission) return remembered

        val telecomInCall =
            runCatching { context.getSystemService(TelecomManager::class.java)?.isInCall == true }
                .getOrDefault(false)
        val telephonyState =
            runCatching {
                val manager = context.getSystemService(TelephonyManager::class.java)
                if (manager == null) {
                    TelephonyManager.CALL_STATE_IDLE
                } else if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                    manager.callStateForSubscription
                } else {
                    manager.callState
                }
            }.getOrDefault(TelephonyManager.CALL_STATE_IDLE)
        val systemHasActiveCall = telecomInCall || telephonyState != TelephonyManager.CALL_STATE_IDLE
        return reconcileCallState(remembered, systemHasActiveCall).also { reconciled ->
            if (reconciled != remembered) rememberCallState(context, reconciled)
        }
    }

    private const val CALL_PREFS = "personal_call_state"
    private const val CALL_STATE = "state"
    private const val CALL_NUMBER = "number"
    private const val CALL_NAME = "display_name"
    private const val CALL_STARTED_AT = "started_at"
    private const val CALL_DND_ACTIVE = "dnd_active"
}

internal fun reconcileCallState(
    remembered: Message.CallState,
    systemHasActiveCall: Boolean,
): Message.CallState =
    if (remembered.state != "idle" && !systemHasActiveCall) {
        Message.CallState(state = "idle")
    } else {
        remembered
    }
