@file:Suppress("INVISIBLE_REFERENCE", "INVISIBLE_MEMBER")

package com.skeinlink.app

import android.content.Context
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import androidx.test.core.app.ApplicationProvider
import com.skeinlink.transportlan.NsdPeerWatcher
import com.skeinlink.transportlan.SKEINLINK_CONTROL_SERVICE_TYPE
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import java.net.InetAddress

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
@OptIn(ExperimentalCoroutinesApi::class)
class NsdPeerWatcherTest {
    @Test
    fun `one observer filters other Macs and notices paired Mac returning at same endpoint`() =
        runTest {
            val context = ApplicationProvider.getApplicationContext<Context>()
            val manager = requireNotNull(context.getSystemService(NsdManager::class.java))
            val shadow = shadowOf(manager)
            val endpoints = mutableListOf<Pair<String, Int>?>()
            val observer =
                backgroundScope.launch {
                    NsdPeerWatcher(
                        context,
                    ).changes("paired-mac").collect { endpoints += it }
                }
            runCurrent()
            val discovery = shadow.getDiscoveryListeners(SKEINLINK_CONTROL_SERVICE_TYPE).orEmpty().single()
            val other = service("other-mac")
            discovery.onServiceFound(other)
            assertTrue(shadow.getResolveListeners(other).orEmpty().isEmpty())
            val paired = service("paired-mac")
            discovery.onServiceFound(paired)
            shadow
                .getResolveListeners(paired)
                .orEmpty()
                .last()
                .onServiceResolved(paired)
            runCurrent()
            discovery.onServiceLost(paired)
            runCurrent()
            shadow
                .getResolveListeners(paired)
                .orEmpty()
                .first()
                .onServiceResolved(paired)
            runCurrent()
            assertEquals(listOf("127.0.0.1" to 12345, null), endpoints)
            discovery.onServiceFound(paired)
            shadow
                .getResolveListeners(paired)
                .orEmpty()
                .last()
                .onServiceResolved(paired)
            runCurrent()
            assertEquals(listOf("127.0.0.1" to 12345, null, "127.0.0.1" to 12345), endpoints)
            assertEquals(1, shadow.getDiscoveryListeners(SKEINLINK_CONTROL_SERVICE_TYPE).orEmpty().size)
            observer.cancel()
            runCurrent()
            assertTrue(shadow.getDiscoveryListeners(SKEINLINK_CONTROL_SERVICE_TYPE).orEmpty().isEmpty())
        }

    private fun service(name: String) =
        NsdServiceInfo().apply {
            serviceName = name
            serviceType = SKEINLINK_CONTROL_SERVICE_TYPE
            host = InetAddress.getByName("127.0.0.1")
            port = 12345
        }
}
