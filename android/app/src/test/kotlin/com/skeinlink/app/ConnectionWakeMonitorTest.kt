package com.skeinlink.app

import android.content.Context
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import androidx.test.core.app.ApplicationProvider
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class ConnectionWakeMonitorTest {
    @Test
    fun `network appearance validation and loss wake retries and close unregisters both observers`() {
        val context = ApplicationProvider.getApplicationContext<Context>()
        val manager = requireNotNull(context.getSystemService(ConnectivityManager::class.java))
        val shadow = shadowOf(manager)
        val before = shadow.networkCallbacks.size
        var wakeups = 0
        val monitor = ConnectionWakeMonitor(context) { wakeups++ }
        try {
            val callbacks = shadow.networkCallbacks.toList()
            assertEquals(before + 2, callbacks.size)
            val network = requireNotNull(manager.activeNetwork)
            val valid = NetworkCapabilities()
            shadowOf(valid).addCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED)
            val callback = callbacks.first()
            callback.onAvailable(network)
            callback.onCapabilitiesChanged(network, valid)
            callback.onCapabilitiesChanged(network, valid)
            assertEquals(2, wakeups)
            callback.onLost(network)
            callback.onCapabilitiesChanged(network, valid)
            assertEquals(4, wakeups)
        } finally {
            monitor.close()
        }
        assertEquals(before, shadow.networkCallbacks.size)
        monitor.close()
        assertEquals(before, shadow.networkCallbacks.size)
    }
}
