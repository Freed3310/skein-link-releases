package com.skeinlink.transportcloud

import com.skeinlink.core.crypto.BleX25519
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import com.skeinlink.core.transport.DeliveryPolicy
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withTimeout
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import kotlin.concurrent.thread

class CloudDataTunnelsTest {
    @Test
    fun `file stream reads ahead and coalesces nested TLS records without changing bytes`() =
        runBlocking {
            val payload = ByteArray(1024 * 1024) { index -> index.toByte() }
            val readAheadReached = CountDownLatch(1)
            val firstWriteStarted = CountDownLatch(1)
            val releaseFirstWrite = CountDownLatch(1)
            val input =
                object : InputStream() {
                    private var offset = 0

                    override fun read(): Int = error("single-byte reads are not expected")

                    override fun read(
                        target: ByteArray,
                        targetOffset: Int,
                        length: Int,
                    ): Int {
                        if (offset == payload.size) return -1
                        val count = minOf(length, 16 * 1024, payload.size - offset)
                        payload.copyInto(target, targetOffset, offset, offset + count)
                        offset += count
                        if (offset >= payload.size / 2) readAheadReached.countDown()
                        return count
                    }
                }
            val received = ByteArrayOutputStream(payload.size)
            val writeSizes = mutableListOf<Int>()
            val output =
                object : OutputStream() {
                    override fun write(value: Int) = error("single-byte writes are not expected")

                    override fun write(
                        source: ByteArray,
                        sourceOffset: Int,
                        length: Int,
                    ) {
                        if (writeSizes.isEmpty()) {
                            firstWriteStarted.countDown()
                            assertTrue(releaseFirstWrite.await(2, TimeUnit.SECONDS))
                        }
                        writeSizes += length
                        received.write(source, sourceOffset, length)
                    }
                }

            val copy = launch(Dispatchers.IO) { copyCloudFileStream(input, output) }
            assertTrue(firstWriteStarted.await(2, TimeUnit.SECONDS))
            assertTrue(readAheadReached.await(2, TimeUnit.SECONDS))
            releaseFirstWrite.countDown()
            withTimeout(2_000) { copy.join() }

            assertTrue(writeSizes.any { it > 16 * 1024 })
            assertTrue(writeSizes.all { it <= 256 * 1024 })
            assertTrue(payload.contentEquals(received.toByteArray()))
        }

    @Test
    fun `local data demand sends one shot control request`() =
        runBlocking {
            var requested: Message.DataTunnelOpen? = null
            val requestId =
                requestCloudDataTunnel(service = "mirror", requestId = "request-1") { frame, policy ->
                    assertEquals(DeliveryPolicy.LIVE_EVENT, policy)
                    requested = MessageCodec.decode(frame) as Message.DataTunnelOpen
                }

            assertEquals(Message.DataTunnelOpen("mirror", "request-1"), requested)
            assertEquals("request-1", requestId)
        }

    @Test
    fun `loopback proxy accepts the IPv4 endpoint published to feature clients`() {
        createCloudLoopbackServerSocket().use { server ->
            assertEquals("127.0.0.1", server.inetAddress.hostAddress)

            Socket().use { client ->
                client.connect(InetSocketAddress("127.0.0.1", server.localPort), 1_000)
                server.accept().use { accepted ->
                    assertTrue(accepted.isConnected)
                }
            }
        }
    }

    @Test
    fun `registration failure closes local socket and next accept succeeds`() =
        runBlocking {
            ServerSocket(0).use { relayServer ->
                val acceptedRelays = ConcurrentHashMap.newKeySet<Socket>()
                val relayWorker =
                    thread(isDaemon = true) {
                        repeat(2) { acceptedRelays += relayServer.accept() }
                    }
                val attempts = AtomicInteger()
                val secondAttempt = CountDownLatch(1)
                val delays = mutableListOf<Long>()
                val proxy =
                    testProxy(
                        newRelaySocket = { Socket("127.0.0.1", relayServer.localPort) },
                        connectAndRegisterRelay = { _, _ ->
                            if (attempts.incrementAndGet() == 1) throw IOException("registration rejected")
                            secondAttempt.countDown()
                        },
                        retryDelay = { delays += it },
                    )
                proxy.open()
                val runner = launch(Dispatchers.IO) { proxy.run() }
                val first = Socket("127.0.0.1", proxy.localPort).apply { soTimeout = 2_000 }
                val second = Socket()
                try {
                    assertEquals(-1, first.getInputStream().read())
                    second.connect(InetSocketAddress("127.0.0.1", proxy.localPort), 2_000)
                    assertTrue(secondAttempt.await(2, TimeUnit.SECONDS))
                    assertEquals(listOf(250L), delays)
                } finally {
                    first.close()
                    second.close()
                    proxy.close()
                    withTimeout(2_000) { runner.join() }
                    relayServer.close()
                    acceptedRelays.forEach(Socket::close)
                    relayWorker.join(2_000)
                }
                assertEquals(0, proxy.activeSocketCount)
            }
        }

    @Test
    fun `stop closes sockets while relay connect is blocked`() =
        runBlocking {
            val enteredConnect = CountDownLatch(1)
            val proxy =
                testProxy(
                    connectAndRegisterRelay = { relay, _ ->
                        enteredConnect.countDown()
                        while (!relay.isClosed) Thread.sleep(1)
                        throw IOException("closed during connect")
                    },
                )
            proxy.open()
            val runner = launch(Dispatchers.IO) { proxy.run() }
            val local = Socket("127.0.0.1", proxy.localPort).apply { soTimeout = 2_000 }
            assertTrue(enteredConnect.await(2, TimeUnit.SECONDS))

            proxy.close()

            assertEquals(-1, local.getInputStream().read())
            local.close()
            withTimeout(2_000) { runner.join() }
            assertEquals(0, proxy.activeSocketCount)
        }

    @Test
    fun `stop cancels retry backoff and withdraws accepted socket`() =
        runBlocking {
            val enteredBackoff = CountDownLatch(1)
            val proxy =
                testProxy(
                    connectAndRegisterRelay = { _, _ -> throw IOException("connect failed") },
                    retryDelay = {
                        enteredBackoff.countDown()
                        suspendCancellableCoroutine { }
                    },
                )
            proxy.open()
            val runner = launch(Dispatchers.IO) { proxy.run() }
            val local = Socket("127.0.0.1", proxy.localPort).apply { soTimeout = 2_000 }
            assertTrue(enteredBackoff.await(2, TimeUnit.SECONDS))

            proxy.close()

            assertEquals(-1, local.getInputStream().read())
            local.close()
            withTimeout(2_000) { runner.join() }
            assertEquals(0, proxy.activeSocketCount)
        }

    @Test
    fun `retry jitter stays inside bounded half-open range`() {
        assertEquals(500L, jitteredCloudTunnelDelay(1_000) { origin, _ -> origin })
        assertEquals(1_000L, jitteredCloudTunnelDelay(1_000) { _, bound -> bound - 1 })
    }

    private fun testProxy(
        newRelaySocket: () -> Socket = ::Socket,
        connectAndRegisterRelay: (Socket, String) -> Unit,
        retryDelay: suspend (Long) -> Unit = { delay(it) },
    ): CloudLoopbackProxy {
        val localIdentity = BleX25519.generateKeyPair()
        val remoteIdentity = BleX25519.generateKeyPair()
        return CloudLoopbackProxy(
            relayEndpoint = CloudRelayEndpoint("relay.invalid"),
            pairId = "pair-test",
            localStatic = localIdentity,
            remoteStatic = remoteIdentity.publicKeyRaw,
            service = "files",
            remotePort = 59_997,
            requestRemoteTunnel = { _, _ -> },
            newRelaySocket = newRelaySocket,
            connectAndRegisterRelay = connectAndRegisterRelay,
            retryDelay = retryDelay,
            jitterMillis = { it },
            attemptFailed = {},
            connected = {},
            opened = {},
        )
    }
}
