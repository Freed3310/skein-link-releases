package com.skeinlink.core.pairing

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Test

class SasTranscriptTest {
    private val nonce = ByteArray(PAIRING_NONCE_SIZE_BYTES) { 1 }
    private val macCert = ByteArray(FINGERPRINT_SIZE_BYTES) { 2 }
    private val androidCert = ByteArray(FINGERPRINT_SIZE_BYTES) { 3 }

    @Test
    fun `same inputs always derive the same transcript`() {
        assertArrayEquals(
            computeSasTranscript(nonce, macCert, androidCert),
            computeSasTranscript(nonce, macCert, androidCert),
        )
    }

    @Test
    fun `a different nonce changes the transcript`() {
        val other = computeSasTranscript(ByteArray(PAIRING_NONCE_SIZE_BYTES) { 9 }, macCert, androidCert)
        assertNotEquals(computeSasTranscript(nonce, macCert, androidCert).toList(), other.toList())
    }

    @Test
    fun `a different android cert changes the transcript`() {
        val other = computeSasTranscript(nonce, macCert, ByteArray(FINGERPRINT_SIZE_BYTES) { 9 })
        assertNotEquals(computeSasTranscript(nonce, macCert, androidCert).toList(), other.toList())
    }

    @Test
    fun `the resulting short code depends on both devices' identities, not just Mac's`() {
        val withRealAndroidKey = deriveShortCode(computeSasTranscript(nonce, macCert, androidCert))
        val withDifferentAndroidKey =
            deriveShortCode(computeSasTranscript(nonce, macCert, ByteArray(FINGERPRINT_SIZE_BYTES)))

        assertNotEquals(withRealAndroidKey, withDifferentAndroidKey)
    }

    @Test
    fun `transcript is 32 bytes (SHA-256)`() {
        assertEquals(32, computeSasTranscript(nonce, macCert, androidCert).size)
    }

    @Test
    fun `rejects ambiguous variable-length transcript fields`() {
        org.junit.Assert.assertThrows(IllegalArgumentException::class.java) {
            computeSasTranscript(byteArrayOf(1), macCert, androidCert)
        }
    }
}
