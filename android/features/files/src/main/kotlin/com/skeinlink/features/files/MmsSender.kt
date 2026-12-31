package com.skeinlink.features.files

import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.telephony.SmsManager
import android.telephony.SubscriptionManager
import android.util.Log
import androidx.core.content.FileProvider
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.protocol.Message
import java.io.ByteArrayOutputStream
import java.io.File
import java.util.UUID

internal class MmsSender(
    private val context: Context,
) {
    fun send(
        address: String,
        text: String,
        attachment: MmsAttachment?,
    ) {
        val destination = address.trim()
        require(destination.isNotEmpty()) { "mms_address_empty" }
        val pdu = MmsPdu.sendRequest(UUID.randomUUID().toString(), destination, text, attachment)
        val file = File(pduDirectory(), "mms-${System.currentTimeMillis()}.pdu")
        file.writeBytes(pdu)
        val uri = FileProvider.getUriForFile(context, "${context.packageName}.mms", file)
        Log.i(TAG, "Submitting MMS PDU: bytes=${pdu.size}, attachment=${attachment != null}")
        context.grantUriPermission(MMS_SERVICE_PACKAGE, uri, Intent.FLAG_GRANT_READ_URI_PERMISSION)
        try {
            val subscriptionId = SubscriptionManager.getDefaultSmsSubscriptionId()
            val manager =
                context.getSystemService(SmsManager::class.java).let { systemManager ->
                    if (SubscriptionManager.isValidSubscriptionId(subscriptionId)) {
                        systemManager.createForSubscriptionId(subscriptionId)
                    } else {
                        systemManager
                    }
                }
            manager.sendMultimediaMessage(context, uri, null, null, sentIntent(file))
        } catch (e: IllegalArgumentException) {
            file.delete()
            throw e
        }
    }

    private fun sentIntent(file: File): PendingIntent =
        PendingIntent.getBroadcast(
            context,
            file.hashCode(),
            Intent(ACTION_MMS_SENT).setPackage(context.packageName).putExtra(EXTRA_PDU_PATH, file.absolutePath),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )

    private fun pduDirectory(): File = File(context.cacheDir, "mms").apply { mkdirs() }

    companion object {
        const val ACTION_MMS_SENT = "com.skeinlink.app.action.MMS_SENT"
        const val EXTRA_PDU_PATH = "pduPath"
        private const val MMS_SERVICE_PACKAGE = "com.android.mms.service"
        private const val TAG = "PersonalMessages"
    }
}

suspend fun sendMmsWithAttachment(
    context: Context,
    request: Message.SendMms,
    device: DeviceInfo,
) {
    val attachment =
        if (request.downloadToken.isEmpty()) {
            null
        } else {
            val buffer = ByteArrayOutputStream()
            FileTransferClient(device).download(
                token = request.downloadToken,
                serverPort = request.serverPort,
                expectedSize = request.sizeBytes,
                output = buffer,
            ) { }
            MmsAttachment(request.fileName, request.mimeType, buffer.toByteArray())
        }
    MmsSender(context).send(request.address, request.text, attachment)
}
