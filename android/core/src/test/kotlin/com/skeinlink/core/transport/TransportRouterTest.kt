package com.skeinlink.core.transport

import com.skeinlink.core.protocol.TransportPriority
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.emptyFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.take
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Test

private class FakeTransport(
    override val kind: TransportKind,
    override val maxPayload: Int,
    override val supportedDeliveryPolicies: Set<DeliveryPolicy> = DeliveryPolicy.entries.toSet(),
) : Transport {
    override var quality = TransportQuality.UNKNOWN
    override val connectionState = MutableStateFlow(ConnectionState.DISCONNECTED)
    override val incoming = emptyFlow<ByteArray>()

    override suspend fun send(
        frame: ByteArray,
        deliveryPolicy: DeliveryPolicy,
    ) = Unit
}

class TransportRouterTest {
    private val ble = FakeTransport(TransportKind.BLE, maxPayload = 500)
    private val lan = FakeTransport(TransportKind.LAN, maxPayload = Int.MAX_VALUE)
    private val router = TransportRouter(listOf(ble, lan))

    @Test
    fun `small payload routes to the cheapest capable channel`() {
        assertEquals(TransportKind.BLE, router.route(200)?.kind)
    }

    @Test
    fun `payload exceeding BLE capacity routes to LAN`() {
        assertEquals(TransportKind.LAN, router.route(1_000_000)?.kind)
    }

    @Test
    fun `no transport can carry an oversized payload`() {
        val bleOnlyRouter = TransportRouter(listOf(ble))
        assertNull(bleOnlyRouter.route(1_000_000))
    }

    @Test
    fun `connected LAN is preferred and BLE is fallback for latest state`() {
        ble.connectionState.value = ConnectionState.CONNECTED
        ble.quality = TransportQuality.EXCELLENT
        lan.connectionState.value = ConnectionState.CONNECTED
        lan.quality = TransportQuality.POOR

        assertEquals(TransportKind.LAN, router.routeConnected(200, DeliveryPolicy.LATEST_STATE)?.kind)

        lan.connectionState.value = ConnectionState.DISCONNECTED
        assertEquals(TransportKind.BLE, router.routeConnected(200, DeliveryPolicy.LATEST_STATE)?.kind)
    }

    @Test
    fun `BLE does not accept live events in the clipboard-only slice`() {
        val clipboardOnlyBle =
            FakeTransport(
                kind = TransportKind.BLE,
                maxPayload = 500,
                supportedDeliveryPolicies = setOf(DeliveryPolicy.LATEST_STATE),
            )
        clipboardOnlyBle.connectionState.value = ConnectionState.CONNECTED

        assertNull(
            TransportRouter(listOf(clipboardOnlyBle)).routeConnected(
                payloadSize = 200,
                deliveryPolicy = DeliveryPolicy.LIVE_EVENT,
            ),
        )
    }

    @Test
    fun `unsupported connecting transport does not report a usable connection`() =
        runBlocking {
            val clipboardOnlyBle =
                FakeTransport(
                    kind = TransportKind.BLE,
                    maxPayload = 500,
                    supportedDeliveryPolicies = setOf(DeliveryPolicy.LATEST_STATE),
                )
            clipboardOnlyBle.connectionState.value = ConnectionState.CONNECTING

            assertEquals(
                ConnectionState.DISCONNECTED,
                TransportRouter(listOf(clipboardOnlyBle))
                    .connectionState(200, DeliveryPolicy.LIVE_EVENT)
                    .first(),
            )
        }

    @Test
    fun `disconnected transports are never selected for delivery`() {
        assertNull(router.routeConnected(200, DeliveryPolicy.LATEST_STATE))
    }

    @Test
    fun `single connected BLE transport is emitted as active immediately`() =
        runBlocking {
            ble.connectionState.value = ConnectionState.CONNECTED

            assertEquals(
                TransportKind.BLE,
                TransportRouter(listOf(ble))
                    .activeTransport(200, DeliveryPolicy.LATEST_STATE)
                    .first()
                    ?.kind,
            )
        }

    @Test
    fun `user order decides between two connected transports`() {
        val lan =
            FakeTransport(TransportKind.LAN, Int.MAX_VALUE).apply {
                connectionState.value =
                    ConnectionState.CONNECTED
            }
        val usb =
            FakeTransport(TransportKind.USB, Int.MAX_VALUE).apply {
                connectionState.value =
                    ConnectionState.CONNECTED
            }

        val byDefault = TransportRouter(listOf(lan, usb)) { TransportPriority.DEFAULT }
        assertSame(usb, byDefault.routeConnected(payloadSize = 1, deliveryPolicy = DeliveryPolicy.LATEST_STATE))

        val lanFirst =
            TransportRouter(listOf(lan, usb)) {
                listOf(TransportPriority.LAN, TransportPriority.USB, TransportPriority.BLE, TransportPriority.HOTSPOT)
            }
        assertSame(lan, lanFirst.routeConnected(payloadSize = 1, deliveryPolicy = DeliveryPolicy.LATEST_STATE))
    }

    @Test
    fun `usb outranks ble by default`() {
        val ble =
            FakeTransport(TransportKind.BLE, Int.MAX_VALUE).apply {
                connectionState.value =
                    ConnectionState.CONNECTED
            }
        val usb =
            FakeTransport(TransportKind.USB, Int.MAX_VALUE).apply {
                connectionState.value =
                    ConnectionState.CONNECTED
            }
        val router = TransportRouter(listOf(ble, usb))
        assertSame(usb, router.routeConnected(payloadSize = 1, deliveryPolicy = DeliveryPolicy.LATEST_STATE))
    }

    @Test
    fun `internet group always keeps LAN ahead of cloud`() {
        val lan =
            FakeTransport(TransportKind.LAN, Int.MAX_VALUE).apply {
                connectionState.value = ConnectionState.CONNECTED
            }
        val cloud =
            FakeTransport(TransportKind.CLOUD, Int.MAX_VALUE).apply {
                connectionState.value = ConnectionState.CONNECTED
            }
        val router =
            TransportRouter(listOf(lan, cloud)) {
                listOf(
                    TransportPriority.CLOUD,
                    TransportPriority.USB,
                    TransportPriority.LAN,
                    TransportPriority.BLE,
                    TransportPriority.HOTSPOT,
                )
            }

        assertSame(lan, router.routeConnected(payloadSize = 1, deliveryPolicy = DeliveryPolicy.LATEST_STATE))
    }

    @Test
    fun `cloud is used when LAN in the internet group is unavailable`() {
        val cloud =
            FakeTransport(TransportKind.CLOUD, Int.MAX_VALUE).apply {
                connectionState.value = ConnectionState.CONNECTED
            }
        ble.connectionState.value = ConnectionState.CONNECTED
        lan.connectionState.value = ConnectionState.CONNECTED
        val router = TransportRouter(listOf(cloud, ble, lan))

        assertSame(lan, router.routeConnected(1, DeliveryPolicy.LATEST_STATE))
        lan.connectionState.value = ConnectionState.DISCONNECTED
        assertSame(cloud, router.routeConnected(1, DeliveryPolicy.LATEST_STATE))
        cloud.connectionState.value = ConnectionState.DISCONNECTED
        assertSame(ble, router.routeConnected(1, DeliveryPolicy.LATEST_STATE))
    }

    @Test
    fun `active transport falls through the order and returns to recovered priorities`() =
        runBlocking {
            val lan = FakeTransport(TransportKind.LAN, Int.MAX_VALUE)
            val cloud = FakeTransport(TransportKind.CLOUD, Int.MAX_VALUE)
            val ble = FakeTransport(TransportKind.BLE, Int.MAX_VALUE)
            val order =
                listOf(
                    TransportPriority.LAN,
                    TransportPriority.CLOUD,
                    TransportPriority.BLE,
                    TransportPriority.USB,
                    TransportPriority.HOTSPOT,
                )
            listOf(lan, cloud, ble).forEach { it.connectionState.value = ConnectionState.CONNECTED }
            val router = TransportRouter(listOf(lan, cloud, ble)) { order }
            val emitted = Channel<TransportKind?>(Channel.UNLIMITED)
            val collector =
                launch {
                    router.activeTransport(1, DeliveryPolicy.LATEST_STATE).collect { transport ->
                        emitted.send(transport?.kind)
                    }
                }

            assertEquals(TransportKind.LAN, withTimeout(2_000) { emitted.receive() })
            lan.connectionState.value = ConnectionState.DISCONNECTED
            assertEquals(TransportKind.CLOUD, withTimeout(2_000) { emitted.receive() })
            cloud.connectionState.value = ConnectionState.DISCONNECTED
            assertEquals(TransportKind.BLE, withTimeout(2_000) { emitted.receive() })
            cloud.connectionState.value = ConnectionState.CONNECTED
            assertEquals(TransportKind.CLOUD, withTimeout(2_000) { emitted.receive() })
            lan.connectionState.value = ConnectionState.CONNECTED
            assertEquals(TransportKind.LAN, withTimeout(2_000) { emitted.receive() })

            collector.cancel()
        }

    @Test
    fun `active transport emits USB when priority changes while links stay connected`() =
        runBlocking {
            val ble =
                FakeTransport(TransportKind.BLE, Int.MAX_VALUE).apply {
                    connectionState.value = ConnectionState.CONNECTED
                }
            val usb =
                FakeTransport(TransportKind.USB, Int.MAX_VALUE).apply {
                    connectionState.value = ConnectionState.CONNECTED
                }
            val order =
                MutableStateFlow(
                    listOf(
                        TransportPriority.BLE,
                        TransportPriority.USB,
                        TransportPriority.LAN,
                        TransportPriority.HOTSPOT,
                    ),
                )
            val router = TransportRouter(listOf(ble, usb), priorityChanges = order) { order.value }
            val emitted = mutableListOf<Transport?>()
            val firstEmission = CompletableDeferred<Unit>()
            val collector =
                launch {
                    router.activeTransport(1, DeliveryPolicy.LATEST_STATE).take(2).collect {
                        emitted += it
                        if (emitted.size == 1) firstEmission.complete(Unit)
                    }
                }
            withTimeout(2_000) { firstEmission.await() }

            order.value = TransportPriority.DEFAULT
            withTimeout(2_000) { collector.join() }

            assertEquals(listOf(TransportKind.BLE, TransportKind.USB), emitted.map { it?.kind })
        }

    @Test
    fun `BLE first uses BLE when connected and falls back through USB, LAN, CLOUD`() =
        runBlocking {
            val ble = FakeTransport(TransportKind.BLE, Int.MAX_VALUE)
            val usb = FakeTransport(TransportKind.USB, Int.MAX_VALUE)
            val lan = FakeTransport(TransportKind.LAN, Int.MAX_VALUE)
            val cloud = FakeTransport(TransportKind.CLOUD, Int.MAX_VALUE)
            val order =
                listOf(
                    TransportPriority.BLE,
                    TransportPriority.USB,
                    TransportPriority.LAN,
                    TransportPriority.CLOUD,
                )
            listOf(ble, usb, lan, cloud).forEach { it.connectionState.value = ConnectionState.CONNECTED }
            val router = TransportRouter(listOf(ble, usb, lan, cloud)) { order }
            val emitted = Channel<TransportKind?>(Channel.UNLIMITED)
            val collector =
                launch {
                    router.activeTransport(1, DeliveryPolicy.LATEST_STATE).collect { transport ->
                        emitted.send(transport?.kind)
                    }
                }

            assertEquals(TransportKind.BLE, withTimeout(2_000) { emitted.receive() })
            ble.connectionState.value = ConnectionState.DISCONNECTED
            assertEquals(TransportKind.USB, withTimeout(2_000) { emitted.receive() })
            usb.connectionState.value = ConnectionState.DISCONNECTED
            assertEquals(TransportKind.LAN, withTimeout(2_000) { emitted.receive() })
            lan.connectionState.value = ConnectionState.DISCONNECTED
            assertEquals(TransportKind.CLOUD, withTimeout(2_000) { emitted.receive() })
            ble.connectionState.value = ConnectionState.CONNECTED
            assertEquals(TransportKind.BLE, withTimeout(2_000) { emitted.receive() })

            collector.cancel()
        }
}
