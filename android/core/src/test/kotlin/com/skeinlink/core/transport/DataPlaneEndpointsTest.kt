package com.skeinlink.core.transport

import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.emptyFlow
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Test

class DataPlaneEndpointsTest {
    @After
    fun cleanUp() {
        ActiveTransportHolder.set(null)
        DataPlaneEndpoints.clearCloud()
        DataPlaneEndpoints.clearLan()
        CableEndpoints.clear()
        CableEndpoints.openOnDemand = null
    }

    @Test
    fun `cloud transport resolves existing feature port through loopback`() {
        DataPlaneEndpoints.publishCloud(remotePort = 57_997, localPort = 40_001)
        ActiveTransportHolder.set(FakeTransport(TransportKind.CLOUD))

        assertEquals("127.0.0.1" to 40_001, DataPlaneEndpoints.resolve("mac.local", 57_997))
    }

    @Test
    fun `local transport keeps using cable resolution`() {
        DataPlaneEndpoints.publishCloud(remotePort = 57_997, localPort = 40_001)
        CableEndpoints.publish(remotePort = 57_997, localPort = 40_002)
        ActiveTransportHolder.set(FakeTransport(TransportKind.USB))

        assertEquals("127.0.0.1" to 40_002, DataPlaneEndpoints.resolve("mac.local", 57_997))
    }

    @Test
    fun `LAN uses latest authenticated address instead of stale paired snapshot`() {
        ActiveTransportHolder.set(FakeTransport(TransportKind.LAN))
        DataPlaneEndpoints.publishVerifiedLan("192.168.0.71")
        assertEquals("192.168.0.71" to 57_997, DataPlaneEndpoints.resolve("10.246.218.177", 57_997))
        DataPlaneEndpoints.publishVerifiedLan("192.168.0.72")
        assertEquals("192.168.0.72" to 57_998, DataPlaneEndpoints.resolve("10.246.218.177", 57_998))
    }

    @Test
    fun `verified LAN address does not replace USB or cloud tunnels`() {
        DataPlaneEndpoints.publishVerifiedLan("192.168.0.71")
        DataPlaneEndpoints.publishCloud(remotePort = 57_997, localPort = 40_001)
        CableEndpoints.publish(remotePort = 57_997, localPort = 40_002)
        ActiveTransportHolder.set(FakeTransport(TransportKind.CLOUD))
        assertEquals("127.0.0.1" to 40_001, DataPlaneEndpoints.resolve("stale", 57_997))
        ActiveTransportHolder.set(FakeTransport(TransportKind.USB))
        assertEquals("127.0.0.1" to 40_002, DataPlaneEndpoints.resolve("stale", 57_997))
    }

    @Test
    fun `ending session discards old LAN endpoint`() {
        DataPlaneEndpoints.publishVerifiedLan("192.168.0.71")
        DataPlaneEndpoints.clearLan()
        ActiveTransportHolder.set(FakeTransport(TransportKind.LAN))
        assertEquals("new-peer" to 57_997, DataPlaneEndpoints.resolve("new-peer", 57_997))
    }

    private class FakeTransport(
        override val kind: TransportKind,
    ) : Transport {
        override val maxPayload = Int.MAX_VALUE
        override val quality = TransportQuality.GOOD
        override val connectionState = MutableStateFlow(ConnectionState.CONNECTED)
        override val incoming: Flow<ByteArray> = emptyFlow()

        override suspend fun send(
            frame: ByteArray,
            deliveryPolicy: DeliveryPolicy,
        ) = Unit
    }
}
