package com.skeinlink.app

import com.skeinlink.core.transport.TransportKind
import com.skeinlink.features.clipboard.ClipboardOutboxEvent
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.advanceUntilIdle
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class ReconnectResyncTest {
    private val event = ClipboardOutboxEvent(text = "hello", eventId = "evt-fixed", timestamp = 1L)

    @Test
    fun `sends the current event on the initial connect`() =
        runTest {
            val transports = flowOf<TransportKind?>(TransportKind.LAN)
            val sent = mutableListOf<ClipboardOutboxEvent>()

            syncCurrentClipboard(
                activeTransport = transports,
                currentEvent = flowOf(event),
                send = { sent.add(it) },
            )

            assertEquals(listOf(event), sent)
        }

    @Test
    fun `re-sends on every reconnect, not just the first connect, reusing the same eventId`() =
        runTest {
            val transports =
                listOf(
                    null,
                    TransportKind.LAN,
                    null,
                    TransportKind.LAN,
                )
            val sent = mutableListOf<ClipboardOutboxEvent>()

            syncCurrentClipboard(
                activeTransport = transports.asFlow(),
                currentEvent = flowOf(event),
                send = { sent.add(it) },
            )

            assertEquals(listOf(event, event), sent)
            assertEquals(
                "a reconnect must never mint a new eventId for the same logical event",
                setOf("evt-fixed"),
                sent.map { it.eventId }.toSet(),
            )
        }

    @Test
    fun `sends nothing when there is no known clipboard event yet`() =
        runTest {
            val sent = mutableListOf<ClipboardOutboxEvent>()

            syncCurrentClipboard(
                activeTransport = flowOf<TransportKind?>(TransportKind.LAN),
                currentEvent = flowOf(null),
                send = { sent.add(it) },
            )

            assertEquals(emptyList<ClipboardOutboxEvent>(), sent)
        }

    @Test
    fun `no active transport does not trigger a send`() =
        runTest {
            val sent = mutableListOf<ClipboardOutboxEvent>()

            syncCurrentClipboard(
                activeTransport = flowOf<TransportKind?>(null),
                currentEvent = flowOf(event),
                send = { sent.add(it) },
            )

            assertEquals(emptyList<ClipboardOutboxEvent>(), sent)
        }

    @Test
    fun `many offline changes collapse to one latest event on reconnect`() =
        runTest {
            val transport = MutableStateFlow<TransportKind?>(null)
            val events = MutableStateFlow<ClipboardOutboxEvent?>(null)
            val sent = mutableListOf<ClipboardOutboxEvent>()
            val worker = launch { syncCurrentClipboard(transport, events, sent::add) }
            advanceUntilIdle()

            repeat(100) { index ->
                events.value = ClipboardOutboxEvent("text-$index", "event-$index", index.toLong())
            }
            advanceUntilIdle()
            assertEquals(emptyList<ClipboardOutboxEvent>(), sent)

            transport.value = TransportKind.LAN
            advanceUntilIdle()

            assertEquals(listOf("event-99"), sent.map { it.eventId })
            worker.cancel()
        }

    @Test
    fun `new event while connected sends once and initial connect does not duplicate`() =
        runTest {
            val transport = MutableStateFlow<TransportKind?>(null)
            val events = MutableStateFlow<ClipboardOutboxEvent?>(event)
            val sent = mutableListOf<ClipboardOutboxEvent>()
            val worker = launch { syncCurrentClipboard(transport, events, sent::add) }
            advanceUntilIdle()

            transport.value = TransportKind.LAN
            advanceUntilIdle()
            val next = ClipboardOutboxEvent("next", "evt-next", 2L)
            events.value = next
            advanceUntilIdle()

            assertEquals(listOf(event, next), sent)
            worker.cancel()
        }

    @Test
    fun `switch from LAN to BLE re-sends current state without an offline transition`() =
        runTest {
            val transport = MutableStateFlow<TransportKind?>(TransportKind.LAN)
            val events = MutableStateFlow<ClipboardOutboxEvent?>(event)
            val sent = mutableListOf<ClipboardOutboxEvent>()
            val worker = launch { syncCurrentClipboard(transport, events, sent::add) }
            advanceUntilIdle()

            transport.value = TransportKind.BLE
            advanceUntilIdle()

            assertEquals(listOf(event, event), sent)
            worker.cancel()
        }

    private fun List<TransportKind?>.asFlow() = flow { forEach { emit(it) } }

    private fun <T> flowOf(value: T) = flow { emit(value) }
}
