package com.skeinlink.app

import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class RelayAddressTest {
    @Test
    fun `no configured address opens no relay endpoint`() {
        assertNull(null.relayEndpoint())
        assertNull("".relayEndpoint())
    }

    @Test
    fun `relay address normalizes host and rejects URLs and invalid ports`() {
        assertEquals("relay.example.com:443", relayAddress(" Relay.Example.COM:443 "))
        assertEquals("relay.example.com:58000", relayAddress("relay.example.com"))
        assertEquals("", relayAddress(" "))
        listOf("https://example.com", "user@example.com", "example.com:0", "example.com:65536").forEach {
            assertNull(relayAddress(it))
        }
    }

    @Test
    fun `relay update survives the wire and has its own ordering`() {
        val snapshot = Message.SyncSettings(20, true, true, emptyList(), 10, "android")
        val current = RelaySetting("old.example.com:58000", 99)
        val updated = RelaySetting("relay.example.com:443", 100)
        val cleared = RelaySetting("", 101)

        fun received(
            setting: RelaySetting?,
            previous: RelaySetting?,
        ): RelaySetting? {
            val decoded = MessageCodec.decode(MessageCodec.encode(snapshot.withRelay(setting))) as Message.SyncSettings
            return receiveRelaySetting(decoded.relayAddress, decoded.relayUpdatedAt, previous)
        }

        assertEquals(updated, received(updated, current))
        assertEquals(cleared, received(cleared, updated))
        assertNull(received(updated, cleared))
        assertNull(received(updated, updated))
        assertNull(received(null, updated))
        assertNull(received(RelaySetting("https://invalid.example.com", 102), cleared))
    }
}
