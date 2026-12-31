package com.skeinlink.transportble

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class BleDescriptorReadTest {
    @Test
    fun `null and empty CCCD values default to notifications disabled`() {
        assertArrayEquals(byteArrayOf(0x00, 0x00), cccdReadSlice(null, 0))
        assertArrayEquals(byteArrayOf(0x00, 0x00), cccdReadSlice(byteArrayOf(), 0))
    }

    @Test
    fun `valid offsets return expected CCCD slice`() {
        val enabled = byteArrayOf(0x01, 0x00)
        assertArrayEquals(byteArrayOf(0x01, 0x00), cccdReadSlice(enabled, 0))
        assertArrayEquals(byteArrayOf(0x00), cccdReadSlice(enabled, 1))
        assertArrayEquals(byteArrayOf(), cccdReadSlice(enabled, 2))
    }

    @Test
    fun `invalid offsets return null`() {
        val enabled = byteArrayOf(0x01, 0x00)
        assertNull(cccdReadSlice(enabled, -1))
        assertNull(cccdReadSlice(enabled, 3))
    }

    @Test
    fun `adopts restored central only when idle and ready on CONTROL write`() {
        val control = GattProfile.CONTROL_CHARACTERISTIC_UUID.toString()
        val clipboard = GattProfile.CLIPBOARD_CHARACTERISTIC_UUID.toString()
        val notifyPush = GattProfile.NOTIFY_PUSH_CHARACTERISTIC_UUID.toString()

        assertTrue(
            shouldAdoptRestoredBleCentral(
                shouldRun = true,
                serviceReady = true,
                activeDeviceAddress = null,
                characteristicId = control,
            ),
        )
        assertFalse(
            shouldAdoptRestoredBleCentral(
                shouldRun = true,
                serviceReady = true,
                activeDeviceAddress = "AA:BB:CC:DD:EE:FF",
                characteristicId = control,
            ),
        )
        assertFalse(
            shouldAdoptRestoredBleCentral(
                shouldRun = true,
                serviceReady = true,
                activeDeviceAddress = null,
                characteristicId = clipboard,
            ),
        )
        assertFalse(
            shouldAdoptRestoredBleCentral(
                shouldRun = true,
                serviceReady = true,
                activeDeviceAddress = null,
                characteristicId = notifyPush,
            ),
        )
        assertFalse(
            shouldAdoptRestoredBleCentral(
                shouldRun = true,
                serviceReady = false,
                activeDeviceAddress = null,
                characteristicId = control,
            ),
        )
        assertFalse(
            shouldAdoptRestoredBleCentral(
                shouldRun = false,
                serviceReady = true,
                activeDeviceAddress = null,
                characteristicId = control,
            ),
        )
    }
}
