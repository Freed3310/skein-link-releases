package com.skeinlink.core.transport

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class UsbAccessoryProtocolTest {
    @Test
    fun `identifying strings are nul terminated ascii`() {
        assertArrayEquals(
            byteArrayOf('a'.code.toByte(), 'b'.code.toByte(), 0),
            UsbAccessoryProtocol.stringPayload("ab"),
        )
        assertEquals(0.toByte(), UsbAccessoryProtocol.stringPayload(UsbAccessoryProtocol.MODEL).last())
    }

    @Test
    fun `host sends all six strings in the order the spec requires`() {
        assertEquals(
            listOf(0, 1, 2, 3, 4, 5),
            UsbAccessoryProtocol.IDENTIFYING_STRINGS.map { it.first },
        )
        assertEquals(
            UsbAccessoryProtocol.MANUFACTURER,
            UsbAccessoryProtocol.IDENTIFYING_STRINGS.first().second,
        )
    }

    @Test
    fun `accessory mode is recognised with and without adb`() {
        assertTrue(UsbAccessoryProtocol.isAccessoryMode(0x18D1, 0x2D00))
        assertTrue(UsbAccessoryProtocol.isAccessoryMode(0x18D1, 0x2D01))
    }

    @Test
    fun `a device still in normal mode is not accessory mode`() {
        assertFalse(UsbAccessoryProtocol.isAccessoryMode(0x04E8, 0x6860))
        assertFalse(UsbAccessoryProtocol.isAccessoryMode(0x18D1, 0x4EE7))
    }

    @Test
    fun `protocol version zero means accessory mode is unsupported`() {
        assertFalse(UsbAccessoryProtocol.supportsAccessoryMode(0))
        assertTrue(UsbAccessoryProtocol.supportsAccessoryMode(1))
        assertTrue(UsbAccessoryProtocol.supportsAccessoryMode(2))
    }
}
