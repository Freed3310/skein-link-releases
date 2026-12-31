package com.skeinlink.features.clipboard

import android.content.Context
import androidx.test.core.app.ApplicationProvider
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.advanceUntilIdle
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.util.concurrent.atomic.AtomicInteger

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
@OptIn(ExperimentalCoroutinesApi::class)
class ClipboardOutboxTest {
    private val context: Context = ApplicationProvider.getApplicationContext()

    private fun fakeIdGenerator(): () -> String {
        val counter = AtomicInteger(0)
        return { "id-${counter.incrementAndGet()}" }
    }

    private fun newOutbox(idGenerator: () -> String = fakeIdGenerator()) =
        ClipboardOutbox(context, idGenerator = idGenerator, clock = { 1L })

    @Before
    fun clearPersistedState() {
        runBlocking { newOutbox().clear() }
    }

    @Test
    fun `offer before any pairing session is active is dropped`() =
        runBlocking {
            val outbox = newOutbox()

            outbox.offerForTesting("nobody to send this to yet")

            assertNull(outbox.currentEvent.first())
        }

    @Test
    fun `offer after starting a session is the current event`() =
        runBlocking {
            val outbox = newOutbox()
            outbox.startNewSession()

            outbox.offerForTesting("hello")

            val event = outbox.currentEvent.first()
            assertEquals("hello", event?.text)
        }

    @Test
    fun `ensureSession activates an upgraded existing pairing without clearing current state`() =
        runBlocking {
            val outbox = newOutbox()
            outbox.ensureSession()
            outbox.offerForTesting("kept across restart")
            val before = outbox.currentEvent.first()

            outbox.ensureSession()

            assertEquals(before, outbox.currentEvent.first())
        }

    @Test
    fun `a second offer replaces the first — real latest-wins, not a queue of both`() =
        runBlocking {
            val outbox = newOutbox()
            outbox.startNewSession()

            outbox.offerForTesting("first copy")
            outbox.offerForTesting("second copy")

            assertEquals("second copy", outbox.currentEvent.first()?.text)
        }

    @Test
    fun `image survives outbox recreation with exact bytes and mime type`() =
        runBlocking {
            val image = byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47, 0x01)
            val firstInstance = newOutbox()
            firstInstance.startNewSession()
            firstInstance.offerImageForTesting(image, "image/png")

            val recreated = ClipboardOutbox(context).currentEvent.first()
            val content = recreated?.content as ClipboardContent.Image

            assertArrayEquals(image, content.data)
            assertEquals("image/png", content.mimeType)
        }

    @Test
    fun `starting a new session discards the previous one's event even without an explicit clear`() =
        runBlocking {
            val outbox = newOutbox()
            outbox.startNewSession()
            outbox.offerForTesting("secret text copied while paired with the old Mac")
            assertEquals("secret text copied while paired with the old Mac", outbox.currentEvent.first()?.text)

            outbox.startNewSession()

            assertNull(
                "the old pairing's clipboard content must never surface once a new session starts",
                outbox.currentEvent.first(),
            )
        }

    @Test
    fun `offering for the new session after starting it works normally`() =
        runBlocking {
            val outbox = newOutbox()
            outbox.startNewSession()
            outbox.offerForTesting("old Mac's text")
            outbox.startNewSession()

            outbox.offerForTesting("new Mac's text")

            assertEquals("new Mac's text", outbox.currentEvent.first()?.text)
        }

    @Test
    fun `clear wipes the current event and the session`() =
        runBlocking {
            val outbox = newOutbox()
            outbox.startNewSession()
            outbox.offerForTesting("goodbye")

            outbox.clear()

            assertNull(outbox.currentEvent.first())
            outbox.offerForTesting("should also be dropped")
            assertNull(outbox.currentEvent.first())
        }

    @Test
    fun `the event, including its eventId, survives the outbox being recreated`() =
        runBlocking {
            val firstInstance = newOutbox()
            firstInstance.startNewSession()
            firstInstance.offerForTesting("survives recreation")
            val originalEvent = firstInstance.currentEvent.first()

            val recreatedInstance = ClipboardOutbox(context)

            val event = recreatedInstance.currentEvent.first()
            assertEquals("survives recreation", event?.text)
            assertEquals(
                "a resend must reuse the same eventId, not mint a new one on recreation",
                originalEvent?.eventId,
                event?.eventId,
            )
        }

    @Test
    fun `each genuinely new offer mints a distinct eventId`() =
        runBlocking {
            val outbox = newOutbox()
            outbox.startNewSession()

            outbox.offerForTesting("first")
            val firstEventId = outbox.currentEvent.first()?.eventId
            outbox.offerForTesting("second")
            val secondEventId = outbox.currentEvent.first()?.eventId

            assertNotEquals(firstEventId, secondEventId)
        }

    @Test
    fun `the same OS change fanned out by two subscribers is accepted once`() =
        runBlocking {
            val outbox = newOutbox()
            outbox.startNewSession()
            val change = LocalClipboardChange("one physical copy", changeId = 1L)

            outbox.offerChangeForTesting(change)
            val first = outbox.currentEvent.first()
            outbox.offerChangeForTesting(change)

            assertEquals(first, outbox.currentEvent.first())
        }

    @Test
    fun `pending old-session offer cannot cross a new session boundary`() =
        runTest {
            val dispatcher = StandardTestDispatcher(testScheduler)
            val outbox = ClipboardOutbox(context, fakeIdGenerator(), { 1L }, dispatcher)
            outbox.startNewSession()

            outbox.offer(LocalClipboardChange("old peer secret", changeId = 1L))
            outbox.startNewSession()
            advanceUntilIdle()
            outbox.awaitPendingWritesForTesting()

            assertNull(outbox.currentEvent.first())
        }

    @Test
    fun `multiple pending offers persist only the newest event`() =
        runTest {
            val dispatcher = StandardTestDispatcher(testScheduler)
            val outbox = ClipboardOutbox(context, fakeIdGenerator(), { 1L }, dispatcher)
            outbox.startNewSession()

            outbox.offer(LocalClipboardChange("first", changeId = 1L))
            outbox.offer(LocalClipboardChange("second", changeId = 2L))
            advanceUntilIdle()
            outbox.awaitPendingWritesForTesting()

            assertEquals("second", outbox.currentEvent.first()?.text)
        }

    @Test
    fun `multiple pending offers record every logical copy while delivery keeps only newest`() =
        runTest {
            val dispatcher = StandardTestDispatcher(testScheduler)
            val recorded = mutableListOf<ClipboardOutboxEvent>()
            val outbox =
                ClipboardOutbox(
                    context = context,
                    idGenerator = fakeIdGenerator(),
                    clock = { recorded.size.toLong() + 1L },
                    backgroundDispatcher = dispatcher,
                    historyRecorder = { recorded.add(it) },
                )
            outbox.startNewSession()

            outbox.offer(LocalClipboardChange("first", changeId = 1L))
            outbox.offer(LocalClipboardChange("second", changeId = 2L))
            outbox.offer(LocalClipboardChange("third", changeId = 3L))
            advanceUntilIdle()
            outbox.awaitPendingWritesForTesting()

            assertEquals(listOf("first", "second", "third"), recorded.map { it.text })
            assertEquals("third", outbox.currentEvent.first()?.text)
        }

    @Test
    fun `fan-out of one physical change records history once`() =
        runBlocking {
            val recorded = mutableListOf<ClipboardOutboxEvent>()
            val outbox =
                ClipboardOutbox(
                    context = context,
                    idGenerator = fakeIdGenerator(),
                    clock = { 1L },
                    historyRecorder = { recorded.add(it) },
                )
            outbox.startNewSession()
            val change = LocalClipboardChange("one physical copy", changeId = 1L)

            outbox.offerChangeForTesting(change)
            outbox.offerChangeForTesting(change)

            assertEquals(listOf("one physical copy"), recorded.map { it.text })
        }

    @Test
    fun `local image is recorded in history as well as latest-wins delivery`() =
        runBlocking {
            val recorded = mutableListOf<ClipboardOutboxEvent>()
            val outbox =
                ClipboardOutbox(
                    context = context,
                    idGenerator = fakeIdGenerator(),
                    clock = { 1L },
                    historyRecorder = { recorded.add(it) },
                )
            outbox.startNewSession()
            val image = ClipboardContent.Image(byteArrayOf(1, 2, 3), "image/png")

            outbox.offerChangeForTesting(LocalClipboardChange(image, changeId = 1L))

            assertEquals(listOf(image), recorded.map { it.content })
            assertEquals(image, outbox.currentEvent.first()?.content)
        }
}
