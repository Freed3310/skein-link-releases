package com.skeinlink.app

import android.database.ContentObserver
import android.os.Handler
import android.provider.Telephony

internal class SmsStoreObserver(
    handler: Handler,
) : ContentObserver(handler) {
    override fun onChange(selfChange: Boolean) {
        PersonalDataEvents.scheduleSmsChanged()
    }

    companion object {
        val uri = Telephony.Sms.CONTENT_URI
    }
}
