package com.skeinlink.transportble

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class PreparedWriteBufferTest {
    @Test
    fun `ordered fragments are assembled only on take`() {
        val buffer = PreparedWriteBuffer()

        assertTrue(buffer.append("mac", "control", 0, byteArrayOf(1, 2)))
        assertTrue(buffer.append("mac", "control", 2, byteArrayOf(3, 4)))

        assertArrayEquals(byteArrayOf(1, 2, 3, 4), buffer.take("mac")["control"])
        assertTrue(buffer.take("mac").isEmpty())
    }

    @Test
    fun `invalid offset and oversized values are rejected`() {
        val buffer = PreparedWriteBuffer(maximumValueSize = 3)

        assertFalse(buffer.append("mac", "control", 1, byteArrayOf(1)))
        assertTrue(buffer.append("mac", "control", 0, byteArrayOf(1, 2)))
        assertFalse(buffer.append("mac", "control", 2, byteArrayOf(3, 4)))
        assertTrue(buffer.take("mac").isEmpty())
    }
}
