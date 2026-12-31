package com.skeinlink.app

import android.content.Context
import android.util.Log
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import com.skeinlink.core.transport.DeliveryPolicy
import com.skeinlink.core.transport.TransportRouter
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.filterNotNull
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

private const val TAG = "PersonalMessages"

internal class PersonalMessageHandler(
    context: Context,
    private val settings: PersonalDataSettingsStore,
) {
    private val provider = PersonalDataProvider(context.applicationContext)
    private val mms = MmsMessageSender(context.applicationContext)
    private val contactWriter = ContactWriter(context.applicationContext)

    suspend fun handle(
        message: Message?,
        router: TransportRouter,
        sendMutex: Mutex,
        device: DeviceInfo,
    ): Boolean {
        if (!isPersonalRequest(message)) return false
        val enabled = settings.settings.value
        val response =
            withContext(Dispatchers.IO) {
                try {
                    respond(message, enabled, device)
                } catch (e: SecurityException) {
                    Log.w(TAG, "Personal data denied", e)
                    personalDataError(message, "permission_required")
                } catch (e: IllegalStateException) {
                    Log.w(TAG, "Personal data unavailable", e)
                    personalDataError(message, e.message ?: "unavailable")
                } catch (e: IllegalArgumentException) {
                    Log.w(TAG, "Malformed personal data request", e)
                    personalDataError(message, "invalid_request")
                }
            }
        sendMutex.withLock { router.send(MessageCodec.encode(response), DeliveryPolicy.LIVE_EVENT) }
        return true
    }

    private suspend fun respond(
        message: Message?,
        enabled: PersonalDataSettings,
        device: DeviceInfo,
    ): Message =
        when (message) {
            is Message.ContactListRequest,
            is Message.ContactSave,
            is Message.ContactDelete,
            -> respondToContact(message, enabled.contactsEnabled)
            is Message.SmsThreadsRequest,
            is Message.SmsThreadRequest,
            is Message.SendMms,
            is Message.SendSms,
            is Message.SmsDelete,
            -> respondToSms(message, enabled.messagesEnabled, device)
            is Message.PlaceCall,
            is Message.CallAction,
            -> respondToCall(message, enabled.callsEnabled)
            else -> error("unsupported personal data message")
        }

    private suspend fun respondToContact(
        message: Message,
        enabled: Boolean,
    ): Message {
        check(enabled) { "feature_disabled" }
        return when (message) {
            is Message.ContactListRequest -> Message.ContactList(message.requestId, provider.contacts(message.query))
            is Message.ContactSave -> {
                val contactId = contactWriter.save(message)
                Message.ContactSaveResult(
                    message.requestId,
                    contactId = contactId,
                    accepted = true,
                    contact = provider.contact(contactId),
                )
            }
            is Message.ContactDelete -> {
                contactWriter.delete(message.contactId)
                Message.ContactDeleteResult(message.requestId, message.contactId, accepted = true)
            }
            else -> error("unsupported contact message")
        }
    }

    private suspend fun respondToSms(
        message: Message,
        enabled: Boolean,
        device: DeviceInfo,
    ): Message {
        check(enabled) { "feature_disabled" }
        return when (message) {
            is Message.SmsThreadsRequest -> Message.SmsThreads(message.requestId, provider.smsThreads())
            is Message.SmsThreadRequest ->
                provider.smsThread(message.threadId, message.address).copy(requestId = message.requestId)
            is Message.SendMms -> {
                mms.send(message, device)
                Message.SendSmsResult(message.requestId, accepted = true)
            }
            is Message.SendSms -> {
                provider.sendSms(message.address, message.text)
                Message.SendSmsResult(message.requestId, accepted = true)
            }
            is Message.SmsDelete -> {
                provider.deleteMessage(message.messageId)
                Message.SmsDeleteResult(message.requestId, message.messageId, accepted = true)
            }
            else -> error("unsupported SMS message")
        }
    }

    private fun respondToCall(
        message: Message,
        enabled: Boolean,
    ): Message {
        check(enabled) { "feature_disabled" }
        return when (message) {
            is Message.PlaceCall -> {
                provider.placeCall(message.number)
                Message.CallActionResult(message.requestId, accepted = true)
            }
            is Message.CallAction ->
                Message.CallActionResult(message.requestId, provider.performCallAction(message.action))
            else -> error("unsupported call message")
        }
    }

    private fun isPersonalRequest(message: Message?): Boolean =
        message is Message.ContactListRequest ||
            message is Message.SmsThreadsRequest ||
            message is Message.SmsThreadRequest ||
            message is Message.SendSms ||
            message is Message.SendMms ||
            message is Message.ContactSave ||
            message is Message.ContactDelete ||
            message is Message.SmsDelete ||
            message is Message.PlaceCall ||
            message is Message.CallAction

    private fun personalDataError(
        message: Message?,
        error: String,
    ): Message =
        when (message) {
            is Message.ContactListRequest -> Message.ContactList(message.requestId, error = error)
            is Message.SmsThreadsRequest -> Message.SmsThreads(message.requestId, error = error)
            is Message.SmsThreadRequest ->
                Message.SmsThread(
                    requestId = message.requestId,
                    threadId = message.threadId,
                    address = message.address,
                    displayName = message.address,
                    error = error,
                )
            is Message.SendSms -> Message.SendSmsResult(message.requestId, false, error)
            is Message.SendMms -> Message.SendSmsResult(message.requestId, false, error)
            is Message.ContactSave -> Message.ContactSaveResult(message.requestId, accepted = false, error = error)
            is Message.ContactDelete ->
                Message.ContactDeleteResult(message.requestId, message.contactId, accepted = false, error = error)
            is Message.SmsDelete ->
                Message.SmsDeleteResult(message.requestId, message.messageId, accepted = false, error = error)
            is Message.PlaceCall -> Message.CallActionResult(message.requestId, false, error)
            is Message.CallAction -> Message.CallActionResult(message.requestId, false, error)
            else -> error("unsupported personal data message")
        }
}

internal fun CoroutineScope.syncPersonalOutbound(
    session: OutboundSessionContext,
    context: Context,
) {
    launch {
        PersonalDataEvents.outgoing.collect { message ->
            session.send(message, DeliveryPolicy.LIVE_EVENT)
        }
    }
    launch {
        combine(
            session.router.activeTransport(payloadSize = 0, deliveryPolicy = DeliveryPolicy.LIVE_EVENT),
            PersonalDataEvents.callState,
        ) { transport, state -> state.takeIf { transport != null } }
            .filterNotNull()
            .collect { state ->
                val effective =
                    if (state.state != "idle") {
                        PersonalDataEvents.reconcileWithSystem(context)
                    } else {
                        state
                    }
                session.send(effective, DeliveryPolicy.LIVE_EVENT)
            }
    }
}
