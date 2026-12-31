package com.skeinlink.app

import android.content.ContentUris
import android.content.ContentValues
import android.content.Context
import android.database.ContentObserver
import android.net.Uri
import android.os.Handler
import android.os.Looper
import android.provider.CalendarContract
import android.util.Log
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.FlowPreview
import kotlinx.coroutines.channels.awaitClose
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.callbackFlow
import kotlinx.coroutines.flow.debounce
import kotlinx.coroutines.flow.flatMapLatest
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.flow.merge
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.util.UUID

private const val OUTBOUND_TAG = "CalendarOutbound"

internal object CalendarInitialSyncGate {
    @Volatile private var calendarReady = false

    @Volatile private var reminderReady = false

    fun reset() {
        calendarReady = false
        reminderReady = false
    }

    fun markReady(reminder: Boolean) {
        if (reminder) reminderReady = true else calendarReady = true
    }

    fun isReady(reminder: Boolean): Boolean = if (reminder) reminderReady else calendarReady
}

internal data class PendingMutation(
    val rowId: Long,
    val localKey: String,
    val eventId: String,
    val calendarId: String,
    val reminder: Boolean,
    val deleted: Boolean,
    val title: String,
    val notes: String,
    val location: String,
    val startAt: Long,
    val endAt: Long,
    val allDay: Boolean,
    val timeZoneId: String,
    val updatedAt: Long,
    val fingerprint: String,
)

@Suppress("TooManyFunctions")
internal class CalendarMutationOutbox(
    private val context: Context,
    private val namespace: String? = null,
) {
    private val resolver get() = context.contentResolver
    private val stateStore = CalendarMirrorStateStore(context, namespace)
    private val eventsPrefix = namespace.orEmpty() + CalendarContractMirror.PREFIX_EVENTS
    private val remindersPrefix = namespace.orEmpty() + CalendarContractMirror.PREFIX_REMINDERS

    suspend fun pending(): List<PendingMutation> =
        withContext(Dispatchers.IO) {
            calendarMirrorMutex.withLock {
                val calendars = loadOwnCalendars()
                val rows = mutableListOf<PendingMutation>()
                val currentReminderKeys = mutableSetOf<String>()
                val placeholders = calendars.keys.joinToString(",") { "?" }
                if (calendars.isNotEmpty()) {
                    resolver
                        .query(
                            syncAdapterUri(CalendarContract.Events.CONTENT_URI),
                            PENDING_PROJECTION,
                            "${CalendarContract.Events.CALENDAR_ID} IN ($placeholders)",
                            calendars.keys.map(Long::toString).toTypedArray(),
                            null,
                        )?.use { cursor ->
                            while (cursor.moveToNext()) {
                                val domain = calendars[cursor.getLong(1)] ?: continue
                                val storedKey = cursor.getString(2)
                                val deleted = cursor.getInt(10) == 1
                                if (storedKey != null && !storedKey.startsWith(LOCAL_KEY_PREFIX)) {
                                    if (deleted) {
                                        stateStore.markDeletion(prefixFor(domain.reminder), storedKey)
                                    } else {
                                        currentReminderKeys += storedKey
                                    }
                                }
                                readPending(cursor, calendars)?.let(rows::add)
                            }
                        }
                }
                val physicalDeletions =
                    stateStore.detectMissing(remindersPrefix, currentReminderKeys)
                val alreadyQueued = rows.mapTo(mutableSetOf(), PendingMutation::localKey)
                physicalDeletions
                    .filterNot(alreadyQueued::contains)
                    .mapNotNull(::deletedMutationOf)
                    .forEach(rows::add)
                rows
            }
        }

    @Suppress("ReturnCount")
    private fun readPending(
        cursor: android.database.Cursor,
        calendars: Map<Long, Domain>,
    ): PendingMutation? {
        val domain = calendars[cursor.getLong(1)] ?: return null
        val deleted = cursor.getInt(10) == 1
        val current =
            fingerprintOf(
                title = cursor.getString(3).orEmpty(),
                notes = cursor.getString(4).orEmpty(),
                location = cursor.getString(5).orEmpty(),
                startAt = cursor.getLong(6),
                endAt = cursor.getLong(7),
                allDay = cursor.getInt(8) == 1,
                timeZoneId = cursor.getString(9).orEmpty(),
            )
        val storedKey = cursor.getString(2)
        val storedFingerprint = cursor.getString(11).orEmpty()
        val confirmedMirrorRow =
            storedKey != null &&
                !storedKey.startsWith(LOCAL_KEY_PREFIX) &&
                current == storedFingerprint
        if (!deleted && confirmedMirrorRow) return null

        if (!deleted && isUnstampedMirrorRow(storedKey, storedFingerprint)) {
            writeFingerprint(cursor.getLong(0), current)
            return null
        }

        val rowId = cursor.getLong(0)
        val localKey = storedKey ?: assignLocalKey(rowId)
        return PendingMutation(
            rowId = rowId,
            localKey = localKey,
            eventId = domain.sourceIdOf(localKey),
            calendarId = domain.calendarSourceId,
            reminder = domain.reminder,
            deleted = deleted,
            title = cursor.getString(3).orEmpty(),
            notes = cursor.getString(4).orEmpty(),
            location = cursor.getString(5).orEmpty(),
            startAt = cursor.getLong(6),
            endAt = cursor.getLong(7),
            allDay = cursor.getInt(8) == 1,
            timeZoneId = cursor.getString(9).orEmpty(),
            updatedAt = System.currentTimeMillis(),
            fingerprint = current,
        )
    }

    suspend fun confirm(
        mutation: PendingMutation,
        assignedEventId: String,
    ) = withContext(Dispatchers.IO) {
        calendarMirrorMutex.withLock {
            if (mutation.deleted) {
                if (mutation.rowId >= 0) {
                    val deletedUri =
                        ContentUris.withAppendedId(syncAdapterUri(CalendarContract.Events.CONTENT_URI), mutation.rowId)
                    resolver.delete(deletedUri, null, null)
                }
                stateStore.confirmDeletion(prefixFor(mutation.reminder), mutation.localKey)
                return@withContext
            }
            val uri = ContentUris.withAppendedId(syncAdapterUri(CalendarContract.Events.CONTENT_URI), mutation.rowId)
            val values =
                ContentValues().apply {
                    put(CalendarContract.Events.DIRTY, 0)
                    put(CalendarContract.Events.SYNC_DATA3, mutation.fingerprint)
                    if (assignedEventId.isNotBlank()) {
                        val prefix = prefixFor(mutation.reminder)
                        put(
                            CalendarContract.Events.SYNC_DATA1,
                            "$prefix${mutation.calendarId}\u001F$assignedEventId",
                        )
                    }
                }
            resolver.update(uri, values, null, null)
        }
    }

    private fun isUnstampedMirrorRow(
        storedKey: String?,
        storedFingerprint: String,
    ): Boolean {
        val key = storedKey ?: return false
        return storedFingerprint.isEmpty() && !key.startsWith(LOCAL_KEY_PREFIX)
    }

    private fun writeFingerprint(
        rowId: Long,
        fingerprint: String,
    ) {
        resolver.update(
            ContentUris.withAppendedId(syncAdapterUri(CalendarContract.Events.CONTENT_URI), rowId),
            ContentValues().apply { put(CalendarContract.Events.SYNC_DATA3, fingerprint) },
            null,
            null,
        )
    }

    private fun assignLocalKey(rowId: Long): String {
        val key = "$LOCAL_KEY_PREFIX${UUID.randomUUID()}"
        resolver.update(
            ContentUris.withAppendedId(syncAdapterUri(CalendarContract.Events.CONTENT_URI), rowId),
            ContentValues().apply { put(CalendarContract.Events.SYNC_DATA1, key) },
            null,
            null,
        )
        return key
    }

    private fun loadOwnCalendars(): Map<Long, Domain> {
        val result = mutableMapOf<Long, Domain>()
        resolver
            .query(
                CalendarContract.Calendars.CONTENT_URI,
                arrayOf(CalendarContract.Calendars._ID, CalendarContract.Calendars.CAL_SYNC1),
                "${CalendarContract.Calendars.ACCOUNT_NAME}=? AND ${CalendarContract.Calendars.ACCOUNT_TYPE}=?",
                arrayOf(CalendarContractMirror.ACCOUNT_NAME, CalendarContract.ACCOUNT_TYPE_LOCAL),
                null,
            )?.use { cursor ->
                while (cursor.moveToNext()) {
                    domainOf(cursor.getString(1))?.takeIf { it.reminder }?.let { result[cursor.getLong(0)] = it }
                }
            }
        return result
    }

    private fun domainOf(stored: String?): Domain? {
        val key = stored ?: return null
        val reminder = key.startsWith(remindersPrefix)
        val prefix = prefixFor(reminder)
        return if (key.startsWith(prefix)) Domain(key.removePrefix(prefix), reminder) else null
    }

    private fun fingerprintOf(
        title: String,
        notes: String,
        location: String,
        startAt: Long,
        endAt: Long,
        allDay: Boolean,
        timeZoneId: String,
    ) = listOf(title, notes, location, startAt, endAt, allDay, timeZoneId).joinToString("\u001E")

    private fun prefixFor(reminder: Boolean) = if (reminder) remindersPrefix else eventsPrefix

    private fun deletedMutationOf(eventKey: String): PendingMutation? {
        val reminder = eventKey.startsWith(remindersPrefix)
        val prefix = prefixFor(reminder)
        val identity = eventKey.takeIf { it.startsWith(prefix) }?.removePrefix(prefix).orEmpty()
        val separator = identity.indexOf('\u001F')
        return if (separator > 0 && separator != identity.lastIndex) {
            PendingMutation(
                rowId = -1,
                localKey = eventKey,
                eventId = identity.substring(separator + 1),
                calendarId = identity.substring(0, separator),
                reminder = reminder,
                deleted = true,
                title = "",
                notes = "",
                location = "",
                startAt = 0,
                endAt = 0,
                allDay = false,
                timeZoneId = "",
                updatedAt = System.currentTimeMillis(),
                fingerprint = "",
            )
        } else {
            null
        }
    }

    private fun syncAdapterUri(uri: Uri): Uri =
        uri
            .buildUpon()
            .appendQueryParameter(CalendarContract.CALLER_IS_SYNCADAPTER, "true")
            .appendQueryParameter(CalendarContract.Calendars.ACCOUNT_NAME, CalendarContractMirror.ACCOUNT_NAME)
            .appendQueryParameter(CalendarContract.Calendars.ACCOUNT_TYPE, CalendarContract.ACCOUNT_TYPE_LOCAL)
            .build()

    private data class Domain(
        val calendarSourceId: String,
        val reminder: Boolean,
    ) {
        fun sourceIdOf(key: String): String =
            if (key.startsWith(LOCAL_KEY_PREFIX)) "" else key.substringAfter('\u001F', "")
    }

    companion object {
        const val LOCAL_KEY_PREFIX = "local:"

        private val PENDING_PROJECTION =
            arrayOf(
                CalendarContract.Events._ID,
                CalendarContract.Events.CALENDAR_ID,
                CalendarContract.Events.SYNC_DATA1,
                CalendarContract.Events.TITLE,
                CalendarContract.Events.DESCRIPTION,
                CalendarContract.Events.EVENT_LOCATION,
                CalendarContract.Events.DTSTART,
                CalendarContract.Events.DTEND,
                CalendarContract.Events.ALL_DAY,
                CalendarContract.Events.EVENT_TIMEZONE,
                CalendarContract.Events.DELETED,
                CalendarContract.Events.SYNC_DATA3,
            )
    }
}

@OptIn(ExperimentalCoroutinesApi::class, FlowPreview::class)
internal class CalendarChangeWatcher(
    private val context: Context,
    private val settings: CalendarSyncSettingsStore,
) {
    private val retries = MutableSharedFlow<Unit>(extraBufferCapacity = 1)

    val changes: Flow<Unit>
        get() = merge(observerChanges().debounce(PROVIDER_SETTLE_DELAY_MS), periodicTicks(), retries)

    fun retryPending() {
        retries.tryEmit(Unit)
    }

    private fun observerChanges(): Flow<Unit> =
        callbackFlow {
            val observer =
                object : ContentObserver(Handler(Looper.getMainLooper())) {
                    override fun onChange(selfChange: Boolean) {
                        trySend(Unit)
                    }
                }
            try {
                context.contentResolver.registerContentObserver(CalendarContract.CONTENT_URI, true, observer)
            } catch (error: SecurityException) {
                Log.w(OUTBOUND_TAG, "Calendar observer unavailable until READ_CALENDAR is granted", error)
                close()
                return@callbackFlow
            }
            awaitClose { context.contentResolver.unregisterContentObserver(observer) }
        }

    private fun periodicTicks(): Flow<Unit> =
        settings.intervalMinutes.flatMapLatest { minutes ->
            flow {
                while (true) {
                    emit(Unit)
                    val interval =
                        java.util.concurrent.TimeUnit.MINUTES
                            .toMillis(minutes.toLong())
                    delay(interval)
                }
            }
        }

    private companion object {
        const val PROVIDER_SETTLE_DELAY_MS = 650L
    }
}
