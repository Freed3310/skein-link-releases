package com.skeinlink.transportlan

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class LanLivenessPolicyTest {
    @Test
    fun `interactive silent peer times out after fifteen monitored seconds`() {
        val policy = LanLivenessPolicy(0)
        for (now in 0L..10_000L step 5_000L) assertNull(policy.check(now))
        assertEquals(15_000L, policy.check(15_000))
    }

    @Test
    fun `five second heartbeats keep interactive connection alive`() {
        val policy = LanLivenessPolicy(0)
        for (now in 0L..120_000L step 5_000L) {
            assertNull(policy.check(now, lastIncoming = now))
        }
    }

    @Test
    fun `screen off silence is not a dead connection`() {
        val policy = LanLivenessPolicy(0)
        assertNull(policy.check(0))
        for (now in 5_000L..600_000L step 5_000L) {
            assertNull(policy.check(now, interactive = false))
        }
    }

    @Test
    fun `Doze suppresses watchdog even before screen state catches up`() {
        val policy = LanLivenessPolicy(0)
        assertNull(policy.check(0))
        for (now in 5_000L..600_000L step 5_000L) {
            assertNull(policy.check(now, idle = true))
        }
    }

    @Test
    fun `wake grants fresh window then still detects a dead peer`() {
        val policy = LanLivenessPolicy(0)
        assertNull(policy.check(0, interactive = false))
        for (now in 600_000L..610_000L step 5_000L) assertNull(policy.check(now))
        assertEquals(15_000L, policy.check(615_000))
    }

    @Test
    fun `heartbeat received after waking extends liveness`() {
        val policy = LanLivenessPolicy(0)
        assertNull(policy.check(0, idle = true))
        assertNull(policy.check(600_000))
        for (now in 605_000L..615_000L step 5_000L) {
            assertNull(policy.check(now, lastIncoming = 605_000))
        }
        assertEquals(15_000L, policy.check(620_000, lastIncoming = 605_000))
    }

    @Test
    fun `suspended scheduler cannot expire connection before reader resumes`() {
        val policy = LanLivenessPolicy(0)
        assertNull(policy.check(0))
        assertNull(policy.check(5_000))
        for (now in 600_000L..610_000L step 5_000L) assertNull(policy.check(now))
        assertEquals(15_000L, policy.check(615_000))
    }

    @Test
    fun `normal scheduler jitter does not reset deadline`() {
        val policy = LanLivenessPolicy(0)
        assertNull(policy.check(0))
        assertNull(policy.check(7_000))
        assertNull(policy.check(14_000))
        assertEquals(21_000L, policy.check(21_000))
    }

    @Test
    fun `unused LAN gets fresh window when router selects it again`() {
        val policy = LanLivenessPolicy(0)
        assertNull(policy.check(0))
        for (now in 5_000L..30_000L step 5_000L) {
            assertNull(policy.check(now, expectsTraffic = false))
        }
        for (now in 35_000L..45_000L step 5_000L) assertNull(policy.check(now))
        assertEquals(15_000L, policy.check(50_000))
    }

    @Test
    fun `fallback traffic cannot discard a newly connected or recent LAN session`() {
        for (age in listOf(0L, 2_000L, 9_999L)) {
            assertFalse(LanLivenessPolicy.fallbackCanSupersedeLan(100_000, 100_000 - age))
        }
    }

    @Test
    fun `fallback traffic can discard LAN after ten seconds of silence`() {
        assertTrue(LanLivenessPolicy.fallbackCanSupersedeLan(100_000, 90_000))
        assertTrue(LanLivenessPolicy.fallbackCanSupersedeLan(100_000, 80_000))
    }

    @Test
    fun `repeated fallback packets preserve five second LAN heartbeats`() {
        for (now in 100_000L..160_000L step 100L) {
            val heartbeat = now / 5_000L * 5_000L
            assertFalse(LanLivenessPolicy.fallbackCanSupersedeLan(now, heartbeat))
        }
    }

    private fun LanLivenessPolicy.check(
        now: Long,
        lastIncoming: Long = 0,
        expectsTraffic: Boolean = true,
        interactive: Boolean = true,
        idle: Boolean = false,
    ): Long? = timedOutSilenceMillis(now, lastIncoming, expectsTraffic, interactive, idle)
}
