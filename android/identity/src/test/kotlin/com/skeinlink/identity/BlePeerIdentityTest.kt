package com.skeinlink.identity

import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test

class BlePeerIdentityTest {
    private val first = ByteArray(32) { 1 }
    private val replacement = ByteArray(32) { 2 }

    @Test
    fun `first key enrolls and the same key matches`() {
        assertEquals(BlePeerIdentityDecision.ENROLL, decideBlePeerIdentity(null, first))
        assertEquals(BlePeerIdentityDecision.MATCH, decideBlePeerIdentity(first, first.copyOf()))
    }

    @Test
    fun `replacement key is rejected`() {
        assertEquals(BlePeerIdentityDecision.REJECT, decideBlePeerIdentity(first, replacement))
    }

    @Test
    fun `invalid key lengths are rejected`() {
        assertThrows(IllegalArgumentException::class.java) {
            decideBlePeerIdentity(null, ByteArray(31))
        }
        assertThrows(IllegalArgumentException::class.java) {
            decideBlePeerIdentity(ByteArray(31), first)
        }
    }
}
