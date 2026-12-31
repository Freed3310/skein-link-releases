package com.skeinlink.app

import com.skeinlink.core.protocol.Message
import org.junit.Assert.assertEquals
import org.junit.Test

class PhoneStateReceiverTest {
    @Test
    fun `call waiting does not replace active caller`() {
        val active =
            Message.CallState(
                state = "active",
                phoneNumber = "+79990000001",
                displayName = "Первый",
                startedAt = 42,
            )

        assertEquals(active, reducePhoneState(active, "ringing", "+79990000002"))
    }

    @Test
    fun `initial incoming call uses reported number`() {
        val idle = Message.CallState(state = "idle")

        assertEquals(
            Message.CallState(state = "ringing", phoneNumber = "+79990000002"),
            reducePhoneState(idle, "ringing", "+79990000002"),
        )
    }

    @Test
    fun `second ringing call does not replace first caller`() {
        val ringing =
            Message.CallState(
                state = "ringing",
                phoneNumber = "+79990000001",
                displayName = "Первый",
            )

        assertEquals(ringing, reducePhoneState(ringing, "ringing", "+79990000002"))
    }

    @Test
    fun `reconcile clears stale ringing and active call when system has no active call`() {
        val ringing = Message.CallState(state = "ringing", phoneNumber = "+79990000001")
        val active = Message.CallState(state = "active", phoneNumber = "+79990000001", startedAt = 123L)

        assertEquals(Message.CallState(state = "idle"), reconcileCallState(ringing, systemHasActiveCall = false))
        assertEquals(Message.CallState(state = "idle"), reconcileCallState(active, systemHasActiveCall = false))
        assertEquals(active, reconcileCallState(active, systemHasActiveCall = true))
        assertEquals(Message.CallState(state = "idle"), reconcileCallState(Message.CallState(state = "idle"), false))
    }
}
