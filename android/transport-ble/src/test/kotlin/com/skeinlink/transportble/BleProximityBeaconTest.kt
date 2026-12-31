package com.skeinlink.transportble

import com.skeinlink.core.pairing.DeviceType
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Test

class BleProximityBeaconTest {
    @Test
    fun onlyExactLeaseCommandsAreConsumed() {
        assertEquals(ProximityRequest.START, proximityRequest("SLRSSI1+".toByteArray()))
        assertEquals(ProximityRequest.STOP, proximityRequest("SLRSSI1-".toByteArray()))
        assertNull(proximityRequest("SLRSSI1?".toByteArray()))
        assertNull(proximityRequest("SLRSSI1+extra".toByteArray()))
        assertNull(proximityRequest(byteArrayOf()))
    }

    @Test
    fun onlyExactBurstCommandEnablesFastAdvertising() {
        assertEquals(ProximityRequest.BURST, proximityRequest("SLRSSI2+".toByteArray()))
        assertNull(proximityRequest("SLRSSI2-".toByteArray()))
        assertNull(proximityRequest("SLRSSI2+extra".toByteArray()))
    }

    @Test
    fun windowsTagMatchesWindowsVectorAndChangesOnReconnect() {
        val hash = ByteArray(32) { it.toByte() }
        val tag = proximityUuid(DeviceType.WINDOWS, hash)
        assertEquals("f15e44b9-5c06-6786-f22d-658513e97eea", tag.toString())
        hash[0] = 1
        assertNotEquals(tag, proximityUuid(DeviceType.WINDOWS, hash))
        assertNull(proximityUuid(DeviceType.MAC, hash))
        assertNull(proximityUuid(null, hash))
    }
}
