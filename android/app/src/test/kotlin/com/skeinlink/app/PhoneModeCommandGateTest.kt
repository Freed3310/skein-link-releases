package com.skeinlink.app

import com.skeinlink.core.protocol.Message
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class PhoneModeCommandGateTest {
    private val now = 1_700_000_000_000L

    @Test
    fun `accepts fresh request once but rejects replay`() {
        val gate = PhoneModeCommandGate()
        val command = Message.PhoneModeCommand("id-1", now, "ringer", "vibrate")

        assertTrue(gate.accept(command, now))
        assertFalse(gate.accept(command, now))
    }

    @Test
    fun `rejects expired future and empty requests`() {
        val gate = PhoneModeCommandGate()
        assertFalse(gate.accept(Message.PhoneModeCommand("old", now - 30_001, "dnd", "on"), now))
        assertFalse(gate.accept(Message.PhoneModeCommand("future", now + 5_001, "dnd", "on"), now))
        assertFalse(gate.accept(Message.PhoneModeCommand("", now, "dnd", "on"), now))
    }
}
