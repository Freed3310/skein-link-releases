package com.skeinlink.app

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.media.MediaMetadataRetriever
import android.net.Uri
import android.provider.Telephony
import androidx.core.net.toUri
import com.skeinlink.core.protocol.Message
import java.io.ByteArrayOutputStream

internal class MmsDataSource(
    private val context: Context,
) {
    fun cursor() =
        context.contentResolver.query(
            Telephony.Mms.CONTENT_URI,
            arrayOf(Telephony.Mms._ID, Telephony.Mms.THREAD_ID, Telephony.Mms.DATE, Telephony.Mms.READ),
            null,
            null,
            "${Telephony.Mms.DATE} DESC",
        )

    fun items(threadId: String): List<Message.SmsItem> {
        val result = mutableListOf<Message.SmsItem>()
        context.contentResolver
            .query(
                Telephony.Mms.CONTENT_URI,
                arrayOf(Telephony.Mms._ID, Telephony.Mms.DATE, Telephony.Mms.MESSAGE_BOX),
                "${Telephony.Mms.THREAD_ID} = ?",
                arrayOf(threadId),
                "${Telephony.Mms.DATE} DESC LIMIT 100",
            )?.use { cursor ->
                while (cursor.moveToNext()) {
                    val id = cursor.getString(0)
                    val parts = parts(id)
                    result +=
                        Message.SmsItem(
                            messageId = "mms:$id",
                            body = parts.body,
                            timestamp = cursor.getLong(1) * 1_000L,
                            outgoing = cursor.getInt(2) == Telephony.Mms.MESSAGE_BOX_SENT,
                            attachmentData = parts.thumbnail,
                            attachmentMimeType = parts.mimeType,
                            attachmentName = parts.name,
                        )
                }
            }
        return result
    }

    private fun isMedia(type: String) = type.startsWith("image/") || type.startsWith("video/")

    fun parts(
        mmsId: String,
        includeThumbnail: Boolean = true,
    ): MmsParts {
        var body = ""
        var thumbnail: ByteArray? = null
        var mimeType: String? = null
        var name: String? = null
        context.contentResolver
            .query(
                "content://mms/part".toUri(),
                arrayOf("_id", "ct", "text", "name", "cl"),
                "mid = ?",
                arrayOf(mmsId),
                null,
            )?.use { cursor ->
                while (cursor.moveToNext()) {
                    val partId = cursor.getString(0)
                    val type = cursor.getString(1).orEmpty()
                    if (type == "text/plain") {
                        body = cursor.getString(2).orEmpty()
                    } else if (includeThumbnail && thumbnail == null && isMedia(type)) {
                        thumbnail = mediaThumbnail("content://mms/part/$partId".toUri(), type)
                        mimeType = type
                        name = cursor.getString(3) ?: cursor.getString(4)
                    }
                }
            }
        return MmsParts(body, thumbnail, mimeType, name)
    }

    fun address(mmsId: String): String {
        val addresses =
            context.contentResolver
                .query(
                    "content://mms/$mmsId/addr".toUri(),
                    arrayOf("address", "type"),
                    null,
                    null,
                    null,
                )?.use { cursor -> readAddresses(cursor) }
                .orEmpty()
        return addresses.firstOrNull { it.preferred }?.value ?: addresses.firstOrNull()?.value.orEmpty()
    }

    private fun readAddresses(cursor: android.database.Cursor): List<MmsAddress> =
        buildList {
            while (cursor.moveToNext()) {
                val value = cursor.getString(0).orEmpty()
                if (value != "insert-address-token" && value.isNotBlank()) {
                    add(MmsAddress(value, cursor.getInt(1) == 137 || cursor.getInt(1) == 151))
                }
            }
        }

    private fun mediaThumbnail(
        uri: Uri,
        mimeType: String,
    ): ByteArray? =
        runCatching {
            val bitmap = if (mimeType.startsWith("video/")) videoThumbnail(uri) else imageThumbnail(uri)
            bitmap?.let {
                ByteArrayOutputStream().use { output ->
                    it.compress(Bitmap.CompressFormat.JPEG, 72, output)
                    output.toByteArray()
                }
            }
        }.getOrNull()

    private fun videoThumbnail(uri: Uri): Bitmap? =
        MediaMetadataRetriever().let { retriever ->
            try {
                retriever.setDataSource(context, uri)
                retriever.getFrameAtTime(0, MediaMetadataRetriever.OPTION_CLOSEST_SYNC)
            } finally {
                retriever.release()
            }
        }

    private fun imageThumbnail(uri: Uri): Bitmap? {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        context.contentResolver.openInputStream(uri)?.use { BitmapFactory.decodeStream(it, null, bounds) }
        var sample = 1
        while (maxOf(bounds.outWidth, bounds.outHeight) / sample > 480) sample *= 2
        val options = BitmapFactory.Options().apply { inSampleSize = sample }
        return context.contentResolver.openInputStream(uri)?.use { BitmapFactory.decodeStream(it, null, options) }
    }
}

internal data class MmsParts(
    val body: String,
    val thumbnail: ByteArray?,
    val mimeType: String?,
    val name: String?,
)

private data class MmsAddress(
    val value: String,
    val preferred: Boolean,
)
