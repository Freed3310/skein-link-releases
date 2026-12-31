package com.skeinlink.core.transport

import com.skeinlink.core.protocol.Frame
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Test
import kotlin.random.Random

class BleChunkingTest {
    @Test
    fun `BleFrameCodec round-trips a frame`() {
        val frame = Frame(msgId = 42, seq = 1, total = 3, data = byteArrayOf(1, 2, 3, 4, 5))

        val decoded = BleFrameCodec.decode(BleFrameCodec.encode(frame))

        assertEquals(frame.msgId, decoded.msgId)
        assertEquals(frame.seq, decoded.seq)
        assertEquals(frame.total, decoded.total)
        assertArrayEquals(frame.data, decoded.data)
    }

    @Test
    fun `chunking then reassembling recovers the original payload`() {
        val payload = Random.Default.nextBytes(500)

        val chunks = chunkPayload(msgId = 7, payload = payload, maxChunkDataSize = 20)
        assertEquals(25, chunks.size)

        val reassembler = BleFrameReassembler()
        var result: ByteArray? = null
        for (chunk in chunks) {
            result = reassembler.accept(chunk)
        }

        assertArrayEquals(payload, result)
    }

    @Test
    fun `reassembly tolerates chunks arriving out of order`() {
        val payload = Random.Default.nextBytes(100)
        val chunks = chunkPayload(msgId = 1, payload = payload, maxChunkDataSize = 10).shuffled(Random(42))

        val reassembler = BleFrameReassembler()
        var result: ByteArray? = null
        for (chunk in chunks) {
            result = reassembler.accept(chunk)
        }

        assertArrayEquals(payload, result)
    }

    @Test
    fun `an empty payload still round-trips as a single empty chunk`() {
        val chunks = chunkPayload(msgId = 3, payload = ByteArray(0), maxChunkDataSize = 20)
        assertEquals(1, chunks.size)

        val reassembler = BleFrameReassembler()
        val result = reassembler.accept(chunks.single())

        assertArrayEquals(ByteArray(0), result)
    }

    @Test
    fun `incomplete reassembly returns null until the last chunk arrives`() {
        val payload = Random.Default.nextBytes(50)
        val chunks = chunkPayload(msgId = 9, payload = payload, maxChunkDataSize = 10)
        val reassembler = BleFrameReassembler()

        for (chunk in chunks.dropLast(1)) {
            assertNull(reassembler.accept(chunk))
        }
        assertArrayEquals(payload, reassembler.accept(chunks.last()))
    }

    @Test
    fun `two interleaved messages with different msgIds reassemble independently`() {
        val payloadA = Random.Default.nextBytes(30)
        val payloadB = Random.Default.nextBytes(45)
        val chunksA = chunkPayload(msgId = 1, payload = payloadA, maxChunkDataSize = 10)
        val chunksB = chunkPayload(msgId = 2, payload = payloadB, maxChunkDataSize = 10)

        val reassembler = BleFrameReassembler()
        var resultA: ByteArray? = null
        var resultB: ByteArray? = null
        val maxLen = maxOf(chunksA.size, chunksB.size)
        for (i in 0 until maxLen) {
            chunksA.getOrNull(i)?.let { resultA = reassembler.accept(it) ?: resultA }
            chunksB.getOrNull(i)?.let { resultB = reassembler.accept(it) ?: resultB }
        }

        assertArrayEquals(payloadA, resultA)
        assertArrayEquals(payloadB, resultB)
    }

    @Test
    fun `reassembler bounds incomplete messages chunks and payload bytes`() {
        val reassembler =
            BleFrameReassembler(
                maximumPendingMessages = 1,
                maximumChunksPerMessage = 2,
                maximumPayloadSize = 3,
            )
        assertNull(reassembler.accept(Frame(msgId = 1, seq = 0, total = 2, data = byteArrayOf(1))))
        assertThrows(IllegalArgumentException::class.java) {
            reassembler.accept(Frame(msgId = 2, seq = 0, total = 2, data = byteArrayOf(1)))
        }

        reassembler.reset()
        assertThrows(IllegalArgumentException::class.java) {
            reassembler.accept(Frame(msgId = 1, seq = 0, total = 3, data = byteArrayOf(1)))
        }
        assertThrows(IllegalArgumentException::class.java) {
            reassembler.accept(Frame(msgId = 1, seq = 0, total = 1, data = byteArrayOf(1, 2, 3, 4)))
        }
    }
}
