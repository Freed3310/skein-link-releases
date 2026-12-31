package com.skeinlink.app

import android.app.NotificationManager
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.telephony.TelephonyManager
import com.skeinlink.core.protocol.Message

class PhoneStateReceiver : BroadcastReceiver() {
    override fun onReceive(
        context: Context,
        intent: Intent,
    ) {
        val wire = wireState(intent)
        val callsEnabled =
            PersonalDataSettingsStore
                .getInstance(context)
                .settings.value.callsEnabled
        if (intent.action == TelephonyManager.ACTION_PHONE_STATE_CHANGED && callsEnabled && wire != null) {
            reportChangedState(context, intent, wire)
        }
    }

    private fun reportChangedState(
        context: Context,
        intent: Intent,
        wire: String,
    ) {
        val remembered = PersonalDataEvents.restoreCallState(context)
        val reportedNumber = intent.getStringExtra(TelephonyManager.EXTRA_INCOMING_NUMBER).orEmpty()
        val reduced =
            reducePhoneState(remembered, wire, reportedNumber).copy(
                isDoNotDisturbActive = context.isDoNotDisturbActive(),
            )
        if (reduced != remembered) {
            val number = reduced.phoneNumber
            val displayName = if (number.isBlank()) "" else PersonalDataProvider(context).displayName(number)
            val startedAt =
                when (reduced.state) {
                    "active" -> remembered.startedAt.takeIf { it > 0 } ?: System.currentTimeMillis()
                    else -> 0
                }
            PersonalDataEvents.rememberCallState(
                context,
                Message.CallState(
                    state = reduced.state,
                    phoneNumber = number,
                    displayName = displayName,
                    startedAt = startedAt,
                    isDoNotDisturbActive = reduced.isDoNotDisturbActive,
                ),
            )
        }
    }

    private fun wireState(intent: Intent): String? =
        when (intent.getStringExtra(TelephonyManager.EXTRA_STATE)) {
            TelephonyManager.EXTRA_STATE_RINGING -> "ringing"
            TelephonyManager.EXTRA_STATE_OFFHOOK -> "active"
            TelephonyManager.EXTRA_STATE_IDLE -> "idle"
            else -> null
        }
}

private fun Context.isDoNotDisturbActive(): Boolean =
    try {
        when (getSystemService(NotificationManager::class.java).currentInterruptionFilter) {
            NotificationManager.INTERRUPTION_FILTER_PRIORITY,
            NotificationManager.INTERRUPTION_FILTER_ALARMS,
            NotificationManager.INTERRUPTION_FILTER_NONE,
            -> true
            else -> false
        }
    } catch (_: SecurityException) {
        false
    }

internal fun reducePhoneState(
    remembered: Message.CallState,
    wireState: String,
    reportedNumber: String,
): Message.CallState {
    if (remembered.state != "idle" && wireState == "ringing") {
        val differentKnownCaller =
            remembered.phoneNumber.isNotBlank() &&
                reportedNumber.isNotBlank() &&
                remembered.phoneNumber != reportedNumber
        if (differentKnownCaller) return remembered
    }
    return remembered.copy(
        state = wireState,
        phoneNumber = reportedNumber.ifBlank { remembered.phoneNumber },
        startedAt = if (wireState == "active") remembered.startedAt else 0,
    )
}
