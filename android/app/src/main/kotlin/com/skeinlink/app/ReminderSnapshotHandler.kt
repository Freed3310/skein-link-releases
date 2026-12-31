package com.skeinlink.app

import android.content.Context
import android.util.Log
import com.skeinlink.core.protocol.Message
import java.util.concurrent.TimeUnit

private const val REMINDER_TAG = "ReminderSync"

internal class ReminderSnapshotHandler(
    private val context: Context,
    private val settings: ReminderSyncSettingsStore,
    private val onApplied: () -> Unit = {},
    namespace: String? = null,
) {
    private val mirror =
        CalendarContractMirror(
            context.applicationContext,
            keyPrefix = CalendarContractMirror.PREFIX_REMINDERS,
            tag = REMINDER_TAG,
            namespace = namespace,
        )
    private val assembler =
        SnapshotPageAssembler<Message.ReminderSnapshotPage>(
            syncIdOf = Message.ReminderSnapshotPage::syncId,
            indexOf = Message.ReminderSnapshotPage::pageIndex,
            countOf = Message.ReminderSnapshotPage::pageCount,
        )

    suspend fun handle(message: Message?): Boolean {
        if (message !is Message.ReminderSnapshotPage) return false
        if (accepts(message)) assembler.accept(message)?.let { apply(it) }
        return true
    }

    @Suppress("ReturnCount")
    private fun accepts(page: Message.ReminderSnapshotPage): Boolean {
        if (!settings.enabled.value) return false
        if (!mirror.hasPermissions()) {
            Log.w(REMINDER_TAG, "Reminder snapshot ignored: calendar permissions are not granted")
            return false
        }
        if (page.error != null) {
            Log.w(REMINDER_TAG, "Mac reminder snapshot failed: ${page.error}")
            return false
        }
        if (!assembler.isValid(page)) {
            Log.w(REMINDER_TAG, "Invalid reminder page ${page.pageIndex}/${page.pageCount}")
            return false
        }
        return true
    }

    private suspend fun apply(pages: List<Message.ReminderSnapshotPage>) {
        val listTitles =
            pages
                .flatMap(Message.ReminderSnapshotPage::lists)
                .associateBy(Message.ReminderListInfo::listId, Message.ReminderListInfo::title)
        val reminders =
            pages
                .flatMap(Message.ReminderSnapshotPage::reminders)
                .distinctBy(Message.ReminderInfo::reminderId)

        val dated = reminders.filter { it.dueAt != null }
        val undated = reminders.size - dated.size
        if (undated > 0) Log.i(REMINDER_TAG, "Skipped $undated reminders without a due date")

        val calendars = listOf(MirrorCalendar(CALENDAR_SOURCE_ID, context.getString(R.string.reminders_calendar_name)))
        val entries = dated.mapNotNull { toEntry(it, listTitles) }
        runCatching { mirror.reconcile(calendars, entries) }
            .onSuccess {
                CalendarInitialSyncGate.markReady(reminder = true)
                onApplied()
            }.onFailure { Log.e(REMINDER_TAG, "Reminder snapshot reconcile failed", it) }
    }

    private fun toEntry(
        reminder: Message.ReminderInfo,
        listTitles: Map<String, String>,
    ): MirrorEvent? {
        val dueAt = reminder.dueAt ?: return null
        val allDay = !reminder.dueHasTime
        val span = if (allDay) TimeUnit.DAYS.toMillis(1) else TimeUnit.HOURS.toMillis(1)
        return MirrorEvent(
            sourceId = reminder.reminderId,
            calendarSourceId = CALENDAR_SOURCE_ID,
            title = if (reminder.completed) "$COMPLETION_MARK${reminder.title}" else reminder.title,
            notes = describe(reminder, listTitles[reminder.listId] ?: reminder.listTitle),
            location = "",
            startAt = dueAt,
            endAt = dueAt + span,
            allDay = allDay,
            timeZoneId = reminder.dueTimeZoneId,
            updatedAt = reminder.updatedAt,
        )
    }

    private fun describe(
        reminder: Message.ReminderInfo,
        listTitle: String,
    ): String {
        val header = context.getString(R.string.reminders_calendar_list_prefix, listTitle)
        return if (reminder.notes.isBlank()) header else "$header\n\n${reminder.notes}"
    }

    private companion object {
        const val CALENDAR_SOURCE_ID = "all"

        const val COMPLETION_MARK = "✓ "
    }
}
