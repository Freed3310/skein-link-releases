package com.skeinlink.transportlan

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.os.PowerManager
import android.os.SystemClock
import android.util.Log
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.LanPeerActivation
import com.skeinlink.core.pairing.PinnedTrustManager
import com.skeinlink.core.pairing.hexFingerprintToBytes
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import com.skeinlink.core.transport.BoundedFrameQueue
import com.skeinlink.core.transport.ConnectionState
import com.skeinlink.core.transport.DataPlaneEndpoints
import com.skeinlink.core.transport.DeliveryPolicy
import com.skeinlink.core.transport.LatestFrameSlot
import com.skeinlink.core.transport.ReconnectSignal
import com.skeinlink.core.transport.Transport
import com.skeinlink.core.transport.TransportKind
import com.skeinlink.core.transport.TransportQuality
import com.skeinlink.core.transport.readFrame
import com.skeinlink.core.transport.writeFrame
import com.skeinlink.identity.AndroidClientIdentity
import com.skeinlink.identity.BleStaticIdentity
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import java.io.Closeable
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException
import java.net.InetSocketAddress
import java.net.Socket
import java.net.SocketTimeoutException
import java.security.SecureRandom
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong
import java.util.concurrent.atomic.AtomicReference
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocket
import kotlin.concurrent.thread
import kotlin.coroutines.resume

private const val TAG = "LanTransport"
private const val CONNECT_TIMEOUT_MS = 5_000
private const val RECONNECT_DELAY_MS = 3_000L
private const val MAX_RECONNECT_DELAY_MS = 60_000L
private const val FAST_RECONNECT_DELAY_MS = 250L
private const val FAST_RECONNECT_ATTEMPTS = 3
private const val SOCKET_READ_TIMEOUT_MS = 30_000
private const val LIVE_EVENT_QUEUE_CAPACITY = 64
private const val PHYSICAL_NETWORK_LOOKUP_TIMEOUT_MS = 1_000L

class LanTransport(
    private val context: Context,
    private val deviceInfo: DeviceInfo,
    private val activation: LanPeerActivation? = null,
    private val onActivated: (suspend () -> Boolean)? = null,
    private val onEndpointConnected: suspend (host: String, port: Int) -> Unit = { _, _ -> },
) : Transport {
    override val kind = TransportKind.LAN
    override val maxPayload = Int.MAX_VALUE
    override var quality: TransportQuality = TransportQuality.UNKNOWN
        private set

    private val _connectionState = MutableStateFlow(ConnectionState.DISCONNECTED)
    override val connectionState: StateFlow<ConnectionState> = _connectionState.asStateFlow()

    private val discovery = NsdPeerWatcher(context)
    val reconnectRequests = ReconnectSignal()
    private val latestStateOutgoing = LatestFrameSlot()
    private val liveEventOutgoing = BoundedFrameQueue(LIVE_EVENT_QUEUE_CAPACITY)
    private val liveEventMutex = Mutex()
    private val _incoming = MutableSharedFlow<ByteArray>(extraBufferCapacity = 64)
    override val incoming: Flow<ByteArray> = _incoming.asSharedFlow()

    @Volatile private var activeSocket: Socket? = null
    private val lastIncomingMillis = AtomicLong(0)

    @Volatile var expectsTraffic = false

    @Volatile private var lastKnownEndpoint = deviceInfo.host to deviceInfo.port
    private var hasVerifiedEndpoint = false
    private var preConnectFailures = 0
    private var successfulConnections = 0L

    fun stop() {
        val socket = activeSocket ?: return
        thread(name = "SkeinLink-LAN-close", isDaemon = true) {
            try {
                socket.close()
            } catch (e: IOException) {
                Log.w(TAG, "Could not close LAN socket", e)
            }
        }
    }

    suspend fun discardActiveSessionIfSilent(): Boolean {
        val discarded =
            liveEventMutex.withLock {
                if (
                    _connectionState.value != ConnectionState.CONNECTED ||
                    !LanLivenessPolicy.fallbackCanSupersedeLan(
                        SystemClock.elapsedRealtime(),
                        lastIncomingMillis.get(),
                    )
                ) {
                    false
                } else {
                    liveEventOutgoing.clear()
                    _connectionState.value = ConnectionState.DISCONNECTED
                    true
                }
            }
        if (discarded) stop()
        return discarded
    }

    override suspend fun send(
        frame: ByteArray,
        deliveryPolicy: DeliveryPolicy,
    ) {
        when (deliveryPolicy) {
            DeliveryPolicy.LATEST_STATE -> latestStateOutgoing.offer(frame)
            DeliveryPolicy.LIVE_EVENT -> {
                liveEventMutex.withLock {
                    if (_connectionState.value == ConnectionState.CONNECTED) {
                        liveEventOutgoing.send(frame)
                    }
                }
            }
        }
    }

    suspend fun run() =
        coroutineScope {
            val discoveryJob =
                launch {
                    connectionState.map { it != ConnectionState.CONNECTED }.distinctUntilChanged().collectLatest {
                        if (it) discovery.observe(deviceInfo.id, reconnectRequests) { lastKnownEndpoint = it }
                    }
                }
            try {
                connectLoop()
            } finally {
                discoveryJob.cancel()
            }
        }

    private suspend fun connectLoop() {
        var retryDelay = RECONNECT_DELAY_MS
        while (currentCoroutineContext().isActive) {
            val before = reconnectRequests.requests.value
            transitionTo(ConnectionState.CONNECTING)
            val successfulConnectionsBeforeAttempt = successfulConnections
            try {
                val (host, port) = lastKnownEndpoint
                connectAndPump(host, port)
            } catch (e: CancellationException) {
                throw e
            } catch (
                @Suppress("TooGenericExceptionCaught") e: Exception,
            ) {
                currentCoroutineContext().ensureActive()
                Log.w(TAG, "LAN connection attempt failed", e)
            }
            preConnectFailures =
                if (successfulConnections == successfulConnectionsBeforeAttempt) {
                    preConnectFailures + 1
                } else {
                    0
                }
            quality = TransportQuality.POOR
            transitionTo(ConnectionState.DISCONNECTED)
            val fast = hasVerifiedEndpoint && preConnectFailures <= FAST_RECONNECT_ATTEMPTS
            val awakened = reconnectRequests.awaitChange(before, if (fast) FAST_RECONNECT_DELAY_MS else retryDelay)
            retryDelay =
                if (fast || awakened) RECONNECT_DELAY_MS else (retryDelay * 2).coerceAtMost(MAX_RECONNECT_DELAY_MS)
        }
    }

    private suspend fun connectAndPump(
        host: String,
        port: Int,
    ) {
        val trustManager = PinnedTrustManager(deviceInfo.tlsFingerprint.hexFingerprintToBytes())
        val sslContext =
            SSLContext.getInstance("TLS").apply {
                init(AndroidClientIdentity.keyManagers(), arrayOf(trustManager), SecureRandom())
            }

        withContext(Dispatchers.IO) {
            createPhysicalLanSocket().use { physicalSocket ->
                val rawSocket = physicalSocket.socket
                activeSocket = rawSocket
                try {
                    rawSocket.connect(InetSocketAddress(host, port), CONNECT_TIMEOUT_MS)
                    rawSocket.tcpNoDelay = true
                    (sslContext.socketFactory.createSocket(rawSocket, host, port, true) as SSLSocket).use { socket ->
                        physicalSocket.promote(socket)
                        activeSocket = socket
                        socket.soTimeout = SOCKET_READ_TIMEOUT_MS
                        activation?.configure(socket)
                        socket.startHandshake()
                        activation?.awaitReady(socket)
                        if (onActivated?.invoke() == false) {
                            awaitCancellation()
                        }
                        socket.keepAlive = true
                        socket.tcpNoDelay = true
                        rememberConnectedEndpoint(host, port)
                        hasVerifiedEndpoint = true
                        successfulConnections += 1
                        quality = TransportQuality.EXCELLENT
                        lastIncomingMillis.set(SystemClock.elapsedRealtime())
                        transitionTo(ConnectionState.CONNECTED)
                        Log.i(TAG, "Connected to $host:$port")

                        val out = DataOutputStream(socket.outputStream)
                        val bleKey = BleStaticIdentity.getOrCreate(context).publicKeyRaw
                        val msg = Message.BleIdentity(bleKey)
                        out.writeFrame(MessageCodec.encode(msg))

                        pump(socket, DataInputStream(socket.inputStream), out)
                    }
                } finally {
                    if (activeSocket === rawSocket || activeSocket?.isClosed == true) activeSocket = null
                }
            }
        }
    }


    private suspend fun createPhysicalLanSocket(): PhysicalLanSocket {
        val socket = Socket()
        val network =
            physicalLanNetwork(context)?.takeIf { bindToPhysicalNetwork(socket, it) }
                ?: return PhysicalLanSocket(socket)
        val connectivityManager = context.getSystemService(ConnectivityManager::class.java)
        val monitoredSocket = PhysicalLanSocket(socket, connectivityManager)
        val callback =
            object : ConnectivityManager.NetworkCallback() {
                override fun onLost(lostNetwork: Network) {
                    if (lostNetwork == network) monitoredSocket.closeForLostNetwork(network)
                }
            }
        return try {
            connectivityManager.registerNetworkCallback(physicalLanNetworkRequest(), callback)
            monitoredSocket.attach(callback)
            if (connectivityManager.getNetworkCapabilities(network) == null) {
                monitoredSocket.closeForLostNetwork(network)
            }
            monitoredSocket
        } catch (e: SecurityException) {
            Log.w(TAG, "Could not monitor the bound physical network", e)
            monitoredSocket
        }
    }

    private suspend fun rememberConnectedEndpoint(
        host: String,
        port: Int,
    ) {
        lastKnownEndpoint = host to port
        DataPlaneEndpoints.publishVerifiedLan(host)
        try {
            onEndpointConnected(host, port)
        } catch (e: CancellationException) {
            throw e
        } catch (
            @Suppress("TooGenericExceptionCaught") e: Exception,
        ) {
            Log.w(TAG, "Could not persist verified LAN endpoint $host:$port", e)
        }
    }

    @Suppress("LoopWithTooManyJumpStatements")
    private suspend fun pump(
        socket: SSLSocket,
        input: DataInputStream,
        output: DataOutputStream,
    ) = coroutineScope {
        val outputMutex = Mutex()
        val latestStateWriter =
            launch {
                latestStateOutgoing.consumeEach { frame ->
                    outputMutex.withLock { output.writeFrame(frame) }
                }
            }
        val liveEventWriter =
            launch {
                liveEventOutgoing.consumeEach { frame ->
                    outputMutex.withLock { output.writeFrame(frame) }
                }
            }
        val livenessPolicy = LanLivenessPolicy(SystemClock.elapsedRealtime())
        val powerManager = context.getSystemService(PowerManager::class.java)
        val livenessWatchdog =
            launch {
                while (isActive) {
                    delay(LanLivenessPolicy.CHECK_INTERVAL_MS)
                    val silenceMillis =
                        livenessPolicy.timedOutSilenceMillis(
                            nowMillis = SystemClock.elapsedRealtime(),
                            lastIncomingMillis = lastIncomingMillis.get(),
                            expectsTraffic = expectsTraffic,
                            isInteractive = powerManager.isInteractive,
                            isDeviceIdle = powerManager.isDeviceIdleMode,
                        )
                    if (silenceMillis != null) {
                        Log.w(TAG, "No inbound LAN frame for ${silenceMillis}ms while interactive; reconnecting")
                        socket.close()
                        return@launch
                    }
                }
            }
        try {
            while (isActive) {
                val frame =
                    try {
                        input.readFrame()
                    } catch (
                        @Suppress("SwallowedException") e: SocketTimeoutException,
                    ) {
                        continue
                    } ?: break
                lastIncomingMillis.set(SystemClock.elapsedRealtime())
                _incoming.emit(frame)
            }
        } finally {
            latestStateWriter.cancel()
            liveEventWriter.cancel()
            livenessWatchdog.cancel()
        }
    }


    private suspend fun transitionTo(state: ConnectionState) {
        liveEventMutex.withLock {
            liveEventOutgoing.clear()
            _connectionState.value = state
        }
    }

    companion object {
        fun launchIn(
            scope: CoroutineScope,
            context: Context,
            deviceInfo: DeviceInfo,
        ): LanTransport {
            val transport = LanTransport(context, deviceInfo)
            scope.launch { transport.run() }
            return transport
        }
    }
}


private class PhysicalLanSocket(
    val socket: Socket,
    private val connectivityManager: ConnectivityManager? = null,
) : Closeable {
    private val closed = AtomicBoolean(false)
    private val currentSocket = AtomicReference(socket)

    @Volatile private var callback: ConnectivityManager.NetworkCallback? = null

    fun attach(callback: ConnectivityManager.NetworkCallback) {
        this.callback = callback
        if (closed.get()) unregisterCallback(callback)
    }

    fun promote(sslSocket: SSLSocket) {
        currentSocket.set(sslSocket)
        if (closed.get()) runCatching { sslSocket.close() }
    }

    fun closeForLostNetwork(network: Network) {
        Log.i(TAG, "Physical LAN network $network was lost; closing the bound socket")
        close()
    }

    override fun close() {
        if (!closed.compareAndSet(false, true)) return
        callback?.let(::unregisterCallback)
        val active = currentSocket.getAndSet(socket)
        runCatching { active.close() }
        if (active !== socket) runCatching { socket.close() }
    }

    private fun unregisterCallback(callback: ConnectivityManager.NetworkCallback) {
        runCatching { connectivityManager?.unregisterNetworkCallback(callback) }
    }
}

private fun physicalLanNetworkRequest(): NetworkRequest =
    NetworkRequest
        .Builder()
        .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
        .addTransportType(NetworkCapabilities.TRANSPORT_WIFI)
        .addTransportType(NetworkCapabilities.TRANSPORT_ETHERNET)
        .build()




private fun bindToPhysicalNetwork(
    socket: Socket,
    network: Network,
): Boolean =
    try {
        network.bindSocket(socket)
        Log.i(TAG, "Bound LAN socket to physical network $network")
        true
    } catch (e: IOException) {
        Log.w(TAG, "Could not bind LAN socket to physical network; using default route", e)
        false
    }

private suspend fun physicalLanNetwork(context: Context): Network? {
    val connectivityManager = context.getSystemService(ConnectivityManager::class.java)
    return try {
        withTimeoutOrNull(PHYSICAL_NETWORK_LOOKUP_TIMEOUT_MS) {
            suspendCancellableCoroutine { continuation ->
                val callback =
                    object : ConnectivityManager.NetworkCallback() {
                        override fun onAvailable(network: Network) {
                            runCatching { connectivityManager.unregisterNetworkCallback(this) }
                            if (continuation.isActive) continuation.resume(network)
                        }
                    }
                continuation.invokeOnCancellation {
                    runCatching { connectivityManager.unregisterNetworkCallback(callback) }
                }
                connectivityManager.registerNetworkCallback(physicalLanNetworkRequest(), callback)
            }
        }
    } catch (e: SecurityException) {
        Log.w(TAG, "Could not inspect physical networks; using default route", e)
        null
    }
}
