package com.skeinlink.app

import com.skeinlink.core.transport.TransportKind
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class NotificationCatalogTest {
    @Test
    fun `only recent completed catalogs suppress relay repeats`() {
        assertTrue(shouldSendCatalog(TransportKind.CLOUD, null, 0))
        assertFalse(shouldSendCatalog(TransportKind.CLOUD, 10, 300_009))
        assertTrue(shouldSendCatalog(TransportKind.CLOUD, 10, 300_010))
        assertTrue(shouldSendCatalog(TransportKind.LAN, 10, 11))
    }
}
