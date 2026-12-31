package com.skeinlink.app

import android.content.Context
import android.util.Log
import com.skeinlink.core.protocol.Message

private const val CALENDAR_TAG = "CalendarSync"

internal class CalendarSnapshotHandler(
    context: Context,
    private val settings: CalendarSyncSettingsStore,
    private val onApplied: () -> Unit = {},
    namespace: String? = null,
) {
    private val mirror =
        CalendarContractMirror(
            context.applicationContext,
            keyPrefix = CalendarContractMirror.PREFIX_EVENTS,
            tag = CALENDAR_TAG,
            namespace = namespace,
        )
    private val assembler =
        SnapshotPageAssembler<Message.CalendarSnapshotPage>(
            syncIdOf = Message.CalendarSnapshotPage::syncId,
            indexOf = Message.CalendarSnapshotPage::pageIndex,
            countOf = Message.CalendarSnapshotPage::pageCount,
        )

    suspend fun handle(message: Message?): Boolean {
        if (message !is Message.CalendarSnapshotPage) return false
        if (accepts(message)) assembler.accept(message)?.let { apply(it) }
        return true
    }

    @Suppress("ReturnCount")
    private fun accepts(page: Message.CalendarSnapshotPage): Boolean {
        if (!settings.enabled.value) return false
        if (!mirror.hasPermissions()) {
            Log.w(CALENDAR_TAG, "Calendar snapshot ignored: permissions are not granted")
            return false
        }
        if (page.error != null) {
            Log.w(CALENDAR_TAG, "Mac calendar snapshot failed: ${page.error}")
            return false
        }
        if (!assembler.isValid(page)) {
            Log.w(CALENDAR_TAG, "Invalid calendar page ${page.pageIndex}/${page.pageCount}")
            return false
        }
        return true
    }

    private suspend fun apply(pages: List<Message.CalendarSnapshotPage>) {
        val calendars =
            pages
                .flatMap(Message.CalendarSnapshotPage::calendars)
                .distinctBy(Message.CalendarInfo::calendarId)
                .map { MirrorCalendar(sourceId = it.calendarId, title = it.title) }
        val events =
            pages
                .flatMap(Message.CalendarSnapshotPage::events)
                .distinctBy { it.calendarId to it.eventId }
                .map { event ->
                    MirrorEvent(
                        sourceId = event.eventId,
                        calendarSourceId = event.calendarId,
                        title = event.title,
                        notes = event.notes,
                        location = event.location,
                        startAt = event.startAt,
                        endAt = event.endAt,
                        allDay = event.allDay,
                        timeZoneId = event.timeZoneId,
                        updatedAt = event.updatedAt,
                    )
                }
        runCatching { mirror.reconcile(calendars, events) }
            .onSuccess {
                CalendarInitialSyncGate.markReady(reminder = false)
                onApplied()
            }.onFailure { Log.e(CALENDAR_TAG, "Calendar snapshot reconcile failed", it) }
    }
}
