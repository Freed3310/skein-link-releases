package com.skeinlink.app

import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import com.skeinlink.core.transport.ConnectionState
import com.skeinlink.core.transport.DeliveryPolicy
import com.skeinlink.core.transport.Transport
import com.skeinlink.core.transport.TransportKind
import com.skeinlink.core.transport.TransportQuality
import com.skeinlink.core.transport.TransportRouter
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.emptyFlow
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

@OptIn(ExperimentalCoroutinesApi::class)
class OutboundSessionContextTest {
    @Test
    fun `heartbeat reads current status only after the shared send lock is acquired`() =
        runTest {
            val peer = Peer()
            peer.transport.connectionState.value = ConnectionState.CONNECTED
            peer.mutex.lock()
            var reads = 0
            backgroundScope.launchPeerHeartbeat(peer.session, 5000) {
                reads++
                Message.PeerStatus(70, reads.toLong())
            }
            runCurrent()
            advanceTimeBy(5001)
            runCurrent()
            assertEquals(0, reads)
            peer.mutex.unlock()
            runCurrent()
            assertEquals(1, reads)
            assertEquals(listOf(Message.PeerStatus(70, 1)), peer.transport.messages)
        }

    @Test
    fun `connection observers keep live eligibility distinct from general availability`() =
        runTest {
            val peer = Peer(setOf(DeliveryPolicy.LATEST_STATE))
            peer.transport.connectionState.value = ConnectionState.CONNECTED
            val live = mutableListOf<ConnectionState>()
            val general = mutableListOf<ConnectionState>()
            var observing = false
            backgroundScope.launchConnectionObservers(peer.session, {
                observing = true
                awaitCancellation()
            }, live::add, general::add)
            runCurrent()
            assertTrue(observing)
            assertEquals(listOf(ConnectionState.DISCONNECTED), live)
            assertEquals(listOf(ConnectionState.CONNECTED), general)
        }

    @Test
    fun `offline live event is not replayed but current music returns on reconnect`() =
        runTest {
            val peer = Peer()
            val events = MutableSharedFlow<Message>()
            val current = music()
            val music = MutableStateFlow<Message.MusicState?>(current)
            backgroundScope.launchLiveOutbound(peer.session, { events }, { music })
            runCurrent()
            events.emit(Message.Unpair)
            runCurrent()
            assertTrue(peer.transport.messages.isEmpty())
            peer.transport.connectionState.value = ConnectionState.CONNECTED
            runCurrent()
            assertEquals(1, peer.transport.messages.size)
            assertTrue(
                MessageCodec.encode(current).contentEquals(MessageCodec.encode(peer.transport.messages.single())),
            )
            music.value = current
            runCurrent()
            assertEquals(1, peer.transport.messages.size)
            peer.transport.connectionState.value = ConnectionState.DISCONNECTED
            runCurrent()
            peer.transport.connectionState.value = ConnectionState.CONNECTED
            runCurrent()
            assertEquals(2, peer.transport.messages.size)
            assertTrue(
                peer.transport.messages.all { MessageCodec.encode(current).contentEquals(MessageCodec.encode(it)) },
            )
            assertTrue(peer.transport.policies.all { it == DeliveryPolicy.LIVE_EVENT })
        }

    @Test
    fun `live and existing feature senders share one mutex`() =
        runTest {
            val peer = Peer()
            peer.transport.connectionState.value = ConnectionState.CONNECTED
            peer.transport.sendDelay = 50
            peer.mutex.lock()
            val events = MutableSharedFlow<Message>()
            backgroundScope.launchLiveOutbound(peer.session, { events }, { MutableStateFlow(music()) })
            backgroundScope.launch { peer.session.send(Message.Unpair, DeliveryPolicy.LATEST_STATE) }
            runCurrent()
            events.emit(Message.PhoneModeCommand("test", 1, "ringer", "normal"))
            runCurrent()
            assertTrue(peer.transport.messages.isEmpty())
            peer.mutex.unlock()
            advanceTimeBy(151)
            runCurrent()
            assertEquals(3, peer.transport.messages.size)
            assertEquals(1, peer.transport.peakConcurrentSends)
            assertEquals(2, peer.transport.policies.count { it == DeliveryPolicy.LIVE_EVENT })
            assertEquals(1, peer.transport.policies.count { it == DeliveryPolicy.LATEST_STATE })
        }

    @Test
    fun `outbound failure cancels the transport and incoming siblings`() =
        runTest {
            val peer = Peer()
            var transportCancelled = false
            var incomingCancelled = false
            var failure: String? = null
            try {
                runConnectionSession(
                    runTransport = {
                        try {
                            awaitCancellation()
                        } finally {
                            transportCancelled = true
                        }
                    },
                    syncOutbound = {
                        coroutineScope {
                            launchLiveOutbound(
                                peer.session,
                                { flow { error("producer failed") } },
                                { MutableStateFlow(null) },
                            )
                        }
                    },
                    collectIncoming = {
                        try {
                            awaitCancellation()
                        } finally {
                            incomingCancelled = true
                        }
                    },
                )
            } catch (error: IllegalStateException) {
                failure = error.message
            }
            assertEquals("producer failed", failure)
            assertTrue(transportCancelled)
            assertTrue(incomingCancelled)
        }

    @Test
    fun `a replaced session leaves no duplicate collectors or heartbeat`() =
        runTest {
            val peer = Peer()
            peer.transport.connectionState.value = ConnectionState.CONNECTED
            val events = MutableSharedFlow<Message>()

            suspend fun runWorkers(): Nothing =
                coroutineScope {
                    launchLiveOutbound(peer.session, { events }, { MutableStateFlow(null) })
                    launchPeerHeartbeat(peer.session, 5000) { Message.PeerStatus(70, 1) }
                    awaitCancellation()
                }
            val old = backgroundScope.launch { runWorkers() }
            runCurrent()
            old.cancelAndJoin()
            backgroundScope.launch { runWorkers() }
            runCurrent()
            events.emit(Message.Unpair)
            advanceTimeBy(5001)
            runCurrent()
            assertEquals(listOf(Message.Unpair, Message.PeerStatus(70, 1)), peer.transport.messages)
        }

    @Test
    fun `feature sources are resolved inside their session workers`() =
        runTest {
            val peer = Peer()
            var reads = 0
            backgroundScope.launchLiveOutbound(
                peer.session,
                {
                    reads++
                    emptyFlow()
                },
                {
                    reads++
                    MutableStateFlow(null)
                },
            )
            assertEquals(0, reads)
            runCurrent()
            assertEquals(2, reads)
        }

    private fun music() =
        Message.MusicState(
            "session",
            "player",
            "Player",
            "Own QA",
            "Artist",
            false,
            true,
            true,
            true,
            0,
            1,
        )

    private class Peer(
        policies: Set<DeliveryPolicy> = DeliveryPolicy.entries.toSet(),
    ) {
        val transport = FakeTransport(policies)
        val mutex = Mutex()
        val session = OutboundSessionContext(TransportRouter(listOf(transport)), mutex)
    }

    private class FakeTransport(
        override val supportedDeliveryPolicies: Set<DeliveryPolicy>,
    ) : Transport {
        override val kind = TransportKind.LAN
        override val maxPayload = Int.MAX_VALUE
        override val quality = TransportQuality.UNKNOWN
        override val connectionState = MutableStateFlow(ConnectionState.DISCONNECTED)
        override val incoming = emptyFlow<ByteArray>()
        val messages = mutableListOf<Message>()
        val policies = mutableListOf<DeliveryPolicy>()
        var sendDelay = 0L
        var peakConcurrentSends = 0
        private var sending = 0

        override suspend fun send(
            frame: ByteArray,
            deliveryPolicy: DeliveryPolicy,
        ) {
            sending++
            peakConcurrentSends = maxOf(peakConcurrentSends, sending)
            try {
                messages.add(MessageCodec.decode(frame))
                policies.add(deliveryPolicy)
                if (sendDelay > 0) delay(sendDelay)
            } finally {
                sending--
            }
        }
    }
}
