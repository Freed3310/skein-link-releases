package com.skeinlink.features.notifications

import com.skeinlink.core.transport.ConnectionState
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class OneTimeCodeOutboxTest {
    @Test
    fun `offline code is discarded and cannot replay after reconnect`() =
        runTest {
            var nextId = 0
            val outbox =
                OneTimeCodeOutbox(
                    clock = { 1_000L },
                    requestId = { "otp-${++nextId}" },
                    initiallyEnabled = true,
                )

            assertFalse(outbox.offer("123456"))
            outbox.onConnectionState(ConnectionState.CONNECTED)
            assertTrue(outbox.offer("123456"))

            outbox.onConnectionState(ConnectionState.DISCONNECTED)
            assertFalse(outbox.offer("654321"))
            outbox.onConnectionState(ConnectionState.CONNECTED)
            assertTrue(outbox.offer("654321"))
            val delivered = outbox.events.first()
            assertEquals("654321", delivered.code)
            assertEquals("otp-2", delivered.requestId)
        }

    @Test
    fun `same code from SMS and notification is deduplicated for its TTL`() =
        runTest {
            var now = 1_000L
            var nextId = 0
            val outbox =
                OneTimeCodeOutbox(
                    clock = { now },
                    requestId = { "otp-${++nextId}" },
                    initiallyEnabled = true,
                )
            outbox.onConnectionState(ConnectionState.CONNECTED)

            assertTrue(outbox.offer("A7B9C2"))
            assertFalse(outbox.offer("A7B9C2"))
            val event = outbox.events.first()
            assertEquals(1_000L, event.createdAt)
            assertEquals(1_000L + ONE_TIME_CODE_TTL_MS, event.expiresAt)

            now += ONE_TIME_CODE_TTL_MS
            assertTrue(outbox.offer("A7B9C2"))
        }

    @Test
    fun `disabling rejects new codes and invalidates already dequeued events`() =
        runTest {
            var nextId = 0
            val outbox = OneTimeCodeOutbox(clock = { 1_000L }, requestId = { "otp-${++nextId}" })
            outbox.onConnectionState(ConnectionState.CONNECTED)
            assertFalse(outbox.offer("123456"))

            outbox.setEnabled(true)
            assertTrue(outbox.offer("123456"))
            val dequeued = outbox.events.first()
            assertTrue(outbox.canSend(dequeued))
            assertTrue(outbox.offer("987654"))

            outbox.setEnabled(false)
            assertFalse(outbox.canSend(dequeued))
            assertFalse(outbox.offer("123456"))
            outbox.setEnabled(true)
            assertTrue(outbox.offer("123456"))
            assertFalse(outbox.canSend(dequeued))
            assertEquals("otp-3", outbox.events.first().requestId)
        }
}
