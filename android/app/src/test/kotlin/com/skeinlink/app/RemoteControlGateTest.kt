package com.skeinlink.app

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class RemoteControlGateTest {
    @Test
    fun `universal control is live without screen mirror`() {
        assertTrue(remoteControlAllowed("uc_enter", mirrorStreaming = false))
        assertTrue(remoteControlAllowed("uc_move", mirrorStreaming = false))
        assertFalse(remoteControlAllowed("tap", mirrorStreaming = false))
        assertTrue(remoteControlAllowed("tap", mirrorStreaming = true))
    }
}
