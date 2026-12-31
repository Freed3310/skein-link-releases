package com.skeinlink.app

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class CalendarContractMirrorTest {
    @Test
    fun `outbound domains wait for their own initial snapshot`() {
        CalendarInitialSyncGate.reset()
        assertFalse(CalendarInitialSyncGate.isReady(reminder = false))
        assertFalse(CalendarInitialSyncGate.isReady(reminder = true))

        CalendarInitialSyncGate.markReady(reminder = true)

        assertFalse(CalendarInitialSyncGate.isReady(reminder = false))
        assertTrue(CalendarInitialSyncGate.isReady(reminder = true))
    }

    @Test
    fun `duplicate winner does not depend on EventKit order`() {
        val later = event(sourceId = "z", calendarId = "calendar-z")
        val earlier = event(sourceId = "a", calendarId = "calendar-a")

        val forward = collapseMirrorDuplicates(listOf(later, earlier))
        val reversed = collapseMirrorDuplicates(listOf(earlier, later))

        assertEquals(listOf(earlier), forward)
        assertEquals(forward, reversed)
    }

    @Test
    fun `foreign original suppresses Skein Link mirror with same title and time`() {
        val original = event(sourceId = "mac-copy", calendarId = "google")

        assertEquals(
            emptyList<MirrorEvent>(),
            collapseAgainstForeignEvents(listOf(original), setOf(original.identity)),
        )
    }

    @Test
    fun `same title at another time remains a separate event`() {
        val event = event(sourceId = "mac-copy", calendarId = "google")
        val otherTime = event.copy(startAt = 3_000, endAt = 4_000)

        assertEquals(
            listOf(event),
            collapseAgainstForeignEvents(listOf(event), setOf(otherTime.identity)),
        )
    }

    @Test
    fun `local key remains pending even when provider fingerprint matches`() {
        assertTrue(
            isLocallyChangedCalendarRow(
                eventKey = "${CalendarMutationOutbox.LOCAL_KEY_PREFIX}probe",
                writtenFingerprint = "same",
                actualFingerprint = "same",
            ),
        )
    }

    @Test
    fun `physical deletion is derived from durable snapshot baseline`() {
        val baseline = setOf("evt:calendar\u001Fevent-a", "evt:calendar\u001Fevent-b")

        assertEquals(
            setOf("evt:calendar\u001Fevent-a"),
            missingMirrorKeys(baseline, currentKeys = setOf("evt:calendar\u001Fevent-b")),
        )
    }

    private fun event(
        sourceId: String,
        calendarId: String,
    ) = MirrorEvent(
        sourceId = sourceId,
        calendarSourceId = calendarId,
        title = "Встреча",
        notes = "",
        location = "",
        startAt = 1_000,
        endAt = 2_000,
        allDay = false,
        timeZoneId = "Europe/Moscow",
        updatedAt = 3_000,
    )
}
