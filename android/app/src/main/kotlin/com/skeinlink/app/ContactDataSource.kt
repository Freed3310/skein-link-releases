package com.skeinlink.app

import android.Manifest
import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.provider.ContactsContract
import com.skeinlink.core.protocol.Message
import java.io.ByteArrayOutputStream
import java.util.Locale

internal class ContactDataSource(
    private val context: Context,
) {
    fun list(query: String): List<Message.ContactInfo> {
        requirePersonalPermission(context, Manifest.permission.READ_CONTACTS)
        val byId = linkedMapOf<String, MutableContact>()
        context.contentResolver
            .query(
                ContactsContract.CommonDataKinds.Phone.CONTENT_URI,
                arrayOf(
                    ContactsContract.CommonDataKinds.Phone.CONTACT_ID,
                    ContactsContract.CommonDataKinds.Phone.DISPLAY_NAME_PRIMARY,
                    ContactsContract.CommonDataKinds.Phone.NUMBER,
                    ContactsContract.CommonDataKinds.Phone.TYPE,
                    ContactsContract.CommonDataKinds.Phone.LABEL,
                    ContactsContract.CommonDataKinds.Phone.PHOTO_THUMBNAIL_URI,
                ),
                null,
                null,
                "${ContactsContract.CommonDataKinds.Phone.DISPLAY_NAME_PRIMARY} COLLATE LOCALIZED ASC",
            )?.use { cursor ->
                val idIndex = cursor.getColumnIndexOrThrow(ContactsContract.CommonDataKinds.Phone.CONTACT_ID)
                val nameIndex =
                    cursor.getColumnIndexOrThrow(
                        ContactsContract.CommonDataKinds.Phone.DISPLAY_NAME_PRIMARY,
                    )
                val numberIndex = cursor.getColumnIndexOrThrow(ContactsContract.CommonDataKinds.Phone.NUMBER)
                val typeIndex = cursor.getColumnIndexOrThrow(ContactsContract.CommonDataKinds.Phone.TYPE)
                val labelIndex = cursor.getColumnIndexOrThrow(ContactsContract.CommonDataKinds.Phone.LABEL)
                val photoIndex =
                    cursor.getColumnIndexOrThrow(
                        ContactsContract.CommonDataKinds.Phone.PHOTO_THUMBNAIL_URI,
                    )
                while (cursor.moveToNext()) {
                    val id = cursor.getString(idIndex)
                    val name = cursor.getString(nameIndex).orEmpty().ifBlank { cursor.getString(numberIndex).orEmpty() }
                    val number = cursor.getString(numberIndex).orEmpty()
                    if (query.isBlank() || name.contains(query, true) || number.contains(query, true)) {
                        val label =
                            ContactsContract.CommonDataKinds.Phone
                                .getTypeLabel(
                                    context.resources,
                                    cursor.getInt(typeIndex),
                                    cursor.getString(labelIndex),
                                ).toString()
                        byId
                            .getOrPut(id) { MutableContact(id, name, cursor.getString(photoIndex) != null) }
                            .phones += Message.ContactPhone(label, number)
                    }
                }
            }
        return byId.values.map { contact ->
            Message.ContactInfo(
                contact.id,
                contact.name,
                contact.phones.distinctBy(Message.ContactPhone::number),
                thumbnail(contact.id, contact.hasPhoto),
            )
        }
    }

    fun get(contactId: String): Message.ContactInfo? = list("").firstOrNull { it.contactId == contactId }

    fun displayName(number: String): String =
        if (hasPersonalPermission(context, Manifest.permission.READ_CONTACTS)) {
            byNumber()[normalize(number)]?.displayName.orEmpty()
        } else {
            ""
        }

    fun byNumber(): Map<String, Message.ContactInfo> =
        list("")
            .flatMap { contact -> contact.phones.map { normalize(it.number) to contact } }
            .toMap()

    fun normalize(value: String): String = value.filter(Char::isDigit).takeLast(10).lowercase(Locale.ROOT)

    private fun thumbnail(
        contactId: String,
        hasPhoto: Boolean,
    ): ByteArray? {
        if (!hasPhoto) return null
        return runCatching {
            val encoded = photoBlob(contactId) ?: return@runCatching null
            val source = BitmapFactory.decodeByteArray(encoded, 0, encoded.size) ?: return@runCatching null
            val largestSide = maxOf(source.width, source.height)
            val thumbnail =
                if (largestSide > CONTACT_THUMBNAIL_SIZE_PX) {
                    val scale = CONTACT_THUMBNAIL_SIZE_PX.toFloat() / largestSide
                    Bitmap.createScaledBitmap(
                        source,
                        (source.width * scale).toInt().coerceAtLeast(1),
                        (source.height * scale).toInt().coerceAtLeast(1),
                        true,
                    )
                } else {
                    source
                }
            ByteArrayOutputStream().use { output ->
                thumbnail.compress(Bitmap.CompressFormat.JPEG, CONTACT_THUMBNAIL_JPEG_QUALITY, output)
                output.toByteArray().takeIf { it.size <= MAX_CONTACT_THUMBNAIL_BYTES }
            }
        }.getOrNull()
    }

    private fun photoBlob(contactId: String): ByteArray? =
        context.contentResolver
            .query(
                ContactsContract.Data.CONTENT_URI,
                arrayOf(ContactsContract.CommonDataKinds.Photo.PHOTO),
                "${ContactsContract.Data.CONTACT_ID} = ? AND ${ContactsContract.Data.MIMETYPE} = ?",
                arrayOf(contactId, ContactsContract.CommonDataKinds.Photo.CONTENT_ITEM_TYPE),
                "${ContactsContract.Data.IS_SUPER_PRIMARY} DESC",
            )?.use { cursor ->
                val photoIndex = cursor.getColumnIndexOrThrow(ContactsContract.CommonDataKinds.Photo.PHOTO)
                generateSequence { cursor.takeIf { it.moveToNext() } }
                    .mapNotNull { cursor.getBlob(photoIndex)?.takeIf(ByteArray::isNotEmpty) }
                    .firstOrNull()
            }

    private data class MutableContact(
        val id: String,
        val name: String,
        val hasPhoto: Boolean,
        val phones: MutableList<Message.ContactPhone> = mutableListOf(),
    )

    private companion object {
        const val CONTACT_THUMBNAIL_SIZE_PX = 96
        const val CONTACT_THUMBNAIL_JPEG_QUALITY = 78
        const val MAX_CONTACT_THUMBNAIL_BYTES = 32 * 1024
    }
}
