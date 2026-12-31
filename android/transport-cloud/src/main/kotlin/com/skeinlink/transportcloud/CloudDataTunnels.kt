package com.skeinlink.transportcloud

import android.content.Context
import android.util.Log
import com.skeinlink.core.crypto.BleX25519KeyPair
import com.skeinlink.core.crypto.CloudRendezvous
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import com.skeinlink.core.transport.DataPlaneEndpoints
import com.skeinlink.core.transport.DeliveryPolicy
import com.skeinlink.identity.BlePeerIdentity
import com.skeinlink.identity.BleStaticIdentity
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.isActive
import kotlinx.coroutines.joinAll
import kotlinx.coroutines.launch
import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketException
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.ThreadLocalRandom

internal class CloudDataTunnels(
    private val context: Context,
    private val pairId: String,
    private val endpoint: CloudRelayEndpoint,
    private val expectedPeerKey: ByteArray?,
    private val requestRemoteTunnel: suspend (ByteArray, DeliveryPolicy) -> Unit,
) {
    private val proxyLock = Any()
    private val proxies = mutableListOf<CloudLoopbackProxy>()

    fun open() {
        synchronized(proxyLock) {
            check(proxies.isEmpty()) { "Cloud data tunnels are already open" }
            val remoteStatic =
                expectedPeerKey ?: BlePeerIdentity.pinnedPublicKey(context)
                    ?: throw IOException("Mac cloud identity is not enrolled yet")
            val localStatic = BleStaticIdentity.getOrCreate(context)
            try {
                SPECS.forEach { spec ->
                    proxies +=
                        CloudLoopbackProxy(
                            relayEndpoint = endpoint,
                            pairId = pairId,
                            localStatic = localStatic,
                            remoteStatic = remoteStatic,
                            service = spec.service,
                            remotePort = spec.remotePort,
                            requestRemoteTunnel = requestRemoteTunnel,
                        ).also(CloudLoopbackProxy::open)
                }
            } catch (
                @Suppress("TooGenericExceptionCaught") error: Exception,
            ) {
                proxies.forEach(CloudLoopbackProxy::close)
                proxies.clear()
                throw error
            }
        }
    }

    fun launchIn(scope: CoroutineScope): List<Job> =
        synchronized(proxyLock) { proxies.toList() }.map { proxy ->
            scope.launch {
                try {
                    proxy.run()
                } catch (error: CancellationException) {
                    throw error
                } catch (
                    @Suppress("TooGenericExceptionCaught") error: Exception,
                ) {
                    Log.e(TAG, "Cloud data tunnel stopped unexpectedly", error)
                }
            }
        }

    fun stop() {
        val active =
            synchronized(proxyLock) {
                proxies.toList().also { proxies.clear() }
            }
        active.forEach(CloudLoopbackProxy::close)
        DataPlaneEndpoints.clearCloud()
    }

    private data class Spec(
        val service: String,
        val remotePort: Int,
    )

    private companion object {
        const val TAG = "CloudDataTunnel"
        val SPECS =
            listOf(
                Spec(service = "files", remotePort = 57_997),
                Spec(service = "mirror", remotePort = 57_998),
                Spec(service = "microphone", remotePort = 58_002),
            )
    }
}

internal class CloudLoopbackProxy(
    private val relayEndpoint: CloudRelayEndpoint,
    private val pairId: String,
    private val localStatic: BleX25519KeyPair,
    private val remoteStatic: ByteArray,
    private val service: String,
    private val remotePort: Int,
    private val requestRemoteTunnel: suspend (ByteArray, DeliveryPolicy) -> Unit,
    private val relayTls: CloudRelayTlsConnector = CloudRelayTlsConnector(),
    private val newRelaySocket: () -> Socket = relayTls::createSocket,
    private val connectAndRegisterRelay: (Socket, String) -> Unit = { relay, requestId ->
        relayTls.connect(
            socket = relay,
            endpoint = relayEndpoint,
            connectTimeoutMillis = CONNECT_TIMEOUT_MS,
            handshakeTimeoutMillis = RELAY_HANDSHAKE_TIMEOUT_MS,
        )
        val relayInput = DataInputStream(BufferedInputStream(relay.getInputStream(), BUFFER_SIZE))
        val relayOutput = DataOutputStream(relay.getOutputStream())
        CloudRelayProtocol.register(relayInput, relayOutput) { epoch ->
            CloudRendezvous.credential(
                pairId = pairId,
                localStatic = localStatic,
                remoteStaticPublicRaw = remoteStatic,
                service = service,
                epoch = epoch,
                requestId = requestId,
            )
        }
    },
    private val newRequestId: () -> String = { UUID.randomUUID().toString() },
    private val retryDelay: suspend (Long) -> Unit = { delay(it) },
    private val jitterMillis: (Long) -> Long = ::jitteredCloudTunnelDelay,
    private val attemptFailed: (Throwable) -> Unit = { error ->
        Log.w(TAG, "Cloud tunnel attempt for $remotePort failed", error)
    },
    private val connected: () -> Unit = {
        Log.i(TAG, "Cloud tunnel for $remotePort connected")
    },
    private val opened: (Int) -> Unit = { localPort ->
        Log.i(TAG, "Cloud tunnel for $remotePort listening on 127.0.0.1:$localPort")
    },
) {
    private var serverSocket: ServerSocket? = null
    private val activeSockets = ConcurrentHashMap.newKeySet<Socket>()

    @Volatile private var stopped = true

    @Volatile private var runningJob: Job? = null
    internal val localPort: Int get() = checkNotNull(serverSocket).localPort
    internal val activeSocketCount: Int get() = activeSockets.size

    fun open() {
        check(serverSocket == null) { "Cloud loopback proxy is already open" }
        val server = createCloudLoopbackServerSocket()
        serverSocket = server
        stopped = false
        DataPlaneEndpoints.publishCloud(remotePort, server.localPort)
        opened(server.localPort)
    }

    suspend fun run() {
        val server = checkNotNull(serverSocket)
        runningJob = currentCoroutineContext()[Job]
        var retryDelayMillis = INITIAL_RETRY_DELAY_MS
        try {
            while (!stopped && currentCoroutineContext().isActive) {
                val local = server.accept()
                activeSockets += local
                val succeeded = bridgeOne(local)
                if (succeeded) {
                    retryDelayMillis = INITIAL_RETRY_DELAY_MS
                } else {
                    retryDelay(jitterMillis(retryDelayMillis))
                    currentCoroutineContext().ensureActive()
                    retryDelayMillis = (retryDelayMillis * 2).coerceAtMost(MAX_RETRY_DELAY_MS)
                }
            }
        } catch (error: SocketException) {
            if (!stopped && currentCoroutineContext().isActive) throw error
        } finally {
            runningJob = null
            cleanup()
        }
    }

    fun close() {
        stopped = true
        runningJob?.cancel()
        cleanup()
    }

    private fun cleanup() {
        DataPlaneEndpoints.withdrawCloud(remotePort)
        runCatching { serverSocket?.close() }
        serverSocket = null
        activeSockets.forEach { socket -> runCatching { socket.close() } }
        activeSockets.clear()
    }

    @Suppress("LongMethod")
    private suspend fun bridgeOne(local: Socket): Boolean {
        var relay: Socket? = null
        try {
            val requestId =
                requestCloudDataTunnel(
                    service = service,
                    requestId = newRequestId(),
                    requestRemoteTunnel = requestRemoteTunnel,
                )
            val openedRelay = newRelaySocket()
            relay = openedRelay
            activeSockets += openedRelay
            connectAndRegisterRelay(openedRelay, requestId)
            val relayInput = DataInputStream(BufferedInputStream(openedRelay.getInputStream(), BUFFER_SIZE))
            val relayOutput = DataOutputStream(openedRelay.getOutputStream())
            openedRelay.soTimeout = 0
            connected()
            coroutineScope {
                val closeBoth = {
                    runCatching { local.close() }
                    runCatching { openedRelay.close() }
                    Unit
                }
                val upstream =
                    launch(Dispatchers.IO) {
                        try {
                            if (service == "files") {
                                copyCloudFileStream(local.getInputStream(), relayOutput, closeBoth)
                            } else {
                                local.getInputStream().copyTo(relayOutput, BUFFER_SIZE)
                            }
                        } catch (_: IOException) {
                        }
                    }
                val downstream =
                    launch(Dispatchers.IO) {
                        try {
                            if (service == "files") {
                                copyCloudFileStream(relayInput, local.getOutputStream(), closeBoth)
                            } else {
                                relayInput.copyTo(local.getOutputStream(), BUFFER_SIZE)
                            }
                        } catch (_: IOException) {
                        }
                    }
                upstream.invokeOnCompletion { closeBoth() }
                downstream.invokeOnCompletion { closeBoth() }
                listOf(upstream, downstream).joinAll()
            }
            return true
        } catch (error: CancellationException) {
            throw error
        } catch (
            @Suppress("TooGenericExceptionCaught") error: Exception,
        ) {
            attemptFailed(error)
            return false
        } finally {
            activeSockets -= local
            relay?.let(activeSockets::remove)
            runCatching { local.close() }
            runCatching { relay?.close() }
        }
    }

    private companion object {
        const val TAG = "CloudDataTunnel"
        const val CONNECT_TIMEOUT_MS = 10_000
        const val RELAY_HANDSHAKE_TIMEOUT_MS = 10_000
        const val BUFFER_SIZE = 256 * 1024
        const val INITIAL_RETRY_DELAY_MS = 250L
        const val MAX_RETRY_DELAY_MS = 4_000L
    }
}


@Suppress("CyclomaticComplexMethod", "LoopWithTooManyJumpStatements")
internal suspend fun copyCloudFileStream(
    input: InputStream,
    output: OutputStream,
    closeOnFailure: () -> Unit = {},
) = coroutineScope {
    val chunks = Channel<ByteArray>(capacity = FILE_PIPELINE_CHUNKS)
    val reader =
        launch(Dispatchers.IO) {
            try {
                while (true) {
                    val buffer = ByteArray(FILE_PIPELINE_READ_BYTES)
                    val count = input.read(buffer)
                    if (count < 0) break
                    if (count == 0) continue
                    chunks.send(if (count == buffer.size) buffer else buffer.copyOf(count))
                }
            } finally {
                chunks.close()
            }
        }
    val writer =
        launch(Dispatchers.IO) {
            var carried: ByteArray? = null
            while (true) {
                val first = carried ?: chunks.receiveCatching().getOrNull() ?: break
                carried = null
                val batch = ByteArrayOutputStream(FILE_PIPELINE_BATCH_BYTES)
                batch.write(first)
                while (batch.size() < FILE_PIPELINE_BATCH_BYTES) {
                    val next = chunks.tryReceive().getOrNull() ?: break
                    if (batch.size() + next.size > FILE_PIPELINE_BATCH_BYTES) {
                        carried = next
                        break
                    }
                    batch.write(next)
                }
                output.write(batch.toByteArray())
            }
            output.flush()
        }
    reader.invokeOnCompletion { error -> if (error != null) closeOnFailure() }
    writer.invokeOnCompletion { error -> if (error != null) closeOnFailure() }
    listOf(reader, writer).joinAll()
}

internal fun jitteredCloudTunnelDelay(
    baseMillis: Long,
    randomLong: (Long, Long) -> Long = { origin, bound -> ThreadLocalRandom.current().nextLong(origin, bound) },
): Long {
    require(baseMillis > 0)
    val lowerBound = (baseMillis / 2).coerceAtLeast(1)
    return randomLong(lowerBound, baseMillis + 1)
}


internal fun createCloudLoopbackServerSocket(): ServerSocket =
    ServerSocket().apply {
        reuseAddress = true
        bind(InetSocketAddress(InetAddress.getByName("127.0.0.1"), 0), 1)
    }

private const val FILE_PIPELINE_READ_BYTES = 64 * 1024
private const val FILE_PIPELINE_BATCH_BYTES = 256 * 1024
private const val FILE_PIPELINE_CHUNKS = 32

internal suspend fun requestCloudDataTunnel(
    service: String,
    requestId: String = UUID.randomUUID().toString(),
    requestRemoteTunnel: suspend (ByteArray, DeliveryPolicy) -> Unit,
): String {
    requestRemoteTunnel(
        MessageCodec.encode(Message.DataTunnelOpen(service, requestId)),
        DeliveryPolicy.LIVE_EVENT,
    )
    return requestId
}
