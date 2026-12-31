package com.skeinlink.transportusb

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.ByteArrayOutputStream
import java.io.PipedInputStream
import java.io.PipedOutputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

class UsbPortForwardTest {
    @Test
    fun localEofClosesMuxWithoutWaitingForRemoteEof() =
        runBlocking {
            val closed = CountDownLatch(1)
            val bytes = ByteArrayOutputStream()
            val writer = PipedOutputStream()
            val mux =
                UsbMuxStream(
                    streamId = 3,
                    input = PipedInputStream(writer),
                    onWrite = { bytes.write(it) },
                    onClose = {
                        writer.close()
                        closed.countDown()
                    },
                )
            ServerSocket(0, 1, InetAddress.getLoopbackAddress()).use { listener ->
                Socket(listener.inetAddress, listener.localPort).use { client ->
                    val accepted = listener.accept()
                    val bridge = launch(Dispatchers.IO) { bridgeUsbSocket(accepted, mux) }
                    try {
                        client.getOutputStream().write(byteArrayOf(1, 2, 3))
                        client.shutdownOutput()
                        assertTrue(closed.await(2, TimeUnit.SECONDS))
                        assertArrayEquals(byteArrayOf(1, 2, 3), bytes.toByteArray())
                    } finally {
                        writer.close()
                        bridge.join()
                    }
                }
            }
        }
}
