package com.skeinlink.app

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class EmvPanReaderTest {
    @Test
    fun readsPanFromAflRecordWithoutReturningOtherCardData() {
        val commands = mutableListOf<ByteArray>()
        val responses =
            listOf(
                hex("6F10A50EBF0C0B61094F07A00000000310109000"),
                hex("6F0AA5089F38039F66049000"),
                hex("77069404100102009000"),
                hex("70035F20009000"),
                hex("700A5A0841111111111111119000"),
            )
        var next = 0

        val result =
            EmvPanReader.read { command ->
                commands.add(command)
                responses[next++]
            }

        assertEquals(EmvPanReader.Result.Number("4111111111111111"), result)
        assertEquals(5, commands.size)
        assertEquals("00B2021400", commands.last().toHex())
        assertTrue(commands.none { it.toHex().startsWith("80AE") })
    }

    @Test
    fun doesNotTreatAnUnsupportedCardAsAPaymentCard() {
        assertEquals(
            EmvPanReader.Result.NotPaymentCard,
            EmvPanReader.read { hex("6A82") },
        )
    }

    @Test
    fun extractsOnlyPanPartOfTrackTwo() {
        val responses =
            listOf(
                hex("6F10A50EBF0C0B61094F07A00000000310109000"),
                hex("6F0C570A4111111111111111D2519000"),
            )
        var next = 0
        assertEquals(
            EmvPanReader.Result.Number("4111111111111111"),
            EmvPanReader.read { responses[next++] },
        )
    }

    @Test
    fun returnsUnavailableWhenPaymentCardDoesNotExposePan() {
        val responses =
            listOf(
                hex("6F10A50EBF0C0B61094F07A00000000310109000"),
                hex("6F00 9000"),
                hex("6A82"),
            )
        var next = 0
        assertEquals(EmvPanReader.Result.NumberUnavailable, EmvPanReader.read { responses[next++] })
    }

    @Test
    fun rejectsMalformedOrInvalidPan() {
        val responses =
            listOf(
                hex("6F10A50EBF0C0B61094F07A00000000310109000"),
                hex("6F0A5A0841111111111111129000"),
                hex("6A82"),
            )
        var next = 0
        assertEquals(EmvPanReader.Result.NumberUnavailable, EmvPanReader.read { responses[next++] })
    }

    private fun hex(value: String): ByteArray =
        value
            .replace(" ", "")
            .chunked(2)
            .map { it.toInt(16).toByte() }
            .toByteArray()

    private fun ByteArray.toHex(): String = joinToString("") { "%02X".format(it.toInt() and 0xFF) }
}
