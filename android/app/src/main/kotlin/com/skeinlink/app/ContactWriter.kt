package com.skeinlink.app

import android.Manifest
import android.content.ContentProviderOperation
import android.content.Context
import android.provider.ContactsContract
import com.skeinlink.core.protocol.Message
import kotlinx.coroutines.delay

internal class ContactWriter(
    private val context: Context,
) {
    private val operations = ContactOperations()

    suspend fun save(request: Message.ContactSave): String {
        requirePersonalPermission(context, Manifest.permission.WRITE_CONTACTS)
        val name = request.displayName.trim()
        require(name.isNotEmpty()) { "invalid_request" }
        return if (request.contactId.isEmpty()) {
            create(
                name,
                request.phones,
            )
        } else {
            update(request.contactId, name, request.phones)
        }
    }

    fun delete(contactId: String) {
        requirePersonalPermission(context, Manifest.permission.WRITE_CONTACTS)
        require(contactId.isNotBlank()) { "invalid_request" }
        val rawIds = rawContactIdsFor(contactId)
        check(rawIds.isNotEmpty()) { "entry_not_found" }
        val operations = ArrayList<ContentProviderOperation>(rawIds.size)
        rawIds.forEach { rawId ->
            operations +=
                ContentProviderOperation
                    .newDelete(ContactsContract.RawContacts.CONTENT_URI)
                    .withSelection("${ContactsContract.RawContacts._ID} = ?", arrayOf(rawId))
                    .build()
        }
        context.contentResolver.applyBatch(ContactsContract.AUTHORITY, operations)
    }

    private suspend fun create(
        name: String,
        phones: List<Message.ContactPhone>,
    ): String {
        val operations = arrayListOf<ContentProviderOperation>()
        operations +=
            ContentProviderOperation
                .newInsert(ContactsContract.RawContacts.CONTENT_URI)
                .withValue(ContactsContract.RawContacts.ACCOUNT_TYPE, null)
                .withValue(ContactsContract.RawContacts.ACCOUNT_NAME, null)
                .build()
        operations += this.operations.nameInsert(name)
        phones.forEach { operations += this.operations.phoneInsert(it) }
        val results = context.contentResolver.applyBatch(ContactsContract.AUTHORITY, operations)
        val rawContactId = results.first().uri?.lastPathSegment ?: error("contact_not_saved")
        val contactId = awaitContactId(rawContactId)
        awaitAggregatedContact(contactId, name, phones)
        return contactId
    }

    private suspend fun update(
        contactId: String,
        name: String,
        phones: List<Message.ContactPhone>,
    ): String {
        val rawContactId = rawContactIdsFor(contactId).firstOrNull() ?: error("entry_not_found")
        val operations = arrayListOf<ContentProviderOperation>()
        operations +=
            ContentProviderOperation
                .newDelete(ContactsContract.Data.CONTENT_URI)
                .withSelection(
                    "${ContactsContract.Data.RAW_CONTACT_ID} = ? AND ${ContactsContract.Data.MIMETYPE} IN (?, ?)",
                    arrayOf(
                        rawContactId,
                        ContactsContract.CommonDataKinds.StructuredName.CONTENT_ITEM_TYPE,
                        ContactsContract.CommonDataKinds.Phone.CONTENT_ITEM_TYPE,
                    ),
                ).build()
        operations += this.operations.nameInsert(name, rawContactId)
        phones.forEach { operations += this.operations.phoneInsert(it, rawContactId) }
        context.contentResolver.applyBatch(ContactsContract.AUTHORITY, operations)
        awaitAggregatedContact(contactId, name, phones)
        return contactId
    }

    private suspend fun awaitContactId(rawContactId: String): String {
        repeat(PROVIDER_POLL_ATTEMPTS) {
            query(
                ContactsContract.RawContacts.CONTENT_URI,
                ContactsContract.RawContacts.CONTACT_ID,
                "${ContactsContract.RawContacts._ID} = ?",
                rawContactId,
            )?.takeIf(String::isNotBlank)?.let { return it }
            delay(PROVIDER_POLL_DELAY_MS)
        }
        error("contact_not_saved")
    }

    private suspend fun awaitAggregatedContact(
        contactId: String,
        name: String,
        phones: List<Message.ContactPhone>,
    ) {
        repeat(PROVIDER_POLL_ATTEMPTS) {
            if (isAggregatedContactVisible(contactId, name, phones)) return
            delay(PROVIDER_POLL_DELAY_MS)
        }
        error("contact_not_saved")
    }

    private fun isAggregatedContactVisible(
        contactId: String,
        name: String,
        phones: List<Message.ContactPhone>,
    ): Boolean {
        val actualNumbers = mutableSetOf<String>()
        var actualName = ""
        context.contentResolver
            .query(
                ContactsContract.CommonDataKinds.Phone.CONTENT_URI,
                arrayOf(
                    ContactsContract.CommonDataKinds.Phone.DISPLAY_NAME_PRIMARY,
                    ContactsContract.CommonDataKinds.Phone.NUMBER,
                ),
                "${ContactsContract.CommonDataKinds.Phone.CONTACT_ID} = ?",
                arrayOf(contactId),
                null,
            )?.use { cursor ->
                while (cursor.moveToNext()) {
                    actualName = cursor.getString(0).orEmpty()
                    actualNumbers += normalizeNumber(cursor.getString(1).orEmpty())
                }
            }
        val expectedNumbers = phones.mapTo(mutableSetOf()) { normalizeNumber(it.number) }
        return actualName == name && actualNumbers.containsAll(expectedNumbers)
    }

    private fun normalizeNumber(value: String): String = value.filter(Char::isDigit)

    private fun rawContactIdsFor(contactId: String): List<String> {
        val result = mutableListOf<String>()
        context.contentResolver
            .query(
                ContactsContract.RawContacts.CONTENT_URI,
                arrayOf(ContactsContract.RawContacts._ID),
                "${ContactsContract.RawContacts.CONTACT_ID} = ? AND ${ContactsContract.RawContacts.DELETED} = 0",
                arrayOf(contactId),
                null,
            )?.use { cursor ->
                while (cursor.moveToNext()) result += cursor.getString(0)
            }
        return result
    }

    private fun query(
        uri: android.net.Uri,
        column: String,
        selection: String,
        argument: String,
    ): String? =
        context.contentResolver
            .query(uri, arrayOf(column), selection, arrayOf(argument), null)
            ?.use { cursor -> if (cursor.moveToFirst()) cursor.getString(0) else null }

    private companion object {
        const val PROVIDER_POLL_ATTEMPTS = 30
        const val PROVIDER_POLL_DELAY_MS = 50L
    }
}

private class ContactOperations {
    fun nameInsert(
        name: String,
        rawContactId: String? = null,
    ): ContentProviderOperation =
        dataInsert(rawContactId)
            .withValue(
                ContactsContract.Data.MIMETYPE,
                ContactsContract.CommonDataKinds.StructuredName.CONTENT_ITEM_TYPE,
            ).withValue(ContactsContract.CommonDataKinds.StructuredName.DISPLAY_NAME, name)
            .build()

    fun phoneInsert(
        phone: Message.ContactPhone,
        rawContactId: String? = null,
    ): ContentProviderOperation =
        dataInsert(rawContactId)
            .withValue(ContactsContract.Data.MIMETYPE, ContactsContract.CommonDataKinds.Phone.CONTENT_ITEM_TYPE)
            .withValue(ContactsContract.CommonDataKinds.Phone.NUMBER, phone.number)
            .withValue(ContactsContract.CommonDataKinds.Phone.TYPE, ContactsContract.CommonDataKinds.Phone.TYPE_CUSTOM)
            .withValue(ContactsContract.CommonDataKinds.Phone.LABEL, phone.label.ifBlank { "mobile" })
            .build()

    private fun dataInsert(rawContactId: String?): ContentProviderOperation.Builder =
        ContentProviderOperation
            .newInsert(ContactsContract.Data.CONTENT_URI)
            .let { builder ->
                if (rawContactId == null) {
                    builder.withValueBackReference(ContactsContract.Data.RAW_CONTACT_ID, 0)
                } else {
                    builder.withValue(ContactsContract.Data.RAW_CONTACT_ID, rawContactId)
                }
            }
}
