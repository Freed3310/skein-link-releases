package com.skeinlink.features.pairing

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class QrScannerPayloadTest {
    @Test
    fun `pairing accepts binary QR without text value`() {
        assertTrue(
            hasUsableBarcodePayload(
                rawValue = null,
                rawBytes = byteArrayOf(0x01, 0x02),
                allowBinaryPayload = true,
            ),
        )
    }

    @Test
    fun `general scanner ignores binary-only barcode`() {
        assertFalse(
            hasUsableBarcodePayload(
                rawValue = null,
                rawBytes = byteArrayOf(0x01, 0x02),
                allowBinaryPayload = false,
            ),
        )
    }

    @Test
    fun `both scanners accept text barcode`() {
        assertTrue(
            hasUsableBarcodePayload(
                rawValue = "https://skein.link",
                rawBytes = null,
                allowBinaryPayload = false,
            ),
        )
    }
}
