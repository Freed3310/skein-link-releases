package com.skeinlink.transportcloud

import org.junit.Assert.assertEquals
import org.junit.Test

class CloudReconnectPolicyTest {
    @Test
    fun `repeated failures back off to one minute`() {
        var delay = CloudReconnectPolicy.INITIAL_DELAY_MILLIS
        repeat(10) { delay = nextCloudReconnectDelayMillis(delay, connectionWasEstablished = false) }
        assertEquals(CloudReconnectPolicy.MAXIMUM_DELAY_MILLIS, delay)
    }

    @Test
    fun `a completed session restores the fast retry`() {
        assertEquals(
            CloudReconnectPolicy.INITIAL_DELAY_MILLIS,
            cloudReconnectDelayBeforeRetry(
                CloudReconnectPolicy.MAXIMUM_DELAY_MILLIS,
                connectionWasEstablished = true,
            ),
        )
        assertEquals(
            CloudReconnectPolicy.INITIAL_DELAY_MILLIS,
            nextCloudReconnectDelayMillis(
                CloudReconnectPolicy.MAXIMUM_DELAY_MILLIS,
                connectionWasEstablished = true,
            ),
        )
    }
}
