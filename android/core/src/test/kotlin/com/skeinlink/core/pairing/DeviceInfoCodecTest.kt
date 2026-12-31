package com.skeinlink.core.pairing

import kotlinx.serialization.SerializationException
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test

class DeviceInfoCodecTest {
    private val sample =
        DeviceInfo(
            id = "mac-1",
            name = "MacBook Pro",
            deviceType = DeviceType.MAC,
            host = "192.168.1.42",
            port = 53100,
            tlsFingerprint = "AA:BB:CC",
            pairedAt = 0,
            lastSeen = 0,
            isReachable = true,
        )

    @Test
    fun `round-trips a DeviceInfo through CBOR`() {
        val decoded = DeviceInfoCodec.decode(DeviceInfoCodec.encode(sample))

        assertEquals(sample, decoded)
    }

    @Test
    fun `rejects garbage bytes instead of crashing`() {
        assertThrows(SerializationException::class.java) {
            DeviceInfoCodec.decode(byteArrayOf(1, 2, 3, 4, 5))
        }
    }
}
