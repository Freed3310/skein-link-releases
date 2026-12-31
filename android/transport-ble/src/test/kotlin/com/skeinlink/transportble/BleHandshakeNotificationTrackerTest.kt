package com.skeinlink.transportble

import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class BleHandshakeNotificationTrackerTest {
    @Test
    fun `message two callback cannot complete the session before Finished callback`() {
        val tracker = BleHandshakeNotificationTracker()
        tracker.enqueued(completesSession = false)
        tracker.enqueued(completesSession = true)

        assertFalse(tracker.completed()!!)
        assertTrue(tracker.completed()!!)
        assertNull(tracker.completed())
    }

    @Test
    fun `reset drops stale callbacks from the previous connection`() {
        val tracker = BleHandshakeNotificationTracker()
        tracker.enqueued(completesSession = true)

        tracker.clear()

        assertNull(tracker.completed())
    }
}
