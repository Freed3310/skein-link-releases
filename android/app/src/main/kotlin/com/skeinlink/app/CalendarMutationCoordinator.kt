package com.skeinlink.app

import android.content.Context
import android.util.Log
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import com.skeinlink.core.transport.DeliveryPolicy
import com.skeinlink.core.transport.Transport
import com.skeinlink.core.transport.TransportRouter
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit

internal class CalendarMutationCoordinator(
    context: Context,
    private val scope: CoroutineScope,
    private val calendarSettings: CalendarSyncSettingsStore,
    private val reminderSettings: ReminderSyncSettingsStore,
    namespace: String? = null,
) {
    private val reader = PhoneCalendarReader(context, namespace)
    private var lastSnapshot: PhoneCalendarSnapshot? = null
    private var lastSentAt = 0L
    private val outbox = CalendarMutationOutbox(context, namespace)
    private val changes = CalendarChangeWatcher(context, calendarSettings)
    private val inFlight = ConcurrentHashMap<String, PendingMutation>()
    private val inFlightKeys = ConcurrentHashMap.newKeySet<String>()

    val retryPending: () -> Unit = changes::retryPending

    suspend fun sync(
        router: TransportRouter,
        sendMutex: Mutex,
    ) {
        combine(
            router.activeTransport(payloadSize = 0, deliveryPolicy = DeliveryPolicy.LIVE_EVENT),
            changes.changes,
        ) { transport, _ -> transport }
            .collect { transport -> syncPending(transport, router, sendMutex) }
    }

    suspend fun handle(message: Message?): Boolean {
        if (message !is Message.CalendarMutationResult) return false
        applyResult(message)
        return true
    }

    private suspend fun syncPending(
        transport: Transport?,
        router: TransportRouter,
        sendMutex: Mutex,
    ) {
        if (transport == null) {
            lastSnapshot = null
            inFlight.clear()
            inFlightKeys.clear()
        } else if (calendarSettings.enabled.value || reminderSettings.enabled.value) {
            if (calendarSettings.enabled.value && CalendarInitialSyncGate.isReady(false)) {
                sendPhoneSnapshot(router, sendMutex)
            }
            if (reminderSettings.enabled.value && CalendarInitialSyncGate.isReady(true)) {
                readPending()
                    .filter { it.reminder && inFlightKeys.add(it.localKey) }
                    .forEach { sendMutation(it, router, sendMutex) }
            }
        }
    }

    private suspend fun sendPhoneSnapshot(
        router: TransportRouter,
        sendMutex: Mutex,
    ) {
        runCatching {
            val snapshot = reader.read()
            val now = android.os.SystemClock.elapsedRealtime()
            val interval = TimeUnit.MINUTES.toMillis(calendarSettings.intervalMinutes.value.toLong())
            if (snapshot == lastSnapshot && now - lastSentAt < interval) return
            for (page in snapshot.pages()) {
                if (!calendarSettings.enabled.value) return
                check(sendMutex.withLock { router.send(MessageCodec.encode(page), DeliveryPolicy.LIVE_EVENT) })
            }
            lastSnapshot = snapshot
            lastSentAt = now
            Log.i(TAG, "Sent ${snapshot.calendars.size} phone calendars, ${snapshot.events.size} occurrences")
        }.onFailure { error ->
            if (error is CancellationException) throw error
            Log.w(TAG, "Could not sync phone calendars", error)
        }
    }

    private suspend fun readPending(): List<PendingMutation> =
        runCatching { outbox.pending() }.getOrElse {
            Log.w(TAG, "Could not read local calendar edits", it)
            emptyList()
        }

    private suspend fun sendMutation(
        mutation: PendingMutation,
        router: TransportRouter,
        sendMutex: Mutex,
    ) {
        val requestId = UUID.randomUUID().toString()
        inFlight[requestId] = mutation
        if (mutation.eventId.isEmpty() || mutation.deleted) {
            Log.i(TAG, "Sending calendar mutation key=${mutation.localKey} deleted=${mutation.deleted}")
        }
        var sent = false
        try {
            val frame = MessageCodec.encode(mutation.toMessage(requestId))
            sendMutex.withLock { router.send(frame, DeliveryPolicy.LIVE_EVENT) }
            sent = true
            scheduleRetry(requestId, mutation)
        } finally {
            if (!sent) clearInFlight(requestId, mutation.localKey)
        }
    }

    private fun scheduleRetry(
        requestId: String,
        mutation: PendingMutation,
    ) {
        scope.launch {
            delay(MUTATION_ACK_TIMEOUT_MS)
            if (inFlight.remove(requestId) != null) {
                inFlightKeys.remove(mutation.localKey)
                changes.retryPending()
            }
        }
    }

    private suspend fun applyResult(message: Message.CalendarMutationResult) {
        val mutation = inFlight.remove(message.requestId) ?: return
        if (!message.accepted) {
            inFlightKeys.remove(mutation.localKey)
            Log.w(TAG, "Mac rejected a calendar edit: ${message.error}")
            return
        }
        val confirmed =
            runCatching { outbox.confirm(mutation, message.eventId) }
                .onFailure { Log.e(TAG, "Could not clear the synced calendar edit", it) }
                .isSuccess
        inFlightKeys.remove(mutation.localKey)
        if (confirmed && (mutation.eventId.isEmpty() || mutation.deleted)) {
            Log.i(TAG, "Calendar mutation confirmed key=${mutation.localKey} eventId=${message.eventId}")
        } else {
            changes.retryPending()
        }
    }

    private fun clearInFlight(
        requestId: String,
        localKey: String,
    ) {
        inFlight.remove(requestId)
        inFlightKeys.remove(localKey)
    }

    private fun PendingMutation.toMessage(requestId: String) =
        Message.CalendarMutation(
            requestId = requestId,
            localKey = localKey,
            eventId = eventId,
            calendarId = calendarId,
            reminder = reminder,
            deleted = deleted,
            title = title,
            notes = notes,
            location = location,
            startAt = startAt,
            endAt = endAt,
            allDay = allDay,
            timeZoneId = timeZoneId,
            updatedAt = updatedAt,
        )

    private companion object {
        const val TAG = "CalendarMutations"
        const val MUTATION_ACK_TIMEOUT_MS = 15_000L
    }
}
