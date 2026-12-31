package com.skeinlink.app

import com.skeinlink.core.protocol.TransportPriority
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class TransportPriorityLoadTest {
    private val legacyDefault = TransportPriority.LEGACY_DEFAULT

    @Test
    fun `first load migrates an untouched legacy order and records that it did`() {
        val decision =
            TransportPriorityStore.resolveOnLoad(
                legacyDefault,
                alreadyMigrated = false,
                legacyPreference = null,
            )
        assertEquals(TransportPriority.DEFAULT, decision.order)
        assertTrue("перенос обязан быть записан, иначе повторится", decision.persist)
    }

    @Test
    fun `a legacy-looking order is left alone once the migration is recorded`() {
        val decision =
            TransportPriorityStore.resolveOnLoad(
                legacyDefault,
                alreadyMigrated = true,
                legacyPreference = null,
            )
        assertEquals(
            listOf(TransportPriority.LAN, TransportPriority.CLOUD, TransportPriority.USB, TransportPriority.BLE),
            decision.order,
        )
        assertFalse(decision.persist)
    }

    @Test
    fun `dragging LAN to the top survives a service restart`() {
        val afterDrag =
            listOf(TransportPriority.LAN, TransportPriority.USB, TransportPriority.BLE, TransportPriority.HOTSPOT)
        val decision = TransportPriorityStore.resolveOnLoad(afterDrag, alreadyMigrated = true, legacyPreference = null)
        assertEquals(
            listOf(TransportPriority.LAN, TransportPriority.CLOUD, TransportPriority.USB, TransportPriority.BLE),
            decision.order,
        )
    }

    @Test
    fun `a fresh install takes the current default`() {
        val decision = TransportPriorityStore.resolveOnLoad(null, alreadyMigrated = false, legacyPreference = null)
        assertEquals(TransportPriority.DEFAULT, decision.order)
        assertTrue(decision.persist)
    }

    @Test
    fun `a fresh install keeps the legacy bluetooth-only choice`() {
        val decision =
            TransportPriorityStore.resolveOnLoad(
                null,
                alreadyMigrated = false,
                legacyPreference = "bluetoothOnly",
            )
        assertEquals(TransportPriority.BLE, decision.order.first())
    }

    @Test
    fun `BLE first preserves fallback transports in priority order`() {
        val raw = listOf(TransportPriority.BLE, TransportPriority.USB, TransportPriority.LAN)
        assertEquals(
            listOf(TransportPriority.BLE, TransportPriority.USB, TransportPriority.LAN, TransportPriority.CLOUD),
            TransportPriority.normalize(raw),
        )
        assertEquals(
            listOf(TransportPriority.BLE, TransportPriority.USB, TransportPriority.LAN),
            TransportPriority.visibleOrder(raw),
        )
    }
}
