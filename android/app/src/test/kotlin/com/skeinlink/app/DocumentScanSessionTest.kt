package com.skeinlink.app

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class DocumentScanSessionTest {
    @Test fun `a stale cancellation cannot close a newer document session`() {
        DocumentScanSession.start("old")
        DocumentScanSession.start("new")
        DocumentScanSession.end("old")
        assertEquals("new", DocumentScanSession.requestId.value)
        DocumentScanSession.end("new")
        assertNull(DocumentScanSession.requestId.value)
    }
}
