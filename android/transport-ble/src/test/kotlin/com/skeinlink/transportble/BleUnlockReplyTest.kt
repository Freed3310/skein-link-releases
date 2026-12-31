package com.skeinlink.transportble

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertNull
import org.junit.Test

class BleUnlockReplyTest {
    private val nonce = ByteArray(32) { it.toByte() }
    private val request = "SLUNLK1?".toByteArray() + nonce

    @Test
    fun onlyTrustedReadyPhoneConfirms() {
        assertArrayEquals("SLUNLK1!".toByteArray() + nonce, BleUnlockReply.create(request, true, true))
        assertArrayEquals("SLUNLK1-".toByteArray() + nonce, BleUnlockReply.create(request, true, false))
        assertNull(BleUnlockReply.create(request, false, true))
        assertNull(BleUnlockReply.create(request.copyOf(39), true, true))
        assertNull(BleUnlockReply.create(request.copyOf(41), true, true))
        assertNull(BleUnlockReply.create("SLUNLK1!".toByteArray() + nonce, true, true))
    }

    @Test
    fun presenceWorksWithScreenOffOnlyForStartedSecureTrustedPhone() {
        val probe = "SLUNLK2?".toByteArray() + nonce
        assertArrayEquals("SLUNLK2!".toByteArray() + nonce, BleUnlockReply.create(probe, true, false, true))
        assertArrayEquals("SLUNLK2-".toByteArray() + nonce, BleUnlockReply.create(probe, true, true, false))
        assertArrayEquals("SLUNLK1-".toByteArray() + nonce, BleUnlockReply.create(request, true, false, true))
        assertNull(BleUnlockReply.create(probe, false, false, true))
        assertNull(BleUnlockReply.create(probe.copyOf(39), true, false, true))
        assertNull(BleUnlockReply.create("SLUNLK2!".toByteArray() + nonce, true, false, true))
    }
}
