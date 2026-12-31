package com.skeinlink.core.pairing

import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class PeerPlatformTest {
    private val sampleFingerprint = (0 until 32).joinToString(":") { "%02x".format(it) }
    private val sampleNonce = (32 until 64).joinToString(":") { "%02x".format(it) }

    @Test
    fun `resolves desktop platform from explicit hint then deviceId prefix then fallback`() {
        assertEquals(DeviceType.WINDOWS, resolveDesktopDeviceType(peerPlatform = "windows", deviceId = "mac-1"))
        assertEquals(DeviceType.WINDOWS, resolveDesktopDeviceType(peerPlatform = "PC", deviceId = "mac-1"))
        assertEquals(DeviceType.MAC, resolveDesktopDeviceType(peerPlatform = "mac", deviceId = "win-1"))
        assertEquals(DeviceType.WINDOWS, resolveDesktopDeviceType(peerPlatform = null, deviceId = "win-abc"))
        assertEquals(DeviceType.MAC, resolveDesktopDeviceType(peerPlatform = null, deviceId = "mac-abc"))
        assertEquals(DeviceType.WINDOWS, resolveDesktopDeviceType(null, "custom-1", fallback = DeviceType.WINDOWS))
        assertEquals(DeviceType.MAC, resolveDesktopDeviceType(null, "custom-1", fallback = DeviceType.ANDROID))
        assertEquals("PC", DeviceType.WINDOWS.desktopShortLabel())
        assertEquals("Mac", DeviceType.MAC.desktopShortLabel())
    }

    @Test
    fun `PairingPayload and PairingRegistry support windows peer platform`() {
        val payload =
            PairingPayload(
                protocolVersion = CURRENT_PAIRING_PROTOCOL_VERSION,
                macDeviceId = "win-test-1",
                macName = "Desktop PC",
                macHost = "192.168.0.10",
                macPort = 57996,
                macCertFingerprint = sampleFingerprint,
                pairingNonce = sampleNonce,
                expiresAt = 1_700_000_000_000L,
                peerPlatform = "windows",
            )
        val decoded = PairingPayloadCodec.decode(PairingPayloadCodec.encode(payload))
        assertEquals("windows", decoded.peerPlatform)
        val device = decoded.toDeviceInfo(pairedAt = 1L, lastSeen = 2L)
        assertEquals(DeviceType.WINDOWS, device.deviceType)

        val macDevice = device.copy(id = "mac-test-1", deviceType = DeviceType.MAC)
        val registry = PairingRegistry().addConfirmed(macDevice, null).addConfirmed(device, null)
        assertEquals(DeviceType.WINDOWS, registry.activeMac?.device?.deviceType)

        val updated = registry.updateDeviceType("mac-test-1", 1L, DeviceType.WINDOWS)
        assertEquals(
            DeviceType.WINDOWS,
            updated.macs
                .first { it.device.id == "mac-test-1" }
                .device.deviceType,
        )
    }

    @Test
    fun `PeerStatus round-trips optional peerPlatform`() {
        val without = Message.PeerStatus(batteryLevel = 80, timestamp = 1L)
        val decodedWithout = MessageCodec.decode(MessageCodec.encode(without)) as Message.PeerStatus
        assertNull(decodedWithout.peerPlatform)

        val withWin = Message.PeerStatus(batteryLevel = 80, timestamp = 1L, peerPlatform = "windows")
        val decodedWin = MessageCodec.decode(MessageCodec.encode(withWin)) as Message.PeerStatus
        assertEquals("windows", decodedWin.peerPlatform)
    }
}
