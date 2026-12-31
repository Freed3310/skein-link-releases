package com.skeinlink.features.notifications

import com.skeinlink.core.protocol.Message
import com.skeinlink.core.transport.ConnectionState
import kotlinx.coroutines.flow.take
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class NotificationOutboxTest {
    @Test
    fun `offline events are rejected and never replayed after connect`() =
        runTest {
            var now = 100L
            val outbox = NotificationOutbox(capacity = 4, clock = { now })

            assertFalse(outbox.offer(message(timestamp = 90L)))
            outbox.onConnectionState(ConnectionState.CONNECTED)
            assertFalse(outbox.offer(message(timestamp = 90L)))
            assertTrue(outbox.offer(message(timestamp = 100L)))

            assertEquals(listOf(message(timestamp = 100L)), outbox.events.take(1).toList())
        }

    @Test
    fun `disconnect clears pending events and starts a new live interval`() =
        runTest {
            var now = 100L
            val outbox = NotificationOutbox(capacity = 4, clock = { now })
            outbox.onConnectionState(ConnectionState.CONNECTED)
            assertTrue(outbox.offer(message(timestamp = 100L, title = "old")))

            outbox.onConnectionState(ConnectionState.DISCONNECTED)
            now = 200L
            outbox.onConnectionState(ConnectionState.CONNECTED)
            assertFalse(outbox.offer(message(timestamp = 150L, title = "offline")))
            assertTrue(outbox.offer(message(timestamp = 200L, title = "new")))

            assertEquals(
                listOf(message(timestamp = 200L, title = "new")),
                outbox.events.take(1).toList(),
            )
        }

    @Test
    fun `online burst is bounded with oldest events dropped`() =
        runTest {
            val outbox = NotificationOutbox(capacity = 2, clock = { 0L })
            outbox.onConnectionState(ConnectionState.CONNECTED)

            assertTrue(outbox.offer(message(timestamp = 1L, title = "one")))
            assertTrue(outbox.offer(message(timestamp = 2L, title = "two")))
            assertTrue(outbox.offer(message(timestamp = 3L, title = "three")))

            assertEquals(
                listOf(
                    message(timestamp = 2L, title = "two"),
                    message(timestamp = 3L, title = "three"),
                ),
                outbox.events.take(2).toList(),
            )
        }

    private fun message(
        timestamp: Long,
        title: String = "title",
    ) = Message.Notification(
        appId = "com.example",
        appName = "Example",
        title = title,
        body = "body",
        timestamp = timestamp,
    )
}
