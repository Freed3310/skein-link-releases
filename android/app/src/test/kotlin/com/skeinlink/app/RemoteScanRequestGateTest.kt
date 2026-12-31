package com.skeinlink.app

import org.junit.Assert.assertEquals
import org.junit.Test

class RemoteScanRequestGateTest {
    @Test
    fun `accepts one live request and rejects its replay`() {
        val gate = RemoteScanRequestGate()

        assertEquals(RemoteScanRequestDecision.ACCEPT, gate.evaluate("request-1", 61_000, 1_000))
        assertEquals(RemoteScanRequestDecision.DUPLICATE, gate.evaluate("request-1", 61_000, 1_000))
    }

    @Test
    fun `rejects expired and excessively long requests`() {
        val gate = RemoteScanRequestGate()

        assertEquals(RemoteScanRequestDecision.EXPIRED, gate.evaluate("expired", 30_000, 60_001))
        assertEquals(RemoteScanRequestDecision.EXPIRED, gate.evaluate("too-long", 91_001, 1_000))
    }

    @Test
    fun `accepts a live request with moderate clock skew in either direction`() {
        val gate = RemoteScanRequestGate()

        assertEquals(RemoteScanRequestDecision.ACCEPT, gate.evaluate("phone-ahead", 31_000, 1_000))
        assertEquals(RemoteScanRequestDecision.ACCEPT, gate.evaluate("phone-behind", 90_000, 1_000))
    }

    @Test
    fun `document request allows ten minutes but code request does not`() {
        val gate = RemoteScanRequestGate()
        assertEquals(
            RemoteScanRequestDecision.ACCEPT,
            gate.evaluate("document", 601_000, 1_000, DOCUMENT_SCAN_REQUEST_TTL_MS),
        )
        assertEquals(RemoteScanRequestDecision.EXPIRED, gate.evaluate("code", 601_000, 1_000))
        assertEquals(
            RemoteScanRequestDecision.DUPLICATE,
            gate.evaluate("document", 601_000, 1_000, DOCUMENT_SCAN_REQUEST_TTL_MS),
        )
        assertEquals(
            RemoteScanRequestDecision.EXPIRED,
            gate.evaluate("too-long-document", 631_001, 1_000, DOCUMENT_SCAN_REQUEST_TTL_MS),
        )
    }
}
