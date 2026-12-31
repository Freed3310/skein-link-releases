package com.skeinlink.app

import org.junit.Assert.assertEquals
import org.junit.Test

class NfcPayloadDecoderTest {
    @Test
    fun `decodes ndef uri and text`() {
        val uri =
            NfcPayloadDecoder.decode(
                listOf(
                    record(
                        1,
                        "U",
                        byteArrayOf(0x04) + "example.com".toByteArray(),
                    ),
                ),
                byteArrayOf(),
            )
        val textPayload = byteArrayOf(0x02) + "ru".toByteArray() + "Привет".toByteArray()
        val text = NfcPayloadDecoder.decode(listOf(record(1, "T", textPayload)), byteArrayOf())

        assertEquals(RemoteScanPayload("nfc_uri", "NDEF_URI", "https://example.com"), uri)
        assertEquals(RemoteScanPayload("nfc_text", "NDEF_TEXT", "Привет"), text)
    }

    @Test
    fun `decodes wifi simple configuration credential`() {
        val credential =
            tlv(0x1045, "Office;5G".toByteArray()) +
                tlv(0x1003, byteArrayOf(0x00, 0x20)) +
                tlv(0x1027, "p:a;ss".toByteArray())
        val payload = tlv(0x100E, credential)

        val result =
            NfcPayloadDecoder.decode(
                listOf(record(2, "application/vnd.wfa.wsc", payload)),
                byteArrayOf(),
            )

        assertEquals("wifi", result.kind)
        assertEquals("NDEF_WIFI_WSC", result.format)
        assertEquals("WIFI:S:Office\\;5G;T:WPA;P:p\\:a\\;ss;;", result.value)
    }

    @Test
    fun `falls back to uppercase tag serial`() {
        val result = NfcPayloadDecoder.decode(emptyList(), byteArrayOf(0x01, 0xAF.toByte(), 0x00))

        assertEquals(RemoteScanPayload("nfc_serial", "NFC_UID", "01AF00"), result)
    }

    private fun record(
        tnf: Short,
        type: String,
        payload: ByteArray,
    ) = RawNdefRecord(tnf, type.toByteArray(Charsets.US_ASCII), payload)

    private fun tlv(
        type: Int,
        value: ByteArray,
    ): ByteArray =
        byteArrayOf(
            (type ushr 8).toByte(),
            type.toByte(),
            (value.size ushr 8).toByte(),
            value.size.toByte(),
        ) + value
}
