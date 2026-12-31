package com.skeinlink.core.pairing

import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test

class PairingCodeTest {
    @Test
    fun `code is 6 characters from the documented alphabet`() {
        val fingerprint = ByteArray(32) { it.toByte() }

        val code = deriveShortCode(fingerprint)

        assertEquals(6, code.length)
        assertEquals(true, code.all { it in "ABCDEFGHJKLMNPQRSTUVWXYZ23456789" })
    }

    @Test
    fun `same fingerprint always derives the same code`() {
        val fingerprint = byteArrayOf(0x4A, 0xF3.toByte(), 0x01, 0x9C.toByte(), 0x00, 0x00)

        assertEquals(deriveShortCode(fingerprint), deriveShortCode(fingerprint))
    }

    @Test
    fun `differing fingerprints derive different codes`() {
        val a = byteArrayOf(0x00, 0x00, 0x00, 0x00)
        val b = byteArrayOf(0x00, 0x00, 0x00, 0x04)

        assertEquals(false, deriveShortCode(a) == deriveShortCode(b))
    }

    @Test
    fun `first byte alone determines the first character`() {
        val fingerprint = byteArrayOf(0b10000000.toByte(), 0, 0, 0)

        assertEquals('S', deriveShortCode(fingerprint)[0])
    }

    @Test
    fun `rejects a fingerprint shorter than 4 bytes`() {
        assertThrows(IllegalArgumentException::class.java) {
            deriveShortCode(byteArrayOf(1, 2, 3))
        }
    }
}
