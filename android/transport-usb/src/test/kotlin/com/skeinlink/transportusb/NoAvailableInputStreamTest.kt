package com.skeinlink.transportusb

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Test
import java.io.BufferedInputStream
import java.io.DataInputStream
import java.io.IOException
import java.io.InputStream

class NoAvailableInputStreamTest {
    @Test
    fun `readFully does not poll unsupported descriptor availability`() {
        val expected = ByteArray(31) { it.toByte() }
        val source = PartialInputStream(expected)
        val input = DataInputStream(BufferedInputStream(NoAvailableInputStream(source), 8))
        val actual = ByteArray(expected.size)

        input.readFully(actual)

        assertArrayEquals(expected, actual)
        assertEquals(0, source.availableCalls)
    }

    private class PartialInputStream(
        private val bytes: ByteArray,
    ) : InputStream() {
        var availableCalls = 0
            private set
        private var offset = 0

        override fun read(): Int = if (offset >= bytes.size) -1 else bytes[offset++].toInt() and 0xff

        override fun read(
            destination: ByteArray,
            destinationOffset: Int,
            length: Int,
        ): Int {
            if (offset >= bytes.size) return -1
            val count = minOf(length, 3, bytes.size - offset)
            bytes.copyInto(destination, destinationOffset, offset, offset + count)
            offset += count
            return count
        }

        override fun available(): Int {
            availableCalls += 1
            throw IOException("EINVAL")
        }
    }
}
