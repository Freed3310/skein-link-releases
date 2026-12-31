package com.skeinlink.app

import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.DeviceType
import com.skeinlink.core.pairing.PairingRegistry
import com.skeinlink.core.pairing.SavedMac
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ConnectedMacsForgetVisibilityTest {
    private fun savedMac(
        id: String,
        name: String,
        revision: Long = 1L,
    ): SavedMac =
        SavedMac(
            device =
                DeviceInfo(
                    id = id,
                    name = name,
                    deviceType = DeviceType.MAC,
                    host = "192.168.0.10",
                    port = 57996,
                    tlsFingerprint = "fp-$id",
                    pairedAt = 1_000L,
                    lastSeen = 2_000L,
                    isReachable = true,
                ),
            trustRevision = revision,
        )

    @Test
    fun `empty registry hides forget action`() {
        assertFalse(shouldShowConnectedMacForgetAction(PairingRegistry()))
    }

    @Test
    fun `single active computer hides forget action`() {
        val mac = savedMac("mac-1", "MacBook Pro")
        val registry = PairingRegistry(macs = listOf(mac), activeMacId = mac.device.id, selectionRevision = 1L)
        assertFalse(shouldShowConnectedMacForgetAction(registry))
    }

    @Test
    fun `single saved computer without active selection keeps forget action`() {
        val mac = savedMac("mac-1", "MacBook Pro")
        val registry = PairingRegistry(macs = listOf(mac), activeMacId = null, selectionRevision = 1L)
        assertTrue(shouldShowConnectedMacForgetAction(registry))
    }

    @Test
    fun `two computers show forget action on rows`() {
        val mac1 = savedMac("mac-1", "MacBook Pro", revision = 1L)
        val mac2 = savedMac("mac-2", "DESKTOP", revision = 2L)
        val registry = PairingRegistry(macs = listOf(mac1, mac2), activeMacId = mac1.device.id, selectionRevision = 2L)
        assertTrue(shouldShowConnectedMacForgetAction(registry))
    }

    @Test
    fun `three computers show forget action on rows`() {
        val mac1 = savedMac("mac-1", "MacBook Pro", revision = 1L)
        val mac2 = savedMac("mac-2", "DESKTOP", revision = 2L)
        val mac3 = savedMac("mac-3", "Mac Mini", revision = 3L)
        val registry =
            PairingRegistry(
                macs = listOf(mac1, mac2, mac3),
                activeMacId = mac2.device.id,
                selectionRevision = 3L,
            )
        assertTrue(shouldShowConnectedMacForgetAction(registry))
    }

    @Test
    fun `forgetting one of two computers hides forget action on remaining active computer`() {
        val mac1 = savedMac("mac-1", "MacBook Pro", revision = 1L)
        val mac2 = savedMac("mac-2", "DESKTOP", revision = 2L)
        val before = PairingRegistry(macs = listOf(mac1, mac2), activeMacId = mac1.device.id, selectionRevision = 2L)
        assertTrue(shouldShowConnectedMacForgetAction(before))

        val after = before.forget(mac2.device.id)
        assertFalse(shouldShowConnectedMacForgetAction(after))
    }
}
