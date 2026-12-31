package com.skeinlink.core.protocol

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Test

class TransportPriorityTest {
    @Test
    fun `normalize drops unknown ids and duplicates`() {
        assertEquals(
            listOf("ble", "lan", "cloud", "usb"),
            TransportPriority.normalize(listOf("ble", "nope", "ble", "lan")),
        )
    }

    @Test
    fun `normalize appends missing transports instead of dropping them`() {
        assertEquals(
            listOf("lan", "cloud", "usb", "ble"),
            TransportPriority.normalize(listOf("lan", "usb", "ble")),
        )
        assertEquals(TransportPriority.DEFAULT, TransportPriority.normalize(emptyList()))
    }

    @Test
    fun `auto hotspot is no longer part of transport priority`() {
        assertFalse(TransportPriority.asksAboutAutoHotspot(TransportPriority.DEFAULT))
        assertFalse(TransportPriority.asksAboutAutoHotspot(listOf("hotspot", "lan", "usb", "ble")))
    }

    @Test
    fun `legacy preference migrates to an order`() {
        assertEquals(TransportPriority.DEFAULT, TransportPriority.fromLegacyPreference("LAN_PREFERRED"))
        assertEquals(TransportPriority.DEFAULT, TransportPriority.fromLegacyPreference(null))
        assertEquals(
            listOf("ble", "lan", "cloud", "usb"),
            TransportPriority.fromLegacyPreference("BLUETOOTH_ONLY"),
        )
    }

    @Test
    fun `default migration replaces only an untouched legacy order`() {
        assertEquals(TransportPriority.DEFAULT, TransportPriority.migrateDefault(TransportPriority.LEGACY_DEFAULT))

        val chosen =
            listOf(
                TransportPriority.BLE,
                TransportPriority.LAN,
                TransportPriority.USB,
                TransportPriority.HOTSPOT,
                TransportPriority.CLOUD,
            )
        assertEquals(
            listOf(TransportPriority.BLE, TransportPriority.LAN, TransportPriority.CLOUD, TransportPriority.USB),
            TransportPriority.migrateDefault(chosen),
        )
    }

    @Test
    fun `visible order collapses LAN and cloud and hides hotspot`() {
        assertEquals(
            listOf(TransportPriority.USB, TransportPriority.LAN, TransportPriority.BLE),
            TransportPriority.visibleOrder(
                listOf(
                    TransportPriority.USB,
                    TransportPriority.LAN,
                    TransportPriority.BLE,
                    TransportPriority.HOTSPOT,
                    TransportPriority.CLOUD,
                ),
            ),
        )
    }

    @Test
    fun `migrateDefault cannot tell a deliberate legacy order apart and so runs once`() {
        assertEquals(TransportPriority.DEFAULT, TransportPriority.migrateDefault(TransportPriority.LEGACY_DEFAULT))
    }
}
