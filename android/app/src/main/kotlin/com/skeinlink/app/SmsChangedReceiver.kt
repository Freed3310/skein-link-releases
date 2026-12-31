package com.skeinlink.app

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.provider.Telephony
import com.skeinlink.features.notifications.OneTimeCodeExtractor
import com.skeinlink.features.notifications.OneTimeCodeOutbox

class SmsChangedReceiver : BroadcastReceiver() {
    override fun onReceive(
        context: Context,
        intent: Intent,
    ) {
        if (intent.action != Telephony.Sms.Intents.SMS_RECEIVED_ACTION) return
        if (!PersonalDataSettingsStore
                .getInstance(context)
                .settings.value.messagesEnabled
        ) {
            return
        }
        val body =
            Telephony.Sms.Intents
                .getMessagesFromIntent(intent)
                .joinToString(separator = "") { it.messageBody.orEmpty() }
        OneTimeCodeExtractor.extract(body)?.let {
            OneTimeCodeOutbox.getInstance(context.applicationContext).offer(it)
        }
        PersonalDataEvents.scheduleSmsChanged()
    }
}
