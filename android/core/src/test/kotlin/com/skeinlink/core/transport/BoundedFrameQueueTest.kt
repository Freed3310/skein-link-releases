package com.skeinlink.core.transport

import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Test

class BoundedFrameQueueTest {
    @Test
    fun `keeps only the most recent frames once over capacity`() =
        runBlocking {
            val queue = BoundedFrameQueue(capacity = 4)
            repeat(10) { i -> queue.send(byteArrayOf(i.toByte())) }
            queue.close()

            val received = mutableListOf<Byte>()
            queue.consumeEach { frame -> received.add(frame[0]) }

            assertEquals(listOf<Byte>(6, 7, 8, 9), received)
        }

    @Test
    fun `a long offline period does not grow the queue without bound`() =
        runBlocking {
            val queue = BoundedFrameQueue(capacity = 8)
            repeat(50_000) { i -> queue.send(byteArrayOf((i % 128).toByte())) }
            queue.close()

            var count = 0
            queue.consumeEach { count++ }

            assertEquals(8, count)
        }

    @Test
    fun `a queue within capacity keeps every frame`() =
        runBlocking {
            val queue = BoundedFrameQueue(capacity = 8)
            repeat(5) { i -> queue.send(byteArrayOf(i.toByte())) }
            queue.close()

            val received = mutableListOf<Byte>()
            queue.consumeEach { frame -> received.add(frame[0]) }

            assertEquals(listOf<Byte>(0, 1, 2, 3, 4), received)
        }

    @Test
    fun `clear drops pending frames but keeps the queue reusable`() =
        runBlocking {
            val queue = BoundedFrameQueue(capacity = 4)
            queue.send(byteArrayOf(1))
            queue.send(byteArrayOf(2))
            queue.clear()
            queue.send(byteArrayOf(3))
            queue.close()

            val received = mutableListOf<Byte>()
            queue.consumeEach { frame -> received.add(frame[0]) }

            assertEquals(listOf<Byte>(3), received)
        }
}
