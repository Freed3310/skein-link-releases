package com.skeinlink.app

import com.skeinlink.core.protocol.TransportPriority
import org.junit.Assert.assertEquals
import org.junit.Test

class TransportReorderTest {
    private val order =
        listOf(TransportPriority.USB, TransportPriority.LAN, TransportPriority.BLE)

    private val bounds =
        mapOf(
            TransportPriority.USB to 0f..90f,
            TransportPriority.LAN to 110f..190f,
            TransportPriority.BLE to 210f..290f,
        )

    @Test
    fun `moves the dragged row to the row under the pointer`() {
        assertEquals(
            listOf(TransportPriority.LAN, TransportPriority.USB, TransportPriority.BLE),
            reorderedBy(order, TransportPriority.USB, pointerY = 150f, bounds = bounds),
        )
    }

    @Test
    fun `moves a row upwards`() {
        assertEquals(
            listOf(TransportPriority.LAN, TransportPriority.USB, TransportPriority.BLE),
            reorderedBy(order, TransportPriority.LAN, pointerY = 45f, bounds = bounds),
        )
    }

    @Test
    fun `moves a row downwards`() {
        assertEquals(
            listOf(TransportPriority.LAN, TransportPriority.BLE, TransportPriority.USB),
            reorderedBy(order, TransportPriority.USB, pointerY = 250f, bounds = bounds),
        )
    }

    @Test
    fun `keeps the order while the pointer stays on the dragged row`() {
        assertEquals(order, reorderedBy(order, TransportPriority.USB, pointerY = 45f, bounds = bounds))
    }

    @Test
    fun `keeps the order when the pointer leaves the list`() {
        assertEquals(order, reorderedBy(order, TransportPriority.USB, pointerY = 900f, bounds = bounds))
    }

    @Test
    fun `ignores a row that is not in the order`() {
        assertEquals(order, reorderedBy(order, "carrier-pigeon", pointerY = 150f, bounds = bounds))
    }

    @Test
    fun `a motionless finger settles after one move`() {
        val once = reorderedBy(order, TransportPriority.USB, pointerY = 150f, bounds = bounds)
        val boundsAfterSwap =
            mapOf(
                TransportPriority.LAN to 0f..90f,
                TransportPriority.USB to 110f..190f,
                TransportPriority.BLE to 210f..290f,
            )
        assertEquals(once, reorderedBy(once, TransportPriority.USB, pointerY = 150f, bounds = boundsAfterSwap))
    }
}
