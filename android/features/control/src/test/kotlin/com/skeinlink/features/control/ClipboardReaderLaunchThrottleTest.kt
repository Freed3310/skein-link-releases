package com.skeinlink.features.control

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ClipboardReaderLaunchThrottleTest {
    @Test
    fun `rejects repeated launches inside the duplicate window`() {
        val throttle = ClipboardReaderLaunchThrottle(1_000L)

        assertTrue(throttle.tryAcquire(10_000L))
        assertFalse(throttle.tryAcquire(10_000L))
        assertFalse(throttle.tryAcquire(10_999L))
    }

    @Test
    fun `allows the next launch when the duplicate window expires`() {
        val throttle = ClipboardReaderLaunchThrottle(1_000L)

        assertTrue(throttle.tryAcquire(10_000L))
        assertTrue(throttle.tryAcquire(11_000L))
        assertFalse(throttle.tryAcquire(11_001L))
    }
}
