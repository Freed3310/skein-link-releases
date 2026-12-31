package com.skeinlink.core.transport

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertThrows
import org.junit.Test

class MuxFrameTest {
    @Test
    fun `control frames round-trip with a zero stream`() {
        val decoded = MuxFrame.decode(MuxFrame.control("сообщение".toByteArray()))
        assertEquals(MuxFrame.KIND_CONTROL, decoded.kind)
        assertEquals(MuxFrame.CONTROL_STREAM_ID, decoded.streamId)
        assertArrayEquals("сообщение".toByteArray(), decoded.payload)
    }

    @Test
    fun `stream identifiers survive the full unsigned range`() {
        for (id in listOf(0, 1, 2, 255, 256, 65_535, 16_777_216, Int.MAX_VALUE)) {
            val decoded = MuxFrame.decode(MuxFrame.encode(MuxFrame.KIND_DATA, id, byteArrayOf(7)))
            assertEquals(id, decoded.streamId)
        }
    }

    @Test
    fun `empty payloads are legal — close carries no data`() {
        val decoded = MuxFrame.decode(MuxFrame.encode(MuxFrame.KIND_CLOSE, 4, ByteArray(0)))
        assertEquals(MuxFrame.KIND_CLOSE, decoded.kind)
        assertEquals(0, decoded.payload.size)
    }

    @Test
    fun `each side allocates from its own half of the number space`() {
        var mac = MuxFrame.firstStreamId(isInitiator = true)
        var android = MuxFrame.firstStreamId(isInitiator = false)
        val macIds = mutableSetOf<Int>()
        val androidIds = mutableSetOf<Int>()
        repeat(100) {
            macIds.add(mac)
            androidIds.add(android)
            mac = MuxFrame.nextStreamId(mac)
            android = MuxFrame.nextStreamId(android)
        }
        assertNotEquals(MuxFrame.firstStreamId(true), MuxFrame.firstStreamId(false))
        assertEquals(emptySet<Int>(), macIds intersect androidIds)
        assertEquals(false, macIds.contains(MuxFrame.CONTROL_STREAM_ID))
        assertEquals(false, androidIds.contains(MuxFrame.CONTROL_STREAM_ID))
    }

    @Test
    fun `a truncated or unknown frame is rejected rather than misread`() {
        assertThrows(IllegalArgumentException::class.java) { MuxFrame.decode(ByteArray(4)) }
        assertThrows(IllegalArgumentException::class.java) {
            MuxFrame.decode(byteArrayOf(9, 0, 0, 0, 0))
        }
    }
}
