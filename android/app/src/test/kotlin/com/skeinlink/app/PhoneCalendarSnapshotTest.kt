package com.skeinlink.app

import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class PhoneCalendarSnapshotTest {
    private val calendars = listOf(Message.CalendarInfo("phone-1", "Local"))

    @Test
    fun `last deletion still sends a complete empty snapshot`() {
        val page = PhoneCalendarSnapshot(calendars, emptyList()).pages().single()
        assertEquals(1, page.pageCount)
        assertEquals(0, page.pageIndex)
        assertEquals(calendars, page.calendars)
        assertTrue(page.events.isEmpty())
        assertEquals(page, MessageCodec.decode(MessageCodec.encode(page)))
    }

    @Test
    fun `history and recurring instances survive pagination and encoding`() {
        val events =
            (1..41).map { i ->
                Message.CalendarEventInfo(
                    eventId = "42-$i",
                    calendarId = "phone-1",
                    calendarTitle = "Local",
                    title = "Meeting",
                    startAt = 1496122200000L + i * 86400000L,
                    endAt = 1496125800000L + i * 86400000L,
                )
            }
        val pages = PhoneCalendarSnapshot(calendars, events).pages()
        assertEquals(listOf(0, 1, 2), pages.map { it.pageIndex })
        assertTrue(pages.all { it.pageCount == 3 && it.syncId == pages.first().syncId })
        assertEquals(calendars, pages.flatMap { it.calendars })
        val decoded = pages.map { MessageCodec.decode(MessageCodec.encode(it)) as Message.CalendarSnapshotPage }
        assertEquals(events, decoded.flatMap { it.events })
    }
}
