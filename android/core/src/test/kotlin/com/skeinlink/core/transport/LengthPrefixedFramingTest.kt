package com.skeinlink.core.transport

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream

class LengthPrefixedFramingTest {
    @Test
    fun `round-trips a single frame`() {
        val buffer = ByteArrayOutputStream()
        DataOutputStream(buffer).writeFrame(byteArrayOf(1, 2, 3))

        val read = DataInputStream(ByteArrayInputStream(buffer.toByteArray())).readFrame()

        assertArrayEquals(byteArrayOf(1, 2, 3), read)
    }

    @Test
    fun `round-trips an empty frame`() {
        val buffer = ByteArrayOutputStream()
        DataOutputStream(buffer).writeFrame(ByteArray(0))

        val read = DataInputStream(ByteArrayInputStream(buffer.toByteArray())).readFrame()

        assertArrayEquals(ByteArray(0), read)
    }

    @Test
    fun `reads multiple frames written back to back in order`() {
        val buffer = ByteArrayOutputStream()
        val out = DataOutputStream(buffer)
        out.writeFrame(byteArrayOf(1))
        out.writeFrame(byteArrayOf(2, 2))
        out.writeFrame(byteArrayOf(3, 3, 3))

        val input = DataInputStream(ByteArrayInputStream(buffer.toByteArray()))
        assertArrayEquals(byteArrayOf(1), input.readFrame())
        assertArrayEquals(byteArrayOf(2, 2), input.readFrame())
        assertArrayEquals(byteArrayOf(3, 3, 3), input.readFrame())
    }

    @Test
    fun `returns null at a clean end of stream`() {
        val input = DataInputStream(ByteArrayInputStream(ByteArray(0)))

        assertNull(input.readFrame())
    }

    @Test
    fun `rejects an out-of-bounds length prefix instead of allocating it`() {
        val buffer = ByteArrayOutputStream()
        DataOutputStream(buffer).writeInt(Int.MAX_VALUE)

        assertThrows(IllegalArgumentException::class.java) {
            DataInputStream(ByteArrayInputStream(buffer.toByteArray())).readFrame()
        }
    }
}
