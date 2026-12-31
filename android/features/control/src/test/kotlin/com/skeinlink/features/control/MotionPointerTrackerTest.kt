package com.skeinlink.features.control

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.math.PI
import kotlin.math.cos
import kotlin.math.sin

class MotionPointerTrackerTest {
    @Test
    fun `first orientation and stationary samples never move the pointer`() {
        val tracker = MotionPointerTracker()
        for (index in 0..50) assertNull(tracker.update(turn(2, 1.3), index * FRAME, 0))
    }

    @Test
    fun `remote aim follows yaw and pitch from any initial heading and tilt`() {
        for (heading in listOf(-2.7, 0.0, 1.8)) {
            for (tilt in listOf(-PI / 3, 0.0, PI / 3)) {
                val yaw = aimSweep(heading, tilt, yawStep = 0.004)
                assertTrue(yaw.x < -100)
                assertEquals(0, yaw.y)
                val pitch = aimSweep(heading, tilt, pitchStep = 0.004)
                assertTrue(pitch.y < -100)
                assertEquals(0, pitch.x)
            }
        }
    }

    @Test
    fun `rolling the wrist around the top edge never moves the cursor`() {
        for (tilt in listOf(-PI / 3, 0.0, PI / 3)) {
            val roll = aimSweep(1.2, tilt, rollStep = 0.02)
            assertEquals(PointerDelta(0, 0), roll)
            val yaw = aimSweep(1.2, tilt, rollStep = 0.02, yawStep = 0.004)
            assertTrue(yaw.x < -100)
            assertEquals(0, yaw.y)
        }
    }

    @Test
    fun `physical top edge direction is independent of display rotation`() {
        for (screen in 0..3) {
            val pitch = aimSweep(0.5, 0.4, pitchStep = 0.004, screen = screen)
            assertTrue(pitch.y < -100)
            assertEquals(0, pitch.x)
        }
    }

    @Test
    fun `crossing azimuth boundary preserves a short continuous movement`() {
        val yaw = aimSweep(PI - 0.08, 0.6, yawStep = 0.004)
        assertTrue(yaw.x in -240..-100)
        assertEquals(0, yaw.y)
    }

    @Test
    fun `vertical aim and return rebase without a cursor jump`() {
        val tracker = MotionPointerTracker()
        tracker.update(identity, 0, 0)
        assertNull(tracker.update(turn(0, PI / 2), FRAME, 0))
        assertNull(tracker.update(turn(2, 1.8), FRAME * 2, 0))
        assertNull(tracker.update(turn(2, 1.8), FRAME * 3, 0))
    }

    @Test
    fun `subpixel motion accumulates rather than vanishing with integer commands`() {
        val tracker = MotionPointerTracker()
        var total = 0
        for (index in 0..100) {
            total += tracker.update(turn(2, index * 0.0004), index * 10_000_000L, 0)?.x ?: 0
        }
        assertTrue(total < -20)
        assertTrue(total >= -48)
    }

    @Test
    fun `small stationary sensor jitter stays inside the dead zone`() {
        val tracker = MotionPointerTracker()
        for (index in 0..100) assertNull(tracker.update(turn(2, (index % 2) * 0.00002), index * FRAME, 0))
    }

    @Test
    fun `one millisecond samples never flood the transport`() {
        val tracker = MotionPointerTracker()
        val sends = (0..100).count { tracker.update(turn(2, it * 0.0001), it * 1_000_000L, 0) != null }
        assertTrue(sends in 1..6)
    }

    @Test
    fun `restart long gap and display rotation rebase without a jump`() {
        val tracker = MotionPointerTracker()
        tracker.update(identity, 0, 0)
        assertNull(tracker.update(turn(2, 2.0), 1_000_000_000L, 0))
        assertNull(tracker.update(turn(2, 2.0), 1_020_000_000L, 1))
        tracker.reset()
        assertNull(tracker.update(turn(2, -2.0), 1_040_000_000L, 1))
        assertNull(tracker.update(turn(2, -2.0), 1_060_000_000L, 1))
    }

    @Test
    fun `quaternion hemisphere changes do not reverse movement or jump`() {
        val tracker = MotionPointerTracker()
        for (index in 0..20) {
            val q = turn(2, index * 0.004)
            val signed = if (index % 2 == 0) q else PointerQuaternion(-q.w, -q.x, -q.y, -q.z)
            val delta = tracker.update(signed, index * FRAME, 0)
            if (delta != null) {
                assertTrue(delta.x in -10..0)
                assertEquals(0, delta.y)
            }
        }
    }

    private fun aimSweep(
        heading: Double,
        tilt: Double,
        yawStep: Double = 0.0,
        pitchStep: Double = 0.0,
        rollStep: Double = 0.0,
        screen: Int = 0,
    ): PointerDelta {
        val tracker = MotionPointerTracker()
        var x = 0
        var y = 0
        for (index in 0..50) {
            val orientation =
                turn(2, heading + index * yawStep) *
                    turn(0, tilt + index * pitchStep) * turn(1, index * rollStep)
            val delta = tracker.update(orientation, index * FRAME, screen)
            x += delta?.x ?: 0
            y += delta?.y ?: 0
        }
        return PointerDelta(x, y)
    }

    private fun turn(
        axis: Int,
        radians: Double,
    ): PointerQuaternion {
        val v = sin(radians / 2)
        return PointerQuaternion(
            cos(radians / 2),
            if (axis ==
                0
            ) {
                v
            } else {
                0.0
            },
            if (axis == 1) v else 0.0,
            if (axis == 2) v else 0.0,
        )
    }

    companion object {
        private const val FRAME = 20_000_000L
        private val identity = PointerQuaternion(1.0, 0.0, 0.0, 0.0)
    }
}
