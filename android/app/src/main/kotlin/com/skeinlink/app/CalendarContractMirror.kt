package com.skeinlink.app

import android.Manifest
import android.content.ContentProviderOperation
import android.content.ContentUris
import android.content.ContentValues
import android.content.Context
import android.content.pm.PackageManager
import android.net.Uri
import android.provider.CalendarContract
import android.util.Log
import androidx.core.content.ContextCompat
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.util.TimeZone
import kotlin.math.max

internal data class MirrorCalendar(
    val sourceId: String,
    val title: String,
)

internal data class MirrorEvent(
    val sourceId: String,
    val calendarSourceId: String,
    val title: String,
    val notes: String,
    val location: String,
    val startAt: Long,
    val endAt: Long,
    val allDay: Boolean,
    val timeZoneId: String,
    val updatedAt: Long,
) {
    val fingerprint: String
        get() {
            val zone = if (allDay) "UTC" else timeZoneId.ifBlank { TimeZone.getDefault().id }
            return listOf(title, notes, location, startAt, max(endAt, startAt + 1), allDay, zone).joinToString("\u001E")
        }

    val identity: CalendarEventIdentity
        get() = CalendarEventIdentity(title, startAt, endAt, allDay)
}

internal data class CalendarEventIdentity(
    val title: String,
    val startAt: Long,
    val endAt: Long,
    val allDay: Boolean,
)

internal val calendarMirrorMutex = Mutex()

@Suppress("TooManyFunctions")
internal class CalendarContractMirror(
    private val context: Context,
    keyPrefix: String,
    private val tag: String,
    namespace: String? = null,
) {
    private val resolver get() = context.contentResolver
    private val keyPrefix = namespace.orEmpty() + keyPrefix
    private val stateStore = CalendarMirrorStateStore(context, namespace)

    fun hasPermissions(): Boolean =
        granted(Manifest.permission.READ_CALENDAR) && granted(Manifest.permission.WRITE_CALENDAR)

    private fun granted(permission: String) =
        ContextCompat.checkSelfPermission(context, permission) == PackageManager.PERMISSION_GRANTED

    suspend fun reconcile(
        sourceCalendars: List<MirrorCalendar>,
        sourceEvents: List<MirrorEvent>,
    ) = withContext(Dispatchers.IO) {
        calendarMirrorMutex.withLock {
            check(hasPermissions()) { "Calendar permissions were revoked" }
            val calendarIds = reconcileCalendars(sourceCalendars)
            val deduped = deduplicateEvents(sourceEvents)
            val plan = planEventChanges(calendarIds, deduped)
            plan.operations.chunked(OPERATION_BATCH_SIZE).forEach {
                resolver.applyBatch(CalendarContract.AUTHORITY, ArrayList(it))
            }
            if (plan.operations.isNotEmpty()) stampProviderFingerprints(calendarIds.values, plan.protectedRows)
            stateStore.recordSnapshot(keyPrefix, plan.wantedKeys)
            hideLegacyCalendars()
            logReconcile(sourceCalendars.size, sourceEvents.size, deduped.size, plan.staleDuplicates)
        }
    }

    private fun hideLegacyCalendars() {
        val kind = if (keyPrefix.endsWith(PREFIX_EVENTS)) PREFIX_EVENTS else PREFIX_REMINDERS
        resolver.update(
            syncAdapterUri(CalendarContract.Calendars.CONTENT_URI),
            ContentValues().apply { put(CalendarContract.Calendars.VISIBLE, 0) },
            "account_name=? AND account_type=? AND visible=1 AND " +
                "(cal_sync1 LIKE ? OR cal_sync1 LIKE ?) AND cal_sync1 NOT LIKE ?",
            arrayOf(ACCOUNT_NAME, CalendarContract.ACCOUNT_TYPE_LOCAL, "$kind%", "pair:%:$kind%", "$keyPrefix%"),
        )
    }

    private fun reconcileCalendars(sourceCalendars: List<MirrorCalendar>): MutableMap<String, Long> {
        purgeLegacyCalendars()
        val calendarIds = loadCalendars().toMutableMap()
        sourceCalendars.forEach { source ->
            calendarIds[source.sourceId]?.let { updateCalendar(it, source) }
                ?: insertCalendar(source)?.let { calendarIds[source.sourceId] = it }
        }
        val wantedIds = sourceCalendars.mapTo(mutableSetOf(), MirrorCalendar::sourceId)
        calendarIds.filterKeys { it !in wantedIds }.values.forEach(::deleteCalendar)
        calendarIds.keys.retainAll(wantedIds)
        return calendarIds
    }

    private fun deduplicateEvents(sourceEvents: List<MirrorEvent>): List<MirrorEvent> {
        val collapsed = collapseMirrorDuplicates(sourceEvents)
        return if (keyPrefix.endsWith(PREFIX_EVENTS)) {
            collapseAgainstForeignEvents(collapsed, loadForeignEventIdentities())
        } else {
            collapsed
        }
    }

    private fun planEventChanges(
        calendarIds: Map<String, Long>,
        deduped: List<MirrorEvent>,
    ): EventReconcilePlan {
        val staleDuplicates = mutableListOf<Long>()
        val existingEvents = loadEvents(calendarIds.values, staleDuplicates)
        val currentMirrorKeys =
            existingEvents.keys.filterTo(mutableSetOf()) { !it.startsWith(CalendarMutationOutbox.LOCAL_KEY_PREFIX) }
        val pendingDeletions = stateStore.detectMissing(keyPrefix, currentMirrorKeys)
        val protectedRows =
            existingEvents.values
                .filterTo(mutableSetOf()) { it.locallyChanged }
                .mapTo(mutableSetOf(), ExistingRow::rowId)
        val wantedKeys = mutableSetOf<String>()
        val operations = mutableListOf<ContentProviderOperation>()
        deduped.forEach { event ->
            val calendarRowId = calendarIds[event.calendarSourceId] ?: return@forEach
            val key = eventKey(event.calendarSourceId, event.sourceId)
            wantedKeys += key
            if (key in pendingDeletions) return@forEach
            val existing = existingEvents[key]
            if (existing?.locallyChanged == true) return@forEach
            if (existing?.writtenFingerprint == event.fingerprint) return@forEach
            val values = eventValues(calendarRowId, key, event)
            operations +=
                if (existing == null) {
                    ContentProviderOperation
                        .newInsert(syncAdapterUri(CalendarContract.Events.CONTENT_URI))
                        .withValues(values)
                        .build()
                } else {
                    ContentProviderOperation
                        .newUpdate(
                            ContentUris.withAppendedId(
                                syncAdapterUri(CalendarContract.Events.CONTENT_URI),
                                existing.rowId,
                            ),
                        ).withValues(values)
                        .build()
                }
        }
        val obsolete =
            existingEvents
                .filter { (key, row) ->
                    key !in wantedKeys &&
                        !key.startsWith(CalendarMutationOutbox.LOCAL_KEY_PREFIX) &&
                        !row.locallyChanged
                }.values
                .map(ExistingRow::rowId) + staleDuplicates
        obsolete.forEach { rowId ->
            operations +=
                ContentProviderOperation
                    .newDelete(
                        ContentUris.withAppendedId(syncAdapterUri(CalendarContract.Events.CONTENT_URI), rowId),
                    ).build()
        }
        return EventReconcilePlan(operations, wantedKeys, protectedRows, staleDuplicates.size)
    }

    private fun logReconcile(
        calendarCount: Int,
        sourceEventCount: Int,
        appliedEventCount: Int,
        staleDuplicates: Int,
    ) {
        val collapsed = sourceEventCount - appliedEventCount
        Log.i(
            tag,
            "Applied $calendarCount calendars and $appliedEventCount entries" +
                (if (collapsed > 0) " ($collapsed collapsed as duplicates)" else "") +
                (if (staleDuplicates > 0) " ($staleDuplicates stale copies removed)" else ""),
        )
    }

    private fun loadCalendars(): Map<String, Long> {
        val result = mutableMapOf<String, Long>()
        resolver
            .query(
                CalendarContract.Calendars.CONTENT_URI,
                arrayOf(CalendarContract.Calendars._ID, CalendarContract.Calendars.CAL_SYNC1),
                "${CalendarContract.Calendars.ACCOUNT_NAME}=? AND ${CalendarContract.Calendars.ACCOUNT_TYPE}=?",
                arrayOf(ACCOUNT_NAME, CalendarContract.ACCOUNT_TYPE_LOCAL),
                null,
            )?.use { cursor ->
                while (cursor.moveToNext()) {
                    val stored = cursor.getString(1)
                    if (stored != null && stored.startsWith(keyPrefix)) {
                        result[stored.removePrefix(keyPrefix)] = cursor.getLong(0)
                    }
                }
            }
        return result
    }

    private fun loadForeignEventIdentities(): Set<CalendarEventIdentity> {
        val foreignCalendarIds = mutableListOf<Long>()
        resolver
            .query(
                CalendarContract.Calendars.CONTENT_URI,
                arrayOf(CalendarContract.Calendars._ID),
                "NOT (${CalendarContract.Calendars.ACCOUNT_NAME}=? AND " +
                    "${CalendarContract.Calendars.ACCOUNT_TYPE}=?)",
                arrayOf(ACCOUNT_NAME, CalendarContract.ACCOUNT_TYPE_LOCAL),
                null,
            )?.use { cursor ->
                while (cursor.moveToNext()) foreignCalendarIds += cursor.getLong(0)
            }
        if (foreignCalendarIds.isEmpty()) return emptySet()

        val placeholders = foreignCalendarIds.joinToString(",") { "?" }
        val result = mutableSetOf<CalendarEventIdentity>()
        resolver
            .query(
                calendarInstancesUri(),
                arrayOf(
                    CalendarContract.Events.TITLE,
                    CalendarContract.Instances.BEGIN,
                    CalendarContract.Instances.END,
                    CalendarContract.Events.ALL_DAY,
                ),
                "${CalendarContract.Events.CALENDAR_ID} IN ($placeholders) AND " +
                    "${CalendarContract.Events.DELETED}=0 AND ${CalendarContract.Calendars.VISIBLE}=1 AND " +
                    "(eventStatus IS NULL OR eventStatus!=${CalendarContract.Events.STATUS_CANCELED})",
                foreignCalendarIds.map(Long::toString).toTypedArray(),
                null,
            )?.use { cursor ->
                while (cursor.moveToNext()) {
                    result +=
                        CalendarEventIdentity(
                            title = cursor.getString(0).orEmpty(),
                            startAt = cursor.getLong(1),
                            endAt = cursor.getLong(2),
                            allDay = cursor.getInt(3) == 1,
                        )
                }
            }
        return result
    }

    private fun purgeLegacyCalendars() {
        val stale = mutableListOf<Long>()
        resolver
            .query(
                CalendarContract.Calendars.CONTENT_URI,
                arrayOf(CalendarContract.Calendars._ID, CalendarContract.Calendars.CAL_SYNC1),
                "${CalendarContract.Calendars.ACCOUNT_NAME}=? AND ${CalendarContract.Calendars.ACCOUNT_TYPE}=?",
                arrayOf(ACCOUNT_NAME, CalendarContract.ACCOUNT_TYPE_LOCAL),
                null,
            )?.use { cursor ->
                while (cursor.moveToNext()) {
                    val stored = cursor.getString(1)
                    if (stored == null || KNOWN_PREFIXES.none(stored::startsWith)) stale += cursor.getLong(0)
                }
            }
        if (stale.isEmpty()) return
        stale.forEach(::deleteCalendar)
        Log.i(tag, "Removed ${stale.size} calendars left over from the pre-domain key scheme")
    }

    private fun insertCalendar(source: MirrorCalendar): Long? {
        val target = syncAdapterUri(CalendarContract.Calendars.CONTENT_URI)
        return resolver.insert(target, calendarValues(source))?.let(ContentUris::parseId)
    }

    private fun updateCalendar(
        rowId: Long,
        source: MirrorCalendar,
    ) {
        resolver.update(
            ContentUris.withAppendedId(syncAdapterUri(CalendarContract.Calendars.CONTENT_URI), rowId),
            calendarValues(source),
            null,
            null,
        )
    }

    private fun deleteCalendar(rowId: Long) {
        resolver.delete(
            ContentUris.withAppendedId(syncAdapterUri(CalendarContract.Calendars.CONTENT_URI), rowId),
            null,
            null,
        )
    }

    private fun calendarValues(source: MirrorCalendar) =
        ContentValues().apply {
            put(CalendarContract.Calendars.ACCOUNT_NAME, ACCOUNT_NAME)
            put(CalendarContract.Calendars.ACCOUNT_TYPE, CalendarContract.ACCOUNT_TYPE_LOCAL)
            put(CalendarContract.Calendars.NAME, "$keyPrefix${source.sourceId}")
            put(CalendarContract.Calendars.CALENDAR_DISPLAY_NAME, source.title.ifBlank { ACCOUNT_NAME })
            put(CalendarContract.Calendars.OWNER_ACCOUNT, ACCOUNT_NAME)
            put(CalendarContract.Calendars.CALENDAR_ACCESS_LEVEL, CalendarContract.Calendars.CAL_ACCESS_OWNER)
            put(CalendarContract.Calendars.VISIBLE, 1)
            put(CalendarContract.Calendars.SYNC_EVENTS, 1)
            put(CalendarContract.Calendars.CALENDAR_COLOR, DEFAULT_CALENDAR_COLOR)
            put(CalendarContract.Calendars.CAL_SYNC1, "$keyPrefix${source.sourceId}")
        }

    private fun loadEvents(
        calendarIds: Collection<Long>,
        duplicates: MutableList<Long>,
    ): Map<String, ExistingRow> {
        if (calendarIds.isEmpty()) return emptyMap()
        val placeholders = calendarIds.joinToString(",") { "?" }
        val result = mutableMapOf<String, ExistingRow>()
        resolver
            .query(
                CalendarContract.Events.CONTENT_URI,
                arrayOf(
                    CalendarContract.Events._ID,
                    CalendarContract.Events.SYNC_DATA1,
                    CalendarContract.Events.SYNC_DATA3,
                    CalendarContract.Events.TITLE,
                    CalendarContract.Events.DESCRIPTION,
                    CalendarContract.Events.EVENT_LOCATION,
                    CalendarContract.Events.DTSTART,
                    CalendarContract.Events.DTEND,
                    CalendarContract.Events.ALL_DAY,
                    CalendarContract.Events.EVENT_TIMEZONE,
                ),
                "${CalendarContract.Events.CALENDAR_ID} IN ($placeholders) AND ${CalendarContract.Events.DELETED}=0",
                calendarIds.map(Long::toString).toTypedArray(),
                null,
            )?.use { cursor ->
                while (cursor.moveToNext()) {
                    val key = cursor.getString(1) ?: continue
                    val actualFingerprint =
                        listOf(
                            cursor.getString(3).orEmpty(),
                            cursor.getString(4).orEmpty(),
                            cursor.getString(5).orEmpty(),
                            cursor.getLong(6),
                            cursor.getLong(7),
                            cursor.getInt(8) == 1,
                            cursor.getString(9).orEmpty(),
                        ).joinToString("\u001E")
                    val writtenFingerprint = cursor.getString(2).orEmpty()
                    val row =
                        ExistingRow(
                            rowId = cursor.getLong(0),
                            writtenFingerprint = writtenFingerprint,
                            locallyChanged = isLocallyChangedCalendarRow(key, writtenFingerprint, actualFingerprint),
                        )
                    val previous = result.put(key, row)
                    if (previous != null) duplicates += previous.rowId
                }
            }
        return result
    }

    private fun stampProviderFingerprints(
        calendarIds: Collection<Long>,
        protectedRowIds: Set<Long>,
    ) {
        if (calendarIds.isEmpty()) return
        val placeholders = calendarIds.joinToString(",") { "?" }
        val operations = mutableListOf<ContentProviderOperation>()
        resolver
            .query(
                CalendarContract.Events.CONTENT_URI,
                arrayOf(
                    CalendarContract.Events._ID,
                    CalendarContract.Events.TITLE,
                    CalendarContract.Events.DESCRIPTION,
                    CalendarContract.Events.EVENT_LOCATION,
                    CalendarContract.Events.DTSTART,
                    CalendarContract.Events.DTEND,
                    CalendarContract.Events.ALL_DAY,
                    CalendarContract.Events.EVENT_TIMEZONE,
                    CalendarContract.Events.SYNC_DATA3,
                ),
                "${CalendarContract.Events.CALENDAR_ID} IN ($placeholders) AND ${CalendarContract.Events.DELETED}=0",
                calendarIds.map(Long::toString).toTypedArray(),
                null,
            )?.use { cursor ->
                while (cursor.moveToNext()) {
                    fingerprintUpdate(cursor, protectedRowIds)?.let(operations::add)
                }
            }
        operations.chunked(OPERATION_BATCH_SIZE).forEach {
            resolver.applyBatch(CalendarContract.AUTHORITY, ArrayList(it))
        }
        if (operations.isNotEmpty()) Log.i(tag, "Stamped ${operations.size} provider-normalized entries")
    }

    private fun fingerprintUpdate(
        cursor: android.database.Cursor,
        protectedRowIds: Set<Long>,
    ): ContentProviderOperation? {
        val rowId = cursor.getLong(0)
        val actual = providerFingerprint(cursor)
        val unchanged = rowId in protectedRowIds || actual == cursor.getString(8).orEmpty()
        if (unchanged) return null
        val eventUri =
            ContentUris.withAppendedId(
                syncAdapterUri(CalendarContract.Events.CONTENT_URI),
                rowId,
            )
        return ContentProviderOperation
            .newUpdate(eventUri)
            .withValue(CalendarContract.Events.SYNC_DATA3, actual)
            .build()
    }

    private fun providerFingerprint(cursor: android.database.Cursor): String =
        listOf(
            cursor.getString(1).orEmpty(),
            cursor.getString(2).orEmpty(),
            cursor.getString(3).orEmpty(),
            cursor.getLong(4),
            cursor.getLong(5),
            cursor.getInt(6) == 1,
            cursor.getString(7).orEmpty(),
        ).joinToString("\u001E")

    internal data class ExistingRow(
        val rowId: Long,
        val writtenFingerprint: String,
        val locallyChanged: Boolean,
    )

    private data class EventReconcilePlan(
        val operations: List<ContentProviderOperation>,
        val wantedKeys: Set<String>,
        val protectedRows: Set<Long>,
        val staleDuplicates: Int,
    )

    private fun eventValues(
        calendarRowId: Long,
        key: String,
        event: MirrorEvent,
    ) = ContentValues().apply {
        put(CalendarContract.Events.CALENDAR_ID, calendarRowId)
        put(CalendarContract.Events.TITLE, event.title)
        put(CalendarContract.Events.DESCRIPTION, event.notes)
        put(CalendarContract.Events.EVENT_LOCATION, event.location)
        put(CalendarContract.Events.DTSTART, event.startAt)
        put(CalendarContract.Events.DTEND, max(event.endAt, event.startAt + 1))
        put(CalendarContract.Events.ALL_DAY, if (event.allDay) 1 else 0)
        put(
            CalendarContract.Events.EVENT_TIMEZONE,
            if (event.allDay) "UTC" else event.timeZoneId.ifBlank { TimeZone.getDefault().id },
        )
        put(CalendarContract.Events.STATUS, CalendarContract.Events.STATUS_CONFIRMED)
        put(CalendarContract.Events.AVAILABILITY, CalendarContract.Events.AVAILABILITY_BUSY)
        put(CalendarContract.Events.SYNC_DATA1, key)
        put(CalendarContract.Events.SYNC_DATA2, event.updatedAt.toString())
        put(CalendarContract.Events.SYNC_DATA3, event.fingerprint)
    }

    private fun syncAdapterUri(uri: Uri): Uri =
        uri
            .buildUpon()
            .appendQueryParameter(CalendarContract.CALLER_IS_SYNCADAPTER, "true")
            .appendQueryParameter(CalendarContract.Calendars.ACCOUNT_NAME, ACCOUNT_NAME)
            .appendQueryParameter(CalendarContract.Calendars.ACCOUNT_TYPE, CalendarContract.ACCOUNT_TYPE_LOCAL)
            .build()

    private fun eventKey(
        calendarSourceId: String,
        sourceId: String,
    ) = "$keyPrefix$calendarSourceId$sourceId"

    companion object {
        const val ACCOUNT_NAME = "Skein Link"

        const val PREFIX_EVENTS = "evt:"

        const val PREFIX_REMINDERS = "rem:"

        private val KNOWN_PREFIXES = listOf(PREFIX_EVENTS, PREFIX_REMINDERS, "pair:")

        private const val DEFAULT_CALENDAR_COLOR = -0x5eead5
        private const val OPERATION_BATCH_SIZE = 200
    }
}

internal fun isLocallyChangedCalendarRow(
    eventKey: String,
    writtenFingerprint: String,
    actualFingerprint: String,
): Boolean = eventKey.startsWith(CalendarMutationOutbox.LOCAL_KEY_PREFIX) || writtenFingerprint != actualFingerprint

internal fun collapseMirrorDuplicates(events: List<MirrorEvent>): List<MirrorEvent> {
    val seen = mutableSetOf<CalendarEventIdentity>()
    return events
        .sortedWith(compareBy(MirrorEvent::calendarSourceId, MirrorEvent::sourceId))
        .filter { seen.add(it.identity) }
}

internal fun collapseAgainstForeignEvents(
    events: List<MirrorEvent>,
    foreignEvents: Set<CalendarEventIdentity>,
): List<MirrorEvent> = events.filterNot { it.identity in foreignEvents }
