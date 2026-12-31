package com.skeinlink.app

import android.content.Context
import com.skeinlink.core.protocol.Message

class PersonalDataProvider(
    context: Context,
) {
    private val contacts = ContactDataSource(context)
    private val messages = SmsDataSource(context, contacts)
    private val calls = CallController(context)

    fun contacts(query: String): List<Message.ContactInfo> = contacts.list(query)

    fun contact(contactId: String): Message.ContactInfo? = contacts.get(contactId)

    fun deleteMessage(messageId: String) = messages.delete(messageId)

    fun smsThreads(): List<Message.SmsConversation> = messages.threads()

    fun smsThread(
        threadId: String,
        address: String,
    ): Message.SmsThread = messages.thread(threadId, address)

    fun sendSms(
        address: String,
        text: String,
    ) = messages.send(address, text)

    fun placeCall(number: String) = calls.place(number)

    fun performCallAction(action: String): Boolean = calls.perform(action)

    fun displayName(number: String): String = contacts.displayName(number)
}
