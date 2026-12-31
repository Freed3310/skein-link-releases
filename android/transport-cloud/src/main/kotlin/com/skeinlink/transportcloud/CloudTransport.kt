package com.skeinlink.transportcloud

import android.content.Context
import android.util.Log
import com.skeinlink.core.crypto.CloudRendezvous
import com.skeinlink.core.crypto.SessionDomain
import com.skeinlink.core.transport.BoundedFrameQueue
import com.skeinlink.core.transport.ConnectionState
import com.skeinlink.core.transport.DeliveryPolicy
import com.skeinlink.core.transport.LatestFrameSlot
import com.skeinlink.core.transport.ReconnectSignal
import com.skeinlink.core.transport.SecureStreamSession
import com.skeinlink.core.transport.Transport
import com.skeinlink.core.transport.TransportKind
import com.skeinlink.core.transport.TransportQuality
import com.skeinlink.identity.BlePeerIdentity
import com.skeinlink.identity.BleStaticIdentity
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException
import java.net.Socket
import kotlin.concurrent.thread

data class CloudRelayEndpoint(
    val host: String,
    val port: Int = 58_000,
)

class CloudTransport(
    private val context: Context,
    private val pairId: String,
    private val endpoint: CloudRelayEndpoint,
    private val expectedPeerKey: ByteArray? = null,
) : Transport {
    override val kind = TransportKind.CLOUD
    override val maxPayload = 16 * 1024 * 1024
    override var quality = TransportQuality.UNKNOWN
        private set

    private val mutableConnectionState = MutableStateFlow(ConnectionState.DISCONNECTED)
    override val connectionState: StateFlow<ConnectionState> = mutableConnectionState.asStateFlow()
    private val mutableIncoming = MutableSharedFlow<ByteArray>(extraBufferCapacity = 64)
    override val incoming: Flow<ByteArray> = mutableIncoming.asSharedFlow()
    private val latestStateOutgoing = LatestFrameSlot()
    private val liveEventOutgoing = BoundedFrameQueue(64)
    private val liveEventMutex = Mutex()
    private val relayTls = CloudRelayTlsConnector()
    val reconnectRequests = ReconnectSignal()

    @Volatile private var activeSocket: Socket? = null
    private val dataTunnels = CloudDataTunnels(context, pairId, endpoint, expectedPeerKey, ::send)

    override suspend fun send(
        frame: ByteArray,
        deliveryPolicy: DeliveryPolicy,
    ) {
        when (deliveryPolicy) {
            DeliveryPolicy.LATEST_STATE -> latestStateOutgoing.offer(frame)
            DeliveryPolicy.LIVE_EVENT ->
                liveEventMutex.withLock {
                    if (mutableConnectionState.value == ConnectionState.CONNECTED) {
                        liveEventOutgoing.send(frame)
                    }
                }
        }
    }

    fun stop() {
        dataTunnels.stop()
        val socket = activeSocket ?: return
        thread(name = "SkeinLink-Cloud-close", isDaemon = true) { runCatching { socket.close() } }
    }

    suspend fun run() {
        val dataTunnelsOpened =
            try {
                dataTunnels.open()
                true
            } catch (
                @Suppress("TooGenericExceptionCaught") error: Exception,
            ) {
                Log.e(TAG, "Could not open cloud data tunnels", error)
                false
            }
        try {
            coroutineScope {
                val tunnelJobs = if (dataTunnelsOpened) dataTunnels.launchIn(this) else emptyList()
                try {
                    var reconnectDelayMillis = CloudReconnectPolicy.INITIAL_DELAY_MILLIS
                    while (currentCoroutineContext().isActive) {
                        val before = reconnectRequests.requests.value
                        transitionTo(ConnectionState.CONNECTING)
                        var reachedConnectedState = false
                        var peerWaitExpired = false
                        try {
                            connectAndPump { reachedConnectedState = true }
                        } catch (e: CancellationException) {
                            throw e
                        } catch (e: CloudPeerWaitExpiredException) {
                            currentCoroutineContext().ensureActive()
                            peerWaitExpired = e.standbyExpired
                            Log.d(TAG, "Relay registration closed; standbyExpired=$peerWaitExpired", e)
                        } catch (
                            @Suppress("TooGenericExceptionCaught") e: Exception,
                        ) {
                            currentCoroutineContext().ensureActive()
                            Log.w(TAG, "Cloud relay connection failed", e)
                        }
                        quality = TransportQuality.POOR
                        transitionTo(ConnectionState.DISCONNECTED)
                        val wait =
                            if (peerWaitExpired) {
                                PEER_WAIT_RETRY_DELAY_MS
                            } else {
                                cloudReconnectDelayBeforeRetry(reconnectDelayMillis, reachedConnectedState)
                            }
                        val awakened = reconnectRequests.awaitChange(before, wait)
                        reconnectDelayMillis =
                            if (peerWaitExpired || awakened) {
                                CloudReconnectPolicy.INITIAL_DELAY_MILLIS
                            } else {
                                nextCloudReconnectDelayMillis(reconnectDelayMillis, reachedConnectedState)
                            }
                    }
                } finally {
                    tunnelJobs.forEach { it.cancel() }
                }
            }
        } finally {
            dataTunnels.stop()
        }
    }

    private suspend fun connectAndPump(onConnected: () -> Unit) =
        withContext(Dispatchers.IO) {
            val remoteStatic =
                expectedPeerKey ?: BlePeerIdentity.pinnedPublicKey(context)
                    ?: throw IOException("Mac cloud identity is not enrolled yet")
            val localStatic = BleStaticIdentity.getOrCreate(context)
            relayTls
                .connect(
                    endpoint = endpoint,
                    connectTimeoutMillis = CONNECT_TIMEOUT_MS,
                    handshakeTimeoutMillis = RELAY_HANDSHAKE_TIMEOUT_MS,
                ).use { socket ->
                    activeSocket = socket
                    try {
                        val input = DataInputStream(BufferedInputStream(socket.getInputStream()))
                        val output = DataOutputStream(BufferedOutputStream(socket.getOutputStream()))
                        CloudPeerRegistration.register(socket, input, output) { epoch ->
                            CloudRendezvous.credential(pairId, localStatic, remoteStatic, epoch = epoch)
                        }
                        val session =
                            SecureStreamSession.handshake(
                                input = input,
                                output = output,
                                localStatic = localStatic,
                                isInitiator = false,
                                domainSeparator = SessionDomain.CLOUD_V2,
                                expectedRemoteStaticPublicKey = remoteStatic,
                            )
                        socket.soTimeout = 0
                        quality = TransportQuality.GOOD
                        transitionTo(ConnectionState.CONNECTED)
                        onConnected()
                        Log.i(TAG, "Cloud control channel connected to ${endpoint.host}:${endpoint.port}")
                        pump(session)
                    } finally {
                        if (activeSocket === socket) activeSocket = null
                    }
                }
        }

    private suspend fun pump(session: SecureStreamSession) =
        coroutineScope {
            val outputMutex = Mutex()
            val latestWriter =
                launch {
                    latestStateOutgoing.consumeEach { frame ->
                        outputMutex.withLock { session.writeFrame(frame) }
                    }
                }
            val liveWriter =
                launch {
                    liveEventOutgoing.consumeEach { frame ->
                        outputMutex.withLock { session.writeFrame(frame) }
                    }
                }
            try {
                while (isActive) {
                    val frame = session.readFrame() ?: break
                    mutableIncoming.emit(frame)
                }
            } finally {
                latestWriter.cancel()
                liveWriter.cancel()
            }
        }

    private suspend fun transitionTo(state: ConnectionState) {
        liveEventMutex.withLock {
            liveEventOutgoing.clear()
            mutableConnectionState.value = state
        }
    }

    private companion object {
        const val TAG = "CloudTransport"
        const val CONNECT_TIMEOUT_MS = 10_000
        const val RELAY_HANDSHAKE_TIMEOUT_MS = 10_000
        const val PEER_WAIT_RETRY_DELAY_MS = 1_000L
    }
}


internal fun nextCloudReconnectDelayMillis(
    currentDelayMillis: Long,
    connectionWasEstablished: Boolean,
): Long =
    if (connectionWasEstablished) {
        CloudReconnectPolicy.INITIAL_DELAY_MILLIS
    } else {
        (currentDelayMillis * 2).coerceAtMost(CloudReconnectPolicy.MAXIMUM_DELAY_MILLIS)
    }


internal fun cloudReconnectDelayBeforeRetry(
    currentDelayMillis: Long,
    connectionWasEstablished: Boolean,
): Long = if (connectionWasEstablished) CloudReconnectPolicy.INITIAL_DELAY_MILLIS else currentDelayMillis

internal object CloudReconnectPolicy {
    const val INITIAL_DELAY_MILLIS = 5_000L
    const val MAXIMUM_DELAY_MILLIS = 60_000L
}
