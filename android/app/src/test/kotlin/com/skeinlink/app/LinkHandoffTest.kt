package com.skeinlink.app

import com.skeinlink.core.protocol.Message
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class LinkHandoffTest {
    @Test
    fun `accepts only web URLs with a host`() {
        assertEquals("https://example.com/path?q=1", validWebLink(" https://example.com/path?q=1 "))
        assertNull(validWebLink("javascript:alert(1)"))
        assertNull(validWebLink("file:///etc/passwd"))
        assertNull(validWebLink("https://"))
        assertNull(validWebLink("https://user:pass@example.com"))
    }

    @Test
    fun `extracts browser link from shared title`() {
        assertEquals("https://example.com/page", sharedWebLink("Example page https://example.com/page"))
    }

    @Test
    fun `browser text share wins over a preview image attachment`() {
        assertEquals(true, prefersSharedWebLink("text/plain", hasExplicitStream = true))
        assertEquals(true, prefersSharedWebLink("text/html", hasExplicitStream = false))
        assertEquals(false, prefersSharedWebLink("image/jpeg", hasExplicitStream = true))
    }

    @Test
    fun `rejects replayed and stale handoffs`() {
        val now = 1_700_000_000_000L
        val gate = LinkHandoffGate()
        val message = Message.LinkHandoff("link-1", "https://example.com", now)
        assertEquals("https://example.com", gate.accept(message, now))
        assertNull(gate.accept(message, now))
        assertNull(gate.accept(message.copy(requestId = "link-2", createdAt = now - 120_001), now))
        assertNull(gate.accept(message.copy(requestId = "link-3", url = "javascript:alert(1)"), now))
    }
}
