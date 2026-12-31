package com.skeinlink.app

import com.skeinlink.core.transport.ConnectionState
import com.skeinlink.core.transport.TransportKind
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class HotspotStateHolderTest {
    @After
    fun reset() {
        HotspotStateHolder.set(HotspotStatus.Idle)
    }

    @Test
    fun `manual hotspot becomes active only after LAN connects`() {
        HotspotStateHolder.set(HotspotStatus.AwaitingConnection)

        HotspotStateHolder.onLanConnectionStateChanged(ConnectionState.CONNECTING, wifiTetheringActive = true)
        assertEquals(HotspotStatus.AwaitingConnection, HotspotStateHolder.status.value)

        HotspotStateHolder.onLanConnectionStateChanged(ConnectionState.CONNECTED, wifiTetheringActive = true)
        assertEquals(HotspotStatus.Active, HotspotStateHolder.status.value)
    }

    @Test
    fun `disconnect clears hotspot marker before a later regular LAN`() {
        HotspotStateHolder.set(HotspotStatus.Active)

        HotspotStateHolder.onLanConnectionStateChanged(ConnectionState.DISCONNECTED, wifiTetheringActive = false)

        assertEquals(HotspotStatus.Idle, HotspotStateHolder.status.value)
    }

    @Test
    fun `reopening settings while active does not mark later regular LAN as hotspot`() {
        HotspotStateHolder.set(HotspotStatus.Active)

        HotspotStateHolder.onSettingsOpening()
        HotspotStateHolder.onSettingsResult(error = null)
        assertEquals(HotspotStatus.Active, HotspotStateHolder.status.value)

        HotspotStateHolder.onLanConnectionStateChanged(ConnectionState.DISCONNECTED, wifiTetheringActive = false)
        HotspotStateHolder.onLanConnectionStateChanged(ConnectionState.CONNECTED, wifiTetheringActive = false)

        assertEquals(HotspotStatus.Idle, HotspotStateHolder.status.value)
    }

    @Test
    fun `regular Wi-Fi cancels an unfinished hotspot session`() {
        HotspotStateHolder.set(HotspotStatus.AwaitingConnection)

        HotspotStateHolder.onLanConnectionStateChanged(
            ConnectionState.CONNECTED,
            wifiTetheringActive = false,
        )

        assertEquals(HotspotStatus.Idle, HotspotStateHolder.status.value)
    }

    @Test
    fun `turning hotspot off clears the remote active marker`() {
        HotspotStateHolder.set(HotspotStatus.Active)

        HotspotStateHolder.onLanConnectionStateChanged(
            ConnectionState.CONNECTED,
            wifiTetheringActive = false,
        )

        assertEquals(HotspotStatus.Idle, HotspotStateHolder.status.value)
    }

    @Test
    fun `no shared Wi-Fi hint follows selected BLE transport`() {
        assertTrue(shouldShowHotspotHint(TransportKind.BLE, HotspotStatus.Idle, isDismissed = false))
        assertFalse(shouldShowHotspotHint(TransportKind.LAN, HotspotStatus.Idle, isDismissed = false))
        assertFalse(shouldShowHotspotHint(TransportKind.BLE, HotspotStatus.Active, isDismissed = false))
        assertFalse(shouldShowHotspotHint(TransportKind.BLE, HotspotStatus.Idle, isDismissed = true))
    }
}
