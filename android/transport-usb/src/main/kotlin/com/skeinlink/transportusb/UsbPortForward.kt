package com.skeinlink.transportusb

import android.util.Log
import com.skeinlink.core.transport.CableEndpoints
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket

private const val TAG = "UsbPortForward"
private const val COPY_BUFFER_BYTES = 32 * 1024
private const val BACKLOG = 8

class UsbPortForward(
    private val transport: UsbAccessoryTransport,
    private val scope: CoroutineScope,
) {
    private val listeners = mutableMapOf<Int, ServerSocket>()

    fun start(remotePort: Int): Int? =
        synchronized(listeners) {
            // Для одного порта на телефоне достаточно одного слушателя.
            val existingPort = CableEndpoints.localPortFor(remotePort)
            if (existingPort != null) {
                existingPort
            } else {
                val server =
                    try {
                        ServerSocket(0, BACKLOG, InetAddress.getByName("127.0.0.1"))
                    } catch (e: java.io.IOException) {
                        Log.w(TAG, "Could not bind a local forward for $remotePort", e)
                        null
                    }
                server?.let {
                    CableEndpoints.publish(remotePort, it.localPort)
                    Log.i(TAG, "Forwarding 127.0.0.1:${it.localPort} to peer port $remotePort over the cable")
                    listeners[remotePort] = it
                    scope.launch(Dispatchers.IO) { serve(it, remotePort) }
                    it.localPort
                }
            }
        }

    fun stopAll() {
        synchronized(listeners) {
            listeners.values.forEach { server -> copyQuietly { server.close() } }
            listeners.clear()
            CableEndpoints.clear()
        }
    }

    private suspend fun serve(
        server: ServerSocket,
        remotePort: Int,
    ) {
        try {
            server.use {
                while (true) {
                    val socket = withContext(Dispatchers.IO) { it.accept() }
                    scope.launch(Dispatchers.IO) { bridge(socket, remotePort) }
                }
            }
        } catch (
            @Suppress("TooGenericExceptionCaught") e: Exception,
        ) {
            Log.i(TAG, "Port forward for $remotePort stopped: ${e.message}")
        } finally {
            synchronized(listeners) {
                if (listeners.remove(remotePort, server)) CableEndpoints.withdraw(remotePort)
            }
        }
    }


    private suspend fun bridge(
        socket: Socket,
        remotePort: Int,
    ) {
        val stream =
            try {
                transport.openStream(remotePort)
            } catch (
                @Suppress("TooGenericExceptionCaught") e: Exception,
            ) {
                Log.w(TAG, "Could not open a cable stream", e)
                runCatching { socket.close() }
                return
            }
        try {
            bridgeUsbSocket(socket, stream)
        } catch (
            @Suppress("TooGenericExceptionCaught") e: Exception,
        ) {
            Log.i(TAG, "Cable stream ${stream.streamId} ended: ${e.message}")
        } finally {
            runCatching { stream.close() }
        }
    }
}


private inline fun copyQuietly(body: () -> Unit) {
    try {
        body()
    } catch (e: java.io.IOException) {
        Log.d(TAG, "Stream copy finished: ${e.message}")
    }
}

internal suspend fun bridgeUsbSocket(
    socket: Socket,
    stream: UsbMuxStream,
) {
    socket.use { open ->
        coroutineScope {
            val toCable =
                launch(Dispatchers.IO) {
                    copyQuietly {
                        val buffer = ByteArray(COPY_BUFFER_BYTES)
                        while (true) {
                            val read = open.getInputStream().read(buffer)
                            if (read <= 0) break
                            stream.write(buffer.copyOf(read))
                        }
                    }
                    copyQuietly { stream.close() }
                }
            copyQuietly { stream.input.copyTo(open.getOutputStream(), COPY_BUFFER_BYTES) }
            open.close()
            toCable.cancelAndJoin()
        }
    }
}
