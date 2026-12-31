package com.skeinlink.app

import android.content.ContentUris
import android.content.Context
import android.provider.CalendarContract
import android.provider.CalendarContract.Calendars
import android.provider.CalendarContract.Events
import android.provider.CalendarContract.Instances
import com.skeinlink.core.protocol.Message
import com.skeinlink.features.pairing.LocalDeviceIdentity
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.util.Calendar
import java.util.UUID

internal data class PhoneCalendarSnapshot(
    val calendars: List<Message.CalendarInfo>,
    val events: List<Message.CalendarEventInfo>,
) {
    fun pages(): List<Message.CalendarSnapshotPage> {
        val chunks = events.chunked(20).ifEmpty { listOf(emptyList()) }
        val id = "phone:${UUID.randomUUID()}"
        val now = System.currentTimeMillis()
        return chunks.mapIndexed { index, rows ->
            Message.CalendarSnapshotPage(
                syncId = id,
                pageIndex = index,
                pageCount = chunks.size,
                generatedAt = now,
                calendars = if (index == 0) calendars else emptyList(),
                events = rows,
            )
        }
    }
}

internal class PhoneCalendarReader(
    private val context: Context,
    namespace: String?,
) {
    private val resolver = context.contentResolver
    private val prefix = namespace.orEmpty() + CalendarContractMirror.PREFIX_EVENTS

    suspend fun read(): PhoneCalendarSnapshot =
        withContext(Dispatchers.IO) {
            val device = LocalDeviceIdentity(context).getOrCreateId()
            calendarMirrorMutex.withLock {
                val sources = mutableMapOf<Long, Message.CalendarInfo>()
                val mirrors = mutableSetOf<Long>()
                val columns =
                    arrayOf(
                        Calendars._ID,
                        Calendars.CALENDAR_DISPLAY_NAME,
                        Calendars.ACCOUNT_NAME,
                        Calendars.ACCOUNT_TYPE,
                        Calendars.CAL_SYNC1,
                    )
                checkNotNull(resolver.query(Calendars.CONTENT_URI, columns, null, null, Calendars._ID)).use { cursor ->
                    while (cursor.moveToNext()) {
                        val id = cursor.getLong(0)
                        if (cursor.getString(2) == CalendarContractMirror.ACCOUNT_NAME &&
                            cursor.getString(3) == CalendarContract.ACCOUNT_TYPE_LOCAL
                        ) {
                            if (cursor.getString(4)?.startsWith(prefix) == true) mirrors += id
                        } else {
                            sources[id] = Message.CalendarInfo("$device-$id", cursor.getString(1).orEmpty())
                        }
                    }
                }
                val local = Message.CalendarInfo("$device-local", "Android")
                val created = localCreations(mirrors)
                val events = occurrences(sources, created, local)
                PhoneCalendarSnapshot(sources.values.toList() + local, events)
            }
        }

    private fun localCreations(mirrors: Set<Long>): Set<Long> {
        if (mirrors.isEmpty()) return emptySet()
        val selection =
            "${Events.CALENDAR_ID} IN (${mirrors.joinToString()}) AND " +
                "(${Events.SYNC_DATA1} IS NULL OR ${Events.SYNC_DATA1} LIKE 'local:%') AND ${Events.DELETED}=0"
        return buildSet {
            checkNotNull(resolver.query(Events.CONTENT_URI, arrayOf(Events._ID), selection, null, null)).use {
                while (it.moveToNext()) add(it.getLong(0))
            }
        }
    }

    private fun occurrences(
        sources: Map<Long, Message.CalendarInfo>,
        created: Set<Long>,
        local: Message.CalendarInfo,
    ): List<Message.CalendarEventInfo> {
        val columns =
            arrayOf(
                Instances.CALENDAR_ID,
                Instances.EVENT_ID,
                Instances.BEGIN,
                Instances.END,
                Instances.TITLE,
                Instances.DESCRIPTION,
                Instances.EVENT_LOCATION,
                Instances.ALL_DAY,
                Instances.EVENT_TIMEZONE,
                Instances.RRULE,
                Instances.RDATE,
            )
        val selection =
            "${Events.DELETED}=0 AND (${Events.STATUS} IS NULL OR ${Events.STATUS}!=${Events.STATUS_CANCELED})"
        return buildList {
            val result = resolver.query(calendarInstancesUri(), columns, selection, null, "begin, event_id")
            checkNotNull(result).use { cursor ->
                while (cursor.moveToNext()) {
                    val id = cursor.getLong(1)
                    val calendar = sources[cursor.getLong(0)] ?: local.takeIf { id in created } ?: continue
                    val start = cursor.getLong(2)
                    val recurring = !cursor.isNull(9) || !cursor.isNull(10)
                    add(
                        Message.CalendarEventInfo(
                            eventId = if (recurring) "$id-$start" else id.toString(),
                            calendarId = calendar.calendarId,
                            calendarTitle = calendar.title,
                            title = cursor.getString(4).orEmpty(),
                            notes = cursor.getString(5).orEmpty(),
                            location = cursor.getString(6).orEmpty(),
                            startAt = start,
                            endAt = cursor.getLong(3),
                            allDay = cursor.getInt(7) == 1,
                            timeZoneId = cursor.getString(8).orEmpty(),
                        ),
                    )
                }
            }
        }
    }
}

internal fun calendarInstancesUri(): android.net.Uri {
    val uri = Instances.CONTENT_URI.buildUpon()
    ContentUris.appendId(uri, 1451606400000L)
    val end = Calendar.getInstance().apply { add(Calendar.YEAR, 2) }
    ContentUris.appendId(uri, end.timeInMillis)
    return uri.build()
}
