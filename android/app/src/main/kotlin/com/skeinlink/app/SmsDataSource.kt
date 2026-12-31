package com.skeinlink.app

import android.Manifest
import android.content.Context
import android.provider.Telephony
import android.telephony.SmsManager
import androidx.core.net.toUri
import com.skeinlink.core.protocol.Message

internal class SmsDataSource(
    private val context: Context,
    private val contacts: ContactDataSource,
) {
    private val mms = MmsDataSource(context)

    fun delete(messageId: String) {
        check(Telephony.Sms.getDefaultSmsPackage(context) == context.packageName) {
            "default_sms_app_required"
        }
        val deleted =
            if (messageId.startsWith("thread:")) {
                val threadId = messageId.removePrefix("thread:").toLongOrNull() ?: error("invalid_request")
                context.contentResolver.delete("content://mms-sms/conversations/$threadId".toUri(), null, null)
            } else {
                val (uri, id) =
                    if (messageId.startsWith("mms:")) {
                        Telephony.Mms.CONTENT_URI to messageId.removePrefix("mms:")
                    } else {
                        Telephony.Sms.CONTENT_URI to messageId
                    }
                require(id.isNotBlank()) { "invalid_request" }
                context.contentResolver.delete(uri, "_id = ?", arrayOf(id))
            }
        check(deleted > 0) { "entry_not_found" }
    }

    fun threads(): List<Message.SmsConversation> {
        requirePersonalPermission(context, Manifest.permission.READ_SMS)
        val contactsByNumber =
            if (hasPersonalPermission(context, Manifest.permission.READ_CONTACTS)) contacts.byNumber() else emptyMap()
        val threads = linkedMapOf<String, Message.SmsConversation>()
        appendSmsThreads(threads, contactsByNumber)
        appendMmsThreads(threads, contactsByNumber)
        return threads.values.sortedByDescending(Message.SmsConversation::timestamp)
    }

    fun thread(
        threadId: String,
        address: String,
    ): Message.SmsThread {
        requirePersonalPermission(context, Manifest.permission.READ_SMS)
        val items = mutableListOf<Message.SmsItem>()
        val byAddress = threadId.isBlank() || threadId.startsWith("address:")
        context.contentResolver
            .query(
                Telephony.Sms.CONTENT_URI,
                arrayOf(Telephony.Sms._ID, Telephony.Sms.BODY, Telephony.Sms.DATE, Telephony.Sms.TYPE),
                if (byAddress) "${Telephony.Sms.ADDRESS}=?" else "${Telephony.Sms.THREAD_ID}=?",
                arrayOf(if (byAddress) address else threadId),
                "${Telephony.Sms.DATE} DESC LIMIT 300",
            )?.use { cursor ->
                while (cursor.moveToNext()) {
                    items +=
                        Message.SmsItem(
                            messageId = cursor.getString(0),
                            body = cursor.getString(1).orEmpty(),
                            timestamp = cursor.getLong(2),
                            outgoing = cursor.getInt(3) == Telephony.Sms.MESSAGE_TYPE_SENT,
                        )
                }
            }
        if (!byAddress && threadId.isNotBlank()) items += mms.items(threadId)
        val name =
            if (hasPersonalPermission(context, Manifest.permission.READ_CONTACTS)) {
                contacts.byNumber()[contacts.normalize(address)]?.displayName
            } else {
                null
            }
        return Message.SmsThread("", threadId, address, name ?: address, items.sortedBy(Message.SmsItem::timestamp))
    }

    @Suppress("DEPRECATION")
    fun send(
        address: String,
        text: String,
    ) {
        requirePersonalPermission(context, Manifest.permission.SEND_SMS)
        require(address.isNotBlank() && text.isNotBlank())
        SmsManager.getDefault().sendTextMessage(address, null, text, null, null)
    }

    private fun appendSmsThreads(
        threads: MutableMap<String, Message.SmsConversation>,
        contactsByNumber: Map<String, Message.ContactInfo>,
    ) {
        smsCursor()?.use { cursor ->
            val thread = cursor.getColumnIndexOrThrow(Telephony.Sms.THREAD_ID)
            val address = cursor.getColumnIndexOrThrow(Telephony.Sms.ADDRESS)
            val body = cursor.getColumnIndexOrThrow(Telephony.Sms.BODY)
            val date = cursor.getColumnIndexOrThrow(Telephony.Sms.DATE)
            val read = cursor.getColumnIndexOrThrow(Telephony.Sms.READ)
            while (cursor.moveToNext()) {
                val id = cursor.getString(thread)
                val phone = cursor.getString(address).orEmpty()
                val existing = threads[id]
                if (existing == null) {
                    val contact = contactsByNumber[contacts.normalize(phone)]
                    threads[id] =
                        Message.SmsConversation(
                            threadId = id,
                            address = phone,
                            displayName = contact?.displayName ?: phone,
                            preview = cursor.getString(body).orEmpty(),
                            timestamp = cursor.getLong(date),
                            unreadCount = if (cursor.getInt(read) == 0) 1 else 0,
                            photoThumbnail = contact?.photoThumbnail,
                        )
                } else if (cursor.getInt(read) == 0) {
                    threads[id] = existing.copy(unreadCount = existing.unreadCount + 1)
                }
            }
        }
    }

    private fun appendMmsThreads(
        threads: MutableMap<String, Message.SmsConversation>,
        contactsByNumber: Map<String, Message.ContactInfo>,
    ) {
        mms.cursor()?.use { cursor ->
            val idIndex = cursor.getColumnIndexOrThrow(Telephony.Mms._ID)
            val threadIndex = cursor.getColumnIndexOrThrow(Telephony.Mms.THREAD_ID)
            val dateIndex = cursor.getColumnIndexOrThrow(Telephony.Mms.DATE)
            val readIndex = cursor.getColumnIndexOrThrow(Telephony.Mms.READ)
            while (cursor.moveToNext()) {
                val mmsId = cursor.getString(idIndex)
                val threadId = cursor.getString(threadIndex)
                val timestamp = cursor.getLong(dateIndex) * 1_000L
                val existing = threads[threadId]
                if (existing == null || timestamp > existing.timestamp) {
                    val address = mms.address(mmsId)
                    val preview = mms.parts(mmsId, includeThumbnail = false).body.ifBlank { "Photo/Video" }
                    val resolvedAddress = address.ifBlank { existing?.address.orEmpty() }
                    val contact = contactsByNumber[contacts.normalize(resolvedAddress)]
                    threads[threadId] =
                        Message.SmsConversation(
                            threadId = threadId,
                            address = resolvedAddress,
                            displayName = contact?.displayName ?: existing?.displayName ?: resolvedAddress,
                            preview = preview,
                            timestamp = timestamp,
                            unreadCount = unreadCount(existing, cursor.getInt(readIndex)),
                            photoThumbnail = contact?.photoThumbnail ?: existing?.photoThumbnail,
                        )
                } else if (cursor.getInt(readIndex) == 0) {
                    threads[threadId] = existing.copy(unreadCount = existing.unreadCount + 1)
                }
            }
        }
    }

    private fun smsCursor() =
        context.contentResolver.query(
            Telephony.Sms.CONTENT_URI,
            arrayOf(
                Telephony.Sms.THREAD_ID,
                Telephony.Sms.ADDRESS,
                Telephony.Sms.BODY,
                Telephony.Sms.DATE,
                Telephony.Sms.READ,
            ),
            null,
            null,
            "${Telephony.Sms.DATE} DESC",
        )

    private fun unreadCount(
        existing: Message.SmsConversation?,
        read: Int,
    ): Int = (existing?.unreadCount ?: 0) + if (read == 0) 1 else 0
}
