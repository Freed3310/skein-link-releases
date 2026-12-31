package com.skeinlink.app

import android.content.Context
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.protocol.Message
import com.skeinlink.features.files.sendMmsWithAttachment

internal class MmsMessageSender(
    private val context: Context,
) {
    suspend fun send(
        request: Message.SendMms,
        device: DeviceInfo,
    ) = sendMmsWithAttachment(context, request, device)
}
