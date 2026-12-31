package com.skeinlink.app

import com.skeinlink.core.transport.ConnectionState
import org.junit.Assert.assertEquals
import org.junit.Test

class ConnectionNotificationTest {
    @Test
    fun `only a connected transport is reported as synchronized`() {
        assertEquals(
            R.string.connection_notification_text,
            connectionNotificationTextRes(ConnectionState.CONNECTED),
        )
        assertEquals(
            R.string.connection_notification_disconnected,
            connectionNotificationTextRes(ConnectionState.CONNECTING),
        )
        assertEquals(
            R.string.connection_notification_disconnected,
            connectionNotificationTextRes(ConnectionState.DISCONNECTED),
        )
    }
}
