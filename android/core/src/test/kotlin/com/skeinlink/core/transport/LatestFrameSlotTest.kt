package com.skeinlink.core.transport

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Test

class LatestFrameSlotTest {
    @Test
    fun `only the newest offered frame is delivered after a long offline period`() =
        runBlocking {
            val slot = LatestFrameSlot()
            repeat(50) { i -> slot.offer(byteArrayOf(i.toByte())) }

            val delivered = mutableListOf<Byte>()
            val firstDelivery = CompletableDeferred<Byte>()
            val consumer =
                launch {
                    slot.consumeEach { frame ->
                        delivered.add(frame[0])
                        firstDelivery.complete(frame[0])
                    }
                }
            firstDelivery.await()
            consumer.cancelAndJoin()

            assertEquals(
                "only the latest offered frame must ever be delivered, not a backlog",
                listOf(49.toByte()),
                delivered,
            )
        }

    @Test
    fun `a frame offered while the previous one is mid-delivery is not lost`() =
        runBlocking {
            val slot = LatestFrameSlot()
            val firstFrameStarted = CompletableDeferred<Unit>()
            val releaseFirstFrame = CompletableDeferred<Unit>()
            val secondFrameDelivered = CompletableDeferred<Unit>()
            val delivered = mutableListOf<Byte>()

            slot.offer(byteArrayOf(1))

            coroutineScope {
                val consumer =
                    launch {
                        slot.consumeEach { frame ->
                            delivered.add(frame[0])
                            if (frame[0] == 1.toByte()) {
                                firstFrameStarted.complete(Unit)
                                releaseFirstFrame.await()
                            } else {
                                secondFrameDelivered.complete(Unit)
                            }
                        }
                    }
                firstFrameStarted.await()
                slot.offer(byteArrayOf(2))
                releaseFirstFrame.complete(Unit)
                secondFrameDelivered.await()
                consumer.cancelAndJoin()
            }

            assertEquals(listOf<Byte>(1, 2), delivered)
        }
}
