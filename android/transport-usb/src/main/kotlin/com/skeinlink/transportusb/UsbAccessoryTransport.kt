package com.skeinlink.transportusb

import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.hardware.usb.UsbAccessory
import android.hardware.usb.UsbManager
import android.os.Build
import android.os.ParcelFileDescriptor
import android.util.Log
import com.skeinlink.core.transport.BoundedFrameQueue
import com.skeinlink.core.transport.ConnectionState
import com.skeinlink.core.transport.DeliveryPolicy
import com.skeinlink.core.transport.LatestFrameSlot
import com.skeinlink.core.transport.MuxFrame
import com.skeinlink.core.transport.ReconnectSignal
import com.skeinlink.core.transport.SecureStreamSession
import com.skeinlink.core.transport.Transport
import com.skeinlink.core.transport.TransportKind
import com.skeinlink.core.transport.TransportQuality
import com.skeinlink.core.transport.UsbAccessoryProtocol
import com.skeinlink.identity.BleStaticIdentity
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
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
import java.io.FileInputStream
import java.io.FileOutputStream
import java.io.FilterInputStream
import java.io.IOException
import java.io.InputStream
import java.io.PipedInputStream
import java.io.PipedOutputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketTimeoutException
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicInteger
import kotlin.concurrent.thread

private const val ADB_PORT = 58004
private const val ACCEPT_MS = 2_000
private const val HANDSHAKE_MS = 10_000
private const val TAG = "UsbAccessoryTransport"
private const val ATTACH_POLL_INTERVAL_MS = 30_000L
private const val RECONNECT_DELAY_MS = 1_000L
private const val LIVE_EVENT_QUEUE_CAPACITY = 64
private const val IO_BUFFER_BYTES = 16 * 1024
private const val STREAM_BUFFER_BYTES = 256 * 1024
private const val STREAM_PENDING_BYTES = 512 * 1024
private const val PERMISSION_ACTION = "com.skeinlink.transportusb.USB_PERMISSION"
private const val USB_STATE_ACTION = "android.hardware.usb.action.USB_STATE"

internal class NoAvailableInputStream(
    delegate: InputStream,
) : FilterInputStream(delegate) {
    override fun available(): Int = 0
}

private class UsbAccessoryEvents(
    private val context: Context,
    private val usbManager: UsbManager?,
    private val reconnectRequests: ReconnectSignal,
    private val activeDescriptor: () -> ParcelFileDescriptor?,
) {
    suspend fun repeatSession(
        adb: Boolean,
        connect: suspend (UsbAccessory?) -> Unit,
    ) {
        while (currentCoroutineContext().isActive) {
            val before = reconnectRequests.requests.value
            try {
                if (!adb) {
                    connect(awaitAccessory())
                } else if (adbConnected()) {
                    connect(null)
                }
            } catch (e: CancellationException) {
                throw e
            } catch (
                @Suppress("TooGenericExceptionCaught") e: Exception,
            ) {
                currentCoroutineContext().ensureActive()
                Log.w(TAG, "USB session ended (adb=$adb)", e)
            }
            val wait = if (adb && !adbConnected()) ATTACH_POLL_INTERVAL_MS else RECONNECT_DELAY_MS
            reconnectRequests.awaitChange(before, wait)
        }
    }

    suspend fun acceptAdb(): Socket? =
        ServerSocket(ADB_PORT, 1, InetAddress.getByName("127.0.0.1")).use { server ->
            server.soTimeout = ACCEPT_MS
            while (currentCoroutineContext().isActive && adbConnected()) {
                try {
                    return@use server.accept()
                } catch (_: SocketTimeoutException) {
                }
            }
            null
        }

    private fun adbConnected(): Boolean {
        val state = context.registerReceiver(null, IntentFilter(USB_STATE_ACTION))
        return state?.getBooleanExtra("configured", false) == true && state.getBooleanExtra("adb", false)
    }

    suspend fun awaitAccessory(): UsbAccessory {
        var permissionRequested = false
        var loggedEmpty = false
        while (true) {
            val before = reconnectRequests.requests.value
            currentCoroutineContext().ensureActive()
            val accessories = usbManager?.accessoryList
            val accessory = accessories?.firstOrNull()
            if (accessory == null) {
                if (!loggedEmpty) {
                    Log.i(TAG, "No USB accessory yet (list size=${accessories?.size ?: 0}); waiting")
                    loggedEmpty = true
                }
            } else {
                loggedEmpty = false
                if (usbManager.hasPermission(accessory)) return accessory
                if (!permissionRequested) {
                    permissionRequested = true
                    Log.i(TAG, "Requesting permission for ${accessory.manufacturer}/${accessory.model}")
                    requestPermission(accessory)
                }
            }
            reconnectRequests.awaitChange(before, ATTACH_POLL_INTERVAL_MS)
        }
    }

    fun registerReceiver(): BroadcastReceiver {
        val receiver =
            object : BroadcastReceiver() {
                override fun onReceive(
                    context: Context,
                    intent: Intent,
                ) {
                    reconnectRequests.request()
                    if (intent.action != UsbManager.ACTION_USB_ACCESSORY_DETACHED) return
                    val descriptor = activeDescriptor() ?: return
                    Log.i(TAG, "USB accessory detached; closing active descriptor")
                    thread(name = "SkeinLink-USB-detach", isDaemon = true) {
                        runCatching { descriptor.close() }
                            .onFailure { Log.w(TAG, "Could not close detached USB descriptor", it) }
                    }
                }
            }
        val filter =
            IntentFilter(UsbManager.ACTION_USB_ACCESSORY_DETACHED).apply {
                addAction(UsbManager.ACTION_USB_ACCESSORY_ATTACHED)
                addAction(USB_STATE_ACTION)
                addAction(PERMISSION_ACTION)
            }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            context.registerReceiver(receiver, filter, Context.RECEIVER_NOT_EXPORTED)
        } else {
            @Suppress("UnspecifiedRegisterReceiverFlag")
            context.registerReceiver(receiver, filter)
        }
        return receiver
    }

    fun requestPermission(accessory: UsbAccessory) {
        val intent = Intent(PERMISSION_ACTION).setPackage(context.packageName)
        val pendingIntent =
            PendingIntent.getBroadcast(
                context,
                0,
                intent,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
            )
        usbManager?.requestPermission(accessory, pendingIntent)
    }
}


class UsbAccessoryTransport(
    private val context: Context,
    private val expectedPeerKey: ByteArray? = null,
) : Transport {
    override val kind = TransportKind.USB


    override val maxPayload = Int.MAX_VALUE

    override var quality: TransportQuality = TransportQuality.UNKNOWN
        private set

    private val _connectionState = MutableStateFlow(ConnectionState.DISCONNECTED)
    override val connectionState: StateFlow<ConnectionState> = _connectionState.asStateFlow()

    private val _incoming = MutableSharedFlow<ByteArray>(extraBufferCapacity = 64)
    override val incoming: Flow<ByteArray> = _incoming.asSharedFlow()

    private val latestStateOutgoing = LatestFrameSlot()
    private val liveEventOutgoing = BoundedFrameQueue(LIVE_EVENT_QUEUE_CAPACITY)
    private val liveEventMutex = Mutex()

    private val usbManager = context.getSystemService(UsbManager::class.java)

    @Volatile private var activeDescriptor: ParcelFileDescriptor? = null

    @Volatile private var adbSocket: Socket? = null
    val reconnectRequests = ReconnectSignal()
    private val accessoryEvents = UsbAccessoryEvents(context, usbManager, reconnectRequests) { activeDescriptor }


    @Volatile private var activeSession: SecureStreamSession? = null
    private val sessionOwner = Mutex()
    private val outputMutex = Mutex()


    private val streamSinks = ConcurrentHashMap<Int, IncomingMuxStreamSink>()


    private val sessionSinks = ConcurrentHashMap.newKeySet<IncomingMuxStreamSink>()
    private val streamLifecycleLock = Any()
    private var activeStreamScope: CoroutineScope? = null
    private val nextStreamId = AtomicInteger(MuxFrame.firstStreamId(isInitiator = false))


    suspend fun openStream(remotePort: Int): UsbMuxStream {
        val id = nextStreamId.getAndAdd(2)
        lateinit var sink: IncomingMuxStreamSink
        val source =
            synchronized(streamLifecycleLock) {
                val streamScope = activeStreamScope ?: throw IOException("USB session is not established")
                val pipe = PipedOutputStream()
                sink =
                    IncomingMuxStreamSink(
                        sink = pipe,
                        scope = streamScope,
                        maxPendingBytes = STREAM_PENDING_BYTES,
                        onTerminated = { sessionSinks.remove(sink) },
                        onWriteFailure = { error -> closeFailedStream(id, sink, error) },
                    )
                sessionSinks += sink
                streamSinks[id] = sink
                PipedInputStream(pipe, STREAM_BUFFER_BYTES)
            }
        val port = byteArrayOf((remotePort ushr 8).toByte(), remotePort.toByte())
        var opened = false
        try {
            sendMux(MuxFrame.KIND_OPEN, id, port)
            opened = true
        } finally {
            if (!opened) {
                streamSinks.remove(id, sink)
                sink.abort()
            }
        }
        return UsbMuxStream(
            streamId = id,
            input = source,
            onWrite = { bytes ->
                if (streamSinks[id] !== sink) throw IOException("USB stream closed")
                sendMux(MuxFrame.KIND_DATA, id, bytes)
            },
            onClose = {
                if (streamSinks.remove(id, sink)) {
                    sink.abort()
                    sendMux(MuxFrame.KIND_CLOSE, id, ByteArray(0))
                }
            },
        )
    }

    private fun closeFailedStream(
        id: Int,
        sink: IncomingMuxStreamSink,
        error: Throwable,
    ) {
        if (!streamSinks.remove(id, sink)) return
        Log.d(TAG, "Cable stream $id consumer stopped: ${error.message}")
        sink.abort()
        synchronized(streamLifecycleLock) { activeStreamScope }?.launch {
            runCatching { sendMux(MuxFrame.KIND_CLOSE, id, ByteArray(0)) }
        }
    }

    private fun closeAllStreamSinks() {
        val sinks =
            synchronized(streamLifecycleLock) {
                activeStreamScope = null
                sessionSinks.toList().also {
                    sessionSinks.clear()
                    streamSinks.clear()
                }
            }
        sinks.forEach { it.abort() }
    }

    private suspend fun sendMux(
        kind: Byte,
        streamId: Int,
        payload: ByteArray,
    ) {
        val session = activeSession ?: throw IOException("USB session is not established")
        outputMutex.withLock { session.writeFrame(MuxFrame.encode(kind, streamId, payload)) }
    }

    override suspend fun send(
        frame: ByteArray,
        deliveryPolicy: DeliveryPolicy,
    ) {
        when (deliveryPolicy) {
            DeliveryPolicy.LATEST_STATE -> latestStateOutgoing.offer(frame)
            DeliveryPolicy.LIVE_EVENT ->
                liveEventMutex.withLock {
                    if (_connectionState.value == ConnectionState.CONNECTED) {
                        liveEventOutgoing.send(frame)
                    }
                }
        }
    }


    fun stop() {
        val socket = adbSocket
        val descriptor = activeDescriptor
        if (socket == null && descriptor == null) return
        thread(name = "SkeinLink-USB-close", isDaemon = true) {
            try {
                socket?.close()
                descriptor?.close()
            } catch (e: IOException) {
                Log.w(TAG, "Could not close USB accessory descriptor", e)
            }
        }
    }


    suspend fun run() {
        Log.i(TAG, "USB transport started; usbManager=${if (usbManager == null) "null" else "ok"}")
        val detachReceiver = accessoryEvents.registerReceiver()
        try {
            coroutineScope {
                if (expectedPeerKey?.size == 32) launch { accessoryEvents.repeatSession(true, ::openAndPump) }
                accessoryEvents.repeatSession(false, ::openAndPump)
            }
        } finally {
            runCatching { context.unregisterReceiver(detachReceiver) }
        }
    }

    private suspend fun openAndPump(accessory: UsbAccessory?) {
        suspend fun runSession(
            input: DataInputStream,
            output: DataOutputStream,
        ) {
            val session =
                SecureStreamSession.handshake(
                    input = input,
                    output = output,
                    localStatic = BleStaticIdentity.getOrCreate(context),
                    isInitiator = false,
                    expectedRemoteStaticPublicKey = expectedPeerKey,
                )
            currentCoroutineContext().ensureActive()
            if (!sessionOwner.tryLock()) throw IOException("USB session already active")
            try {
                if (accessory == null) adbSocket?.soTimeout = 0
                activeSession = session
                quality = TransportQuality.EXCELLENT
                pump(session) {
                    transitionTo(ConnectionState.CONNECTED)
                    Log.i(TAG, "USB session established via ${if (accessory != null) "AOA" else "ADB"}")
                }
            } finally {
                activeSession = null
                closeAllStreamSinks()
                quality = TransportQuality.UNKNOWN
                try {
                    transitionTo(ConnectionState.DISCONNECTED)
                } finally {
                    sessionOwner.unlock()
                }
            }
        }

        withContext(Dispatchers.IO) {
            if (accessory == null) {
                val socket = accessoryEvents.acceptAdb() ?: return@withContext
                adbSocket = socket
                try {
                    socket.use {
                        currentCoroutineContext().ensureActive()
                        it.soTimeout = HANDSHAKE_MS
                        runSession(
                            DataInputStream(BufferedInputStream(it.getInputStream())),
                            DataOutputStream(BufferedOutputStream(it.getOutputStream())),
                        )
                    }
                } finally {
                    adbSocket = null
                }
                return@withContext
            }
            val descriptor =
                usbManager?.openAccessory(accessory)
                    ?: throw IOException("USB accessory could not be opened (revoked or already detached)")
            activeDescriptor = descriptor
            try {
                descriptor.use {
                    val input =
                        DataInputStream(
                            BufferedInputStream(
                                NoAvailableInputStream(FileInputStream(it.fileDescriptor)),
                                IO_BUFFER_BYTES,
                            ),
                        )
                    val output =
                        DataOutputStream(BufferedOutputStream(FileOutputStream(it.fileDescriptor), IO_BUFFER_BYTES))

                    runSession(input, output)
                }
            } finally {
                activeDescriptor = null
            }
        }
    }

    private suspend fun pump(
        session: SecureStreamSession,
        onReady: suspend () -> Unit,
    ) = coroutineScope {
        synchronized(streamLifecycleLock) { activeStreamScope = this }
        onReady()
        val latestStateWriter =
            launch {
                latestStateOutgoing.consumeEach { frame ->
                    outputMutex.withLock { session.writeFrame(MuxFrame.control(frame)) }
                }
            }
        val liveEventWriter =
            launch {
                liveEventOutgoing.consumeEach { frame ->
                    outputMutex.withLock { session.writeFrame(MuxFrame.control(frame)) }
                }
            }
        try {
            while (isActive) {
                val frame = session.readFrame() ?: break
                val muxed = MuxFrame.decode(frame)
                when (muxed.kind) {
                    MuxFrame.KIND_CONTROL -> _incoming.emit(muxed.payload)
                    MuxFrame.KIND_DATA ->
                        streamSinks[muxed.streamId]?.let { sink ->
                            if (!sink.offer(muxed.payload) && streamSinks.remove(muxed.streamId, sink)) {
                                Log.w(TAG, "Cable stream ${muxed.streamId} exceeded its pending byte limit")
                                sink.abort()
                                launch {
                                    runCatching {
                                        sendMux(MuxFrame.KIND_CLOSE, muxed.streamId, ByteArray(0))
                                    }
                                }
                            }
                        }
                    MuxFrame.KIND_CLOSE -> streamSinks.remove(muxed.streamId)?.finish()
                    else -> Log.d(TAG, "Ignoring mux frame kind=${muxed.kind} stream=${muxed.streamId}")
                }
            }
        } finally {
            closeAllStreamSinks()
            latestStateWriter.cancel()
            liveEventWriter.cancel()
        }
    }


    private suspend fun transitionTo(state: ConnectionState) {
        liveEventMutex.withLock {
            liveEventOutgoing.clear()
            _connectionState.value = state
        }
    }

    companion object {

        const val MANUFACTURER = UsbAccessoryProtocol.MANUFACTURER
        const val MODEL = UsbAccessoryProtocol.MODEL

        fun launchIn(
            scope: CoroutineScope,
            context: Context,
        ): UsbAccessoryTransport {
            val transport = UsbAccessoryTransport(context)
            scope.launch { transport.run() }
            return transport
        }
    }
}
