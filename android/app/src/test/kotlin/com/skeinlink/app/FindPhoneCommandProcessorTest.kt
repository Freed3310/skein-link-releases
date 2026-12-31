package com.skeinlink.app

import com.skeinlink.core.protocol.Message
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class FindPhoneCommandProcessorTest {
    @Test
    fun `duplicate start does not start or extend the signal twice`() {
        val processor = FindPhoneCommandProcessor()
        val command = Message.FindPhoneCommand("start-1", "start")

        assertEquals(FindPhoneEffect.START, processor.apply(command).effect)
        val duplicate = processor.apply(command)

        assertEquals(FindPhoneEffect.NONE, duplicate.effect)
        assertTrue(duplicate.state.active)
        assertEquals("start-1", duplicate.state.sessionId)
    }

    @Test
    fun `timeout stops only the session that created the timer`() {
        val processor = FindPhoneCommandProcessor()
        processor.apply(Message.FindPhoneCommand("start-1", "start"))

        val timedOut = processor.timeout("start-1")
        val duplicateAfterTimeout = processor.apply(Message.FindPhoneCommand("start-1", "start"))

        assertEquals(FindPhoneEffect.STOP, timedOut?.effect)
        assertFalse(duplicateAfterTimeout.state.active)
        assertEquals(FindPhoneEffect.NONE, duplicateAfterTimeout.effect)
    }

    @Test
    fun `stop with stale session cannot stop a newer search`() {
        val processor = FindPhoneCommandProcessor()
        processor.apply(Message.FindPhoneCommand("start-2", "start"))

        val stale = processor.apply(Message.FindPhoneCommand("stop-1", "stop", "start-1"))

        assertTrue(stale.state.active)
        assertEquals("stale_session", stale.state.error)
        assertEquals(FindPhoneEffect.NONE, stale.effect)
    }

    @Test
    fun `stop without acknowledged session stops the current search`() {
        val processor = FindPhoneCommandProcessor()
        processor.apply(Message.FindPhoneCommand("start-1", "start"))

        val stopped = processor.apply(Message.FindPhoneCommand("stop-1", "stop"))

        assertFalse(stopped.state.active)
        assertEquals("start-1", stopped.state.sessionId)
        assertEquals(FindPhoneEffect.STOP, stopped.effect)
    }
}
