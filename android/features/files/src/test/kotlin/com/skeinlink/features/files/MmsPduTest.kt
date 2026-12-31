package com.skeinlink.features.files

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class MmsPduTest {
    @Test
    fun `header block follows the spec order`() {
        val pdu = MmsPdu.sendRequest("T1", "+15551234567", "hi", attachment = null)

        assertEquals(0x8C.toByte(), pdu[0])
        assertEquals(0x80.toByte(), pdu[1])
        assertEquals(0x98.toByte(), pdu[2])
        assertArrayEquals("T1".toByteArray() + 0, pdu.copyOfRange(3, 6))
        assertEquals(0x8D.toByte(), pdu[6])
        assertEquals(0x92.toByte(), pdu[7])
    }

    @Test
    fun `sender is left to the carrier via the insert-address token`() {
        val pdu = MmsPdu.sendRequest("T1", "+15551234567", "hi", attachment = null)
        val from = pdu.fromHeaderIndex()

        assertEquals(0x89.toByte(), pdu[from])
        assertEquals(1.toByte(), pdu[from + 1])
        assertEquals(0x81.toByte(), pdu[from + 2])
    }

    @Test
    fun `recipient carries the PLMN type required for a phone number`() {
        val pdu = MmsPdu.sendRequest("T1", "+15551234567", "hi", attachment = null)

        assertTrue(String(pdu, Charsets.ISO_8859_1).contains("+15551234567/TYPE=PLMN"))
    }

    @Test
    fun `a text-only message carries smil and text parts`() {
        val pdu = MmsPdu.sendRequest("T1", "+15551234567", "hi", attachment = null)
        val contentType = pdu.contentTypeIndex()

        val partCount = pdu[contentType + 1 + pdu[contentType + 1] + 1]
        assertEquals(2.toByte(), partCount)
    }

    @Test
    fun `an attachment adds a second part and keeps its bytes intact`() {
        val bytes = byteArrayOf(1, 2, 3, 4, 5)
        val pdu =
            MmsPdu.sendRequest(
                "T1",
                "+15551234567",
                "look",
                MmsAttachment("shot.jpg", "image/jpeg", bytes),
            )
        val contentType = pdu.contentTypeIndex()
        val partCount = pdu[contentType + 1 + pdu[contentType + 1] + 1]

        assertEquals(3.toByte(), partCount)
        assertTrue(String(pdu, Charsets.ISO_8859_1).contains("image/jpeg"))
        assertTrue(String(pdu, Charsets.ISO_8859_1).contains("application/smil"))
        assertTrue(String(pdu, Charsets.ISO_8859_1).contains("shot.jpg"))
        assertTrue(pdu.toList().windowed(bytes.size).any { it == bytes.toList() })
        assertTrue("Content-ID must use the WSP 0xC0 header token", pdu.contains(0xC0.toByte()))
        assertTrue("0xCE is Content-Location, not Content-ID", !pdu.contains(0xCE.toByte()))
        assertTrue(
            "Content-ID value must be a quoted-string",
            pdu.toList().windowed(2).any { it == listOf(0xC0.toByte(), 0x22.toByte()) },
        )
        assertTrue(
            "each media part must carry its name inside Content-Type",
            pdu.toList().windowed(2).any { it == listOf(0x85.toByte(), 's'.code.toByte()) },
        )
    }

    @Test
    fun `recipient uses the encoded-string layout emitted by AOSP`() {
        val pdu = MmsPdu.sendRequest("T1", "+15551234567", "hi", attachment = null)
        val to = pdu.recipientHeaderIndex()

        assertEquals(0x97.toByte(), pdu[to])
        assertTrue(pdu[to + 1].toInt() in 1..30)
        assertEquals(0xEA.toByte(), pdu[to + 2])
    }

    @Test
    fun `a long part length switches from short length to uintvar`() {
        val big = ByteArray(500) { 7 }
        val pdu =
            MmsPdu.sendRequest(
                "T1",
                "+15551234567",
                "x",
                MmsAttachment("big.bin", "application/octet-stream", big),
            )

        val marker = pdu.toList().windowed(2).indexOfFirst { it == listOf(0x83.toByte(), 0x74.toByte()) }
        assertTrue("длина 500 должна кодироваться как uintvar 0x83 0x74", marker >= 0)
    }

    private fun ByteArray.fromHeaderIndex(): Int {
        var cursor = 3
        while (this[cursor] != 0.toByte()) cursor += 1
        cursor += 1
        check(this[cursor] == 0x8D.toByte()) { "MMS version must follow transaction-id" }
        cursor += 2
        check(this[cursor] == 0x85.toByte()) { "Date must follow MMS version" }
        val dateValueLength = this[cursor + 1].toUByte().toInt()
        return cursor + 2 + dateValueLength
    }

    private fun ByteArray.recipientHeaderIndex(): Int {
        val from = fromHeaderIndex()
        check(this[from] == 0x89.toByte()) { "From must follow Date" }
        val fromValueLength = this[from + 1].toUByte().toInt()
        return from + 2 + fromValueLength
    }

    private fun ByteArray.contentTypeIndex(): Int =
        toList().windowed(3).indexOfFirst {
            it == listOf(0x90.toByte(), 0x81.toByte(), 0x84.toByte())
        } + 2
}
