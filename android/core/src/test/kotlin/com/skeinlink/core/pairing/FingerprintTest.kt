package com.skeinlink.core.pairing

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test

class FingerprintTest {
    @Test
    fun `hex round-trips back to the original bytes`() {
        val original = byteArrayOf(0x00, 0x1A, 0xFF.toByte(), 0x0B)

        assertArrayEquals(original, original.toHexFingerprint().hexFingerprintToBytes())
    }

    @Test
    fun `hex form is colon-separated uppercase pairs`() {
        assertEquals("00:1A:FF", byteArrayOf(0x00, 0x1A, 0xFF.toByte()).toHexFingerprint())
    }

    @Test
    fun `decoder rejects non-canonical octets`() {
        listOf("A", "000A", "-1", "AA::BB", "GG").forEach { malformed ->
            assertThrows(IllegalArgumentException::class.java) {
                malformed.hexFingerprintToBytes()
            }
        }
    }
}
