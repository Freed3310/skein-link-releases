package com.skeinlink.app

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.media.AudioManager
import android.os.Bundle
import android.telecom.TelecomManager
import androidx.core.content.ContextCompat
import androidx.core.net.toUri

internal class CallController(
    private val context: Context,
) {
    fun place(number: String) {
        check(
            ContextCompat.checkSelfPermission(context, Manifest.permission.CALL_PHONE) ==
                PackageManager.PERMISSION_GRANTED,
        ) { "permission_required" }
        require(number.isNotBlank()) { "invalid_request" }
        context.getSystemService(TelecomManager::class.java).placeCall("tel:$number".toUri(), Bundle.EMPTY)
    }

    fun perform(action: String): Boolean {
        check(
            ContextCompat.checkSelfPermission(context, Manifest.permission.ANSWER_PHONE_CALLS) ==
                PackageManager.PERMISSION_GRANTED,
        ) { "permission_required" }
        val telecom = context.getSystemService(TelecomManager::class.java)
        return when (action) {
            "answer" -> {
                telecom.acceptRingingCall()
                true
            }
            "decline", "hang_up" -> telecom.endCall()
            "mute", "unmute" -> setMuted(action == "mute")
            else -> false
        }
    }

    private fun setMuted(muted: Boolean): Boolean {
        val audio = context.getSystemService(AudioManager::class.java)
        audio.isMicrophoneMute = muted
        return audio.isMicrophoneMute == muted
    }
}
