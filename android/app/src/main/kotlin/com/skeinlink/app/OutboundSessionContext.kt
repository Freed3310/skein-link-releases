package com.skeinlink.app

import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import com.skeinlink.core.transport.ConnectionState
import com.skeinlink.core.transport.DeliveryPolicy
import com.skeinlink.core.transport.TransportRouter
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.filterNotNull
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

internal class OutboundSessionContext(
    val router: TransportRouter,
    private val sendMutex: Mutex,
) {
    suspend fun send(
        message: Message,
        policy: DeliveryPolicy,
        canSend: (Message) -> Boolean = { true },
    ) = sendMutex.withLock {
        canSend(message) && router.send(MessageCodec.encode(message), policy)
    }

    suspend fun sendCurrent(
        policy: DeliveryPolicy,
        currentMessage: () -> Message,
    ) = sendMutex.withLock { router.send(MessageCodec.encode(currentMessage()), policy) }
}

internal fun CoroutineScope.launchConnectionObservers(
    session: OutboundSessionContext,
    observeActiveTransport: suspend () -> Unit,
    onLiveConnectionState: (ConnectionState) -> Unit,
    onConnectionState: (ConnectionState) -> Unit,
) {
    launch {
        session.router.connectionState(0, DeliveryPolicy.LIVE_EVENT).collect(onLiveConnectionState)
    }
    launch { observeActiveTransport() }
    launch {
        session.router.connectionState(0, DeliveryPolicy.LATEST_STATE).collect(onConnectionState)
    }
}

internal fun CoroutineScope.launchLiveOutbound(
    session: OutboundSessionContext,
    events: () -> Flow<Message>,
    musicState: () -> Flow<Message.MusicState?>,
    canSend: (Message) -> Boolean = { true },
) {
    launch {
        events().collect { session.send(it, DeliveryPolicy.LIVE_EVENT, canSend) }
    }
    launch {
        combine(
            session.router.connectionState(0, DeliveryPolicy.LIVE_EVENT),
            musicState(),
        ) { connection, music -> music.takeIf { connection == ConnectionState.CONNECTED } }
            .distinctUntilChanged()
            .filterNotNull()
            .collect { session.send(it, DeliveryPolicy.LIVE_EVENT) }
    }
}

internal fun CoroutineScope.launchPeerHeartbeat(
    session: OutboundSessionContext,
    intervalMillis: Long,
    currentStatus: () -> Message.PeerStatus,
) {
    launch {
        connectedTicks(
            session.router.connectionState(0, DeliveryPolicy.LIVE_EVENT).map { it == ConnectionState.CONNECTED },
            intervalMillis,
        ).collect { session.sendCurrent(DeliveryPolicy.LIVE_EVENT, currentStatus) }
    }
}
