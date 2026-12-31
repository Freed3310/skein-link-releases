package com.skeinlink.cloudrelay

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.DataInputStream
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketException
import java.nio.ByteBuffer
import kotlin.concurrent.thread

class RelayServerTest {
    @Test
    fun `incomplete registration is closed after hard timeout`() {
        RelayServer(ServerSocket(0), testLimits(registrationTimeoutMillis = 100)).use { relay ->
            val worker = thread(isDaemon = true) { relay.serveForever() }
            Socket("127.0.0.1", relay.port).use { client ->
                client.soTimeout = 2_000
                readHello(client)
                val closed = runCatching { client.getInputStream().read() }.getOrDefault(-1)
                assertEquals(-1, closed)
            }
            relay.close()
            worker.join(1_000)
        }
    }

    @Test
    fun `pending pair quota rejects a new channel without breaking admitted channel`() {
        RelayServer(ServerSocket(0), testLimits(maxPendingPairs = 1)).use { relay ->
            val worker = thread(isDaemon = true) { relay.serveForever() }
            val admittedChannel = ByteArray(RelayProtocol.CHANNEL_ID_BYTES) { 0x51 }
            val rejectedChannel = ByteArray(RelayProtocol.CHANNEL_ID_BYTES) { 0x52 }
            val admittedMac = Socket("127.0.0.1", relay.port).apply { soTimeout = 2_000 }
            val rejectedMac = Socket("127.0.0.1", relay.port).apply { soTimeout = 2_000 }
            val admittedAndroid = Socket("127.0.0.1", relay.port).apply { soTimeout = 2_000 }
            try {
                register(admittedMac, RelayProtocol.ROLE_MAC, admittedChannel)
                register(rejectedMac, RelayProtocol.ROLE_MAC, rejectedChannel)
                assertEquals(-1, rejectedMac.getInputStream().read())
                register(admittedAndroid, RelayProtocol.ROLE_ANDROID, admittedChannel)
                assertEquals(RelayProtocol.READY, admittedMac.getInputStream().read())
                assertEquals(RelayProtocol.READY, admittedAndroid.getInputStream().read())
            } finally {
                listOf(admittedMac, rejectedMac, admittedAndroid).forEach(Socket::close)
                relay.close()
                worker.join(1_000)
            }
        }
    }

    @Test
    fun `registration rate limit rejects excess attempts without displacing admitted client`() {
        RelayServer(ServerSocket(0), testLimits(registrationsPerMinutePerIp = 1)).use { relay ->
            val worker = thread(isDaemon = true) { relay.serveForever() }
            val channel = ByteArray(RelayProtocol.CHANNEL_ID_BYTES) { 0x61 }
            val admitted = Socket("127.0.0.1", relay.port).apply { soTimeout = 2_000 }
            val rejected = Socket("127.0.0.1", relay.port).apply { soTimeout = 2_000 }
            try {
                register(admitted, RelayProtocol.ROLE_MAC, channel)
                register(rejected, RelayProtocol.ROLE_ANDROID, channel)

                assertEquals(-1, rejected.getInputStream().read())
                assertTrue(admitted.isConnected && !admitted.isClosed)
            } finally {
                admitted.close()
                rejected.close()
                relay.close()
                worker.join(1_000)
            }
        }
    }

    @Test
    fun `per ip connection limit closes excess sockets`() {
        RelayServer(ServerSocket(0), testLimits(maxConnectionsPerIp = 1)).use { relay ->
            val worker = thread(isDaemon = true) { relay.serveForever() }
            val admitted = Socket("127.0.0.1", relay.port).apply { soTimeout = 2_000 }
            val rejected = Socket("127.0.0.1", relay.port).apply { soTimeout = 2_000 }
            try {
                assertEquals(-1, rejected.getInputStream().read())
                assertTrue(admitted.isConnected && !admitted.isClosed)
            } finally {
                admitted.close()
                rejected.close()
                relay.close()
                worker.join(1_000)
            }
        }
    }

    @Test
    fun `per ip pending quota preserves capacity for other addresses`() {
        RelayServer(ServerSocket(0), testLimits(maxPendingPairsPerIp = 1)).use { relay ->
            val worker = thread(isDaemon = true) { relay.serveForever() }
            val admittedProof = ByteArray(RelayProtocol.PROOF_BYTES) { 0x41 }
            val rejectedProof = ByteArray(RelayProtocol.PROOF_BYTES) { 0x42 }
            val admittedMac = Socket("127.0.0.1", relay.port).apply { soTimeout = 2_000 }
            val rejectedMac = Socket("127.0.0.1", relay.port).apply { soTimeout = 2_000 }
            val admittedAndroid = Socket("127.0.0.1", relay.port).apply { soTimeout = 2_000 }
            try {
                register(admittedMac, RelayProtocol.ROLE_MAC, admittedProof)
                register(rejectedMac, RelayProtocol.ROLE_MAC, rejectedProof)
                assertTrue("Second pending channel from one IP must be rejected", rejectedMac.isRejected())

                register(admittedAndroid, RelayProtocol.ROLE_ANDROID, admittedProof)
                assertEquals(RelayProtocol.READY, admittedMac.getInputStream().read())
                assertEquals(RelayProtocol.READY, admittedAndroid.getInputStream().read())
            } finally {
                listOf(admittedMac, rejectedMac, admittedAndroid).forEach(Socket::close)
                relay.close()
                worker.join(1_000)
            }
        }
    }

    @Test
    fun `per ip active quota cannot consume the global active pool`() {
        RelayServer(ServerSocket(0), testLimits(maxActivePairsPerIp = 1)).use { relay ->
            val worker = thread(isDaemon = true) { relay.serveForever() }
            val admittedProof = ByteArray(RelayProtocol.PROOF_BYTES) { 0x43 }
            val rejectedProof = ByteArray(RelayProtocol.PROOF_BYTES) { 0x44 }
            val firstMac = Socket("127.0.0.1", relay.port).apply { soTimeout = 2_000 }
            val firstAndroid = Socket("127.0.0.1", relay.port).apply { soTimeout = 2_000 }
            val secondMac = Socket("127.0.0.1", relay.port).apply { soTimeout = 2_000 }
            val secondAndroid = Socket("127.0.0.1", relay.port).apply { soTimeout = 2_000 }
            val sockets = listOf(firstMac, firstAndroid, secondMac, secondAndroid)
            try {
                register(firstMac, RelayProtocol.ROLE_MAC, admittedProof)
                register(firstAndroid, RelayProtocol.ROLE_ANDROID, admittedProof)
                assertEquals(RelayProtocol.READY, firstMac.getInputStream().read())
                assertEquals(RelayProtocol.READY, firstAndroid.getInputStream().read())

                register(secondMac, RelayProtocol.ROLE_MAC, rejectedProof)
                register(secondAndroid, RelayProtocol.ROLE_ANDROID, rejectedProof)
                assertTrue("Second active pair from one IP must be rejected", secondMac.isRejected())

                val payload = byteArrayOf(7, 6, 5)
                firstMac.getOutputStream().apply {
                    write(payload)
                    flush()
                }
                assertArrayEquals(payload, firstAndroid.getInputStream().readNBytes(payload.size))
            } finally {
                sockets.forEach(Socket::close)
                relay.close()
                worker.join(1_000)
            }
        }
    }

    @Test
    fun `per ip quota counts one authenticated pair across its services`() {
        RelayServer(ServerSocket(0), testLimits(maxActivePairsPerIp = 1)).use { relay ->
            val worker = thread(isDaemon = true) { relay.serveForever() }
            val pairSeed = ByteArray(12) { 0x31 }
            val sockets = List(6) { Socket("127.0.0.1", relay.port).apply { soTimeout = 2_000 } }
            try {
                register(sockets[0], RelayProtocol.ROLE_MAC, ByteArray(11) { 0x41 }, pairSeed = pairSeed)
                register(sockets[1], RelayProtocol.ROLE_ANDROID, ByteArray(11) { 0x41 }, pairSeed = pairSeed)
                register(
                    sockets[2],
                    RelayProtocol.ROLE_MAC,
                    ByteArray(11) { 0x42 },
                    pairSeed = pairSeed,
                    service = RelayService.FILES,
                )
                register(
                    sockets[3],
                    RelayProtocol.ROLE_ANDROID,
                    ByteArray(11) { 0x42 },
                    pairSeed = pairSeed,
                    service = RelayService.FILES,
                )
                sockets.take(4).forEach { assertEquals(RelayProtocol.READY, it.getInputStream().read()) }

                val otherPair = ByteArray(11) { 0x51 }
                register(sockets[4], RelayProtocol.ROLE_MAC, otherPair)
                register(sockets[5], RelayProtocol.ROLE_ANDROID, otherPair)
                assertTrue("A second pair from the same IP must be rejected", sockets[4].isRejected())
            } finally {
                sockets.forEach(Socket::close)
                relay.close()
                worker.join(1_000)
            }
        }
    }

    @Test
    fun `per ip pair quotas are loaded from environment`() {
        val limits =
            RelayLimits.fromEnvironment(
                mapOf(
                    "SKEINLINK_RELAY_MAX_PENDING_PAIRS" to "12",
                    "SKEINLINK_RELAY_MAX_PENDING_PAIRS_PER_IP" to "3",
                    "SKEINLINK_RELAY_MAX_PENDING_SERVICES_PER_PAIR" to "4",
                    "SKEINLINK_RELAY_MAX_ACTIVE_PAIRS" to "10",
                    "SKEINLINK_RELAY_MAX_ACTIVE_PAIRS_PER_IP" to "2",
                    "SKEINLINK_RELAY_MAX_ACTIVE_SERVICES_PER_PAIR" to "3",
                    "SKEINLINK_RELAY_MAX_ACTIVE_DATA_CHANNELS" to "7",
                ),
            )

        assertEquals(12, limits.maxPendingPairs)
        assertEquals(3, limits.maxPendingPairsPerIp)
        assertEquals(4, limits.maxPendingServicesPerPair)
        assertEquals(10, limits.maxActivePairs)
        assertEquals(2, limits.maxActivePairsPerIp)
        assertEquals(3, limits.maxActiveServicesPerPair)
        assertEquals(7, limits.maxActiveDataChannels)
    }

    @Test
    fun `per pair service quota groups channels by authenticated epoch id`() {
        RelayServer(ServerSocket(0), testLimits(maxActiveServicesPerPair = 1)).use { relay ->
            val worker = thread(isDaemon = true) { relay.serveForever() }
            val pairSeed = ByteArray(12) { 0x31 }
            val sockets = List(4) { Socket("127.0.0.1", relay.port).apply { soTimeout = 2_000 } }
            try {
                register(sockets[0], RelayProtocol.ROLE_MAC, ByteArray(11) { 0x41 }, pairSeed = pairSeed)
                register(sockets[1], RelayProtocol.ROLE_ANDROID, ByteArray(11) { 0x41 }, pairSeed = pairSeed)
                assertEquals(RelayProtocol.READY, sockets[0].getInputStream().read())
                assertEquals(RelayProtocol.READY, sockets[1].getInputStream().read())

                register(
                    sockets[2],
                    RelayProtocol.ROLE_MAC,
                    ByteArray(11) { 0x42 },
                    pairSeed = pairSeed,
                    service = RelayService.FILES,
                )
                register(
                    sockets[3],
                    RelayProtocol.ROLE_ANDROID,
                    ByteArray(11) { 0x42 },
                    pairSeed = pairSeed,
                    service = RelayService.FILES,
                )
                assertTrue("Second service for the same pair must be rejected", sockets[2].isRejected())

                sockets[0].getOutputStream().apply {
                    write(9)
                    flush()
                }
                assertEquals(9, sockets[1].getInputStream().read())
            } finally {
                sockets.forEach(Socket::close)
                relay.close()
                worker.join(1_000)
            }
        }
    }

    @Test
    fun `data channels cannot consume slots reserved for control`() {
        RelayServer(
            ServerSocket(0),
            testLimits(maxActivePairs = 3, maxActiveDataChannels = 2),
        ).use { relay ->
            val worker = thread(isDaemon = true) { relay.serveForever() }
            val sockets = List(8) { Socket("127.0.0.1", relay.port).apply { soTimeout = 2_000 } }
            try {
                repeat(2) { index ->
                    val seed = ByteArray(11) { (0x51 + index).toByte() }
                    register(sockets[index * 2], RelayProtocol.ROLE_MAC, seed, service = RelayService.FILES)
                    register(sockets[index * 2 + 1], RelayProtocol.ROLE_ANDROID, seed, service = RelayService.FILES)
                    assertEquals(RelayProtocol.READY, sockets[index * 2].getInputStream().read())
                    assertEquals(RelayProtocol.READY, sockets[index * 2 + 1].getInputStream().read())
                }

                val rejectedSeed = ByteArray(11) { 0x61 }
                register(sockets[4], RelayProtocol.ROLE_MAC, rejectedSeed, service = RelayService.MIRROR)
                register(sockets[5], RelayProtocol.ROLE_ANDROID, rejectedSeed, service = RelayService.MIRROR)
                assertTrue("Data capacity must stop before the global pool is full", sockets[4].isRejected())

                val controlSeed = ByteArray(11) { 0x71 }
                register(sockets[6], RelayProtocol.ROLE_MAC, controlSeed)
                register(sockets[7], RelayProtocol.ROLE_ANDROID, controlSeed)
                assertEquals(RelayProtocol.READY, sockets[6].getInputStream().read())
                assertEquals(RelayProtocol.READY, sockets[7].getInputStream().read())
            } finally {
                sockets.forEach(Socket::close)
                relay.close()
                worker.join(1_000)
            }
        }
    }

    @Test
    fun `active channel is closed when relay advances the advertised epoch`() {
        var now = 42 * RelayEpoch.DURATION_MILLIS + RelayEpoch.OVERLAP_MILLIS
        RelayServer(
            ServerSocket(0),
            testLimits(idleTimeoutMillis = Int.MAX_VALUE),
            clockMillis = { now },
        ).use { relay ->
            val worker = thread(isDaemon = true) { relay.serveForever() }
            val proof = ByteArray(11) { 0x51 }
            val mac = Socket("127.0.0.1", relay.port).apply { soTimeout = 2_000 }
            val android = Socket("127.0.0.1", relay.port).apply { soTimeout = 2_000 }
            try {
                register(mac, RelayProtocol.ROLE_MAC, proof)
                register(android, RelayProtocol.ROLE_ANDROID, proof)
                assertEquals(RelayProtocol.READY, mac.getInputStream().read())
                assertEquals(RelayProtocol.READY, android.getInputStream().read())

                now += RelayEpoch.DURATION_MILLIS
                relay.expireStalePairs()

                assertEquals(-1, mac.getInputStream().read())
                assertEquals(-1, android.getInputStream().read())
            } finally {
                mac.close()
                android.close()
                relay.close()
                worker.join(1_000)
            }
        }
    }

    @Test
    fun `bandwidth limiter applies backpressure after initial write`() {
        val now = 1_000L
        val sleeps = mutableListOf<Long>()
        val limiter = BandwidthLimiter(bytesPerSecond = 100, nanoTime = { now }, sleepNanos = sleeps::add)

        limiter.acquire(100)
        limiter.acquire(50)

        assertEquals(listOf(1_000_000_000L), sleeps)
    }

    @Test
    fun `one way traffic keeps both directions alive until pair becomes idle`() {
        RelayServer(ServerSocket(0), testLimits(idleTimeoutMillis = 300)).use { relay ->
            val worker = thread(isDaemon = true) { relay.serveForever() }
            val channel = ByteArray(RelayProtocol.CHANNEL_ID_BYTES) { 0x71 }
            val mac = Socket("127.0.0.1", relay.port).apply { soTimeout = 3_000 }
            val android = Socket("127.0.0.1", relay.port).apply { soTimeout = 3_000 }
            try {
                register(mac, RelayProtocol.ROLE_MAC, channel)
                register(android, RelayProtocol.ROLE_ANDROID, channel)
                assertEquals(RelayProtocol.READY, mac.getInputStream().read())
                assertEquals(RelayProtocol.READY, android.getInputStream().read())

                repeat(5) { value ->
                    Thread.sleep(150)
                    mac.getOutputStream().apply {
                        write(value)
                        flush()
                    }
                    assertEquals(value, android.getInputStream().read())
                }

                Thread.sleep(1_100)
                assertEquals(-1, mac.getInputStream().read())
            } finally {
                mac.close()
                android.close()
                relay.close()
                worker.join(1_000)
            }
        }
    }

    @Test
    fun `matches opposite roles and forwards bytes in both directions`() {
        RelayServer(ServerSocket(0)).use { relay ->
            val worker = thread(isDaemon = true) { relay.serveForever() }
            val channel = ByteArray(RelayProtocol.CHANNEL_ID_BYTES) { it.toByte() }
            val mac = Socket("127.0.0.1", relay.port)
            val android = Socket("127.0.0.1", relay.port)
            try {
                register(mac, RelayProtocol.ROLE_MAC, channel)
                register(android, RelayProtocol.ROLE_ANDROID, channel)
                assertEquals(RelayProtocol.READY, mac.getInputStream().read())
                assertEquals(RelayProtocol.READY, android.getInputStream().read())

                val fromMac = byteArrayOf(1, 2, 3, 4)
                mac.getOutputStream().apply {
                    write(fromMac)
                    flush()
                }
                assertArrayEquals(fromMac, android.getInputStream().readNBytes(fromMac.size))

                val fromAndroid = byteArrayOf(9, 8, 7)
                android.getOutputStream().apply {
                    write(fromAndroid)
                    flush()
                }
                assertArrayEquals(fromAndroid, mac.getInputStream().readNBytes(fromAndroid.size))
            } finally {
                mac.close()
                android.close()
            }
            relay.close()
            worker.join(1_000)
        }
    }

    @Test
    fun `keeps simultaneous service channels isolated`() {
        RelayServer(ServerSocket(0)).use { relay ->
            val worker = thread(isDaemon = true) { relay.serveForever() }
            val filesChannel = ByteArray(RelayProtocol.CHANNEL_ID_BYTES) { 0x11 }
            val mirrorChannel = ByteArray(RelayProtocol.CHANNEL_ID_BYTES) { 0x22 }
            val filesMac = Socket("127.0.0.1", relay.port)
            val mirrorMac = Socket("127.0.0.1", relay.port)
            val mirrorAndroid = Socket("127.0.0.1", relay.port)
            val filesAndroid = Socket("127.0.0.1", relay.port)
            val sockets = listOf(filesMac, mirrorMac, mirrorAndroid, filesAndroid)
            try {
                sockets.forEach { it.soTimeout = 2_000 }
                register(filesMac, RelayProtocol.ROLE_MAC, filesChannel)
                register(mirrorMac, RelayProtocol.ROLE_MAC, mirrorChannel)
                register(mirrorAndroid, RelayProtocol.ROLE_ANDROID, mirrorChannel)
                register(filesAndroid, RelayProtocol.ROLE_ANDROID, filesChannel)
                sockets.forEach { assertEquals(RelayProtocol.READY, it.getInputStream().read()) }

                filesMac.getOutputStream().apply {
                    write(byteArrayOf(1, 2, 3))
                    flush()
                }
                mirrorMac.getOutputStream().apply {
                    write(byteArrayOf(7, 8))
                    flush()
                }
                assertArrayEquals(byteArrayOf(1, 2, 3), filesAndroid.getInputStream().readNBytes(3))
                assertArrayEquals(byteArrayOf(7, 8), mirrorAndroid.getInputStream().readNBytes(2))
            } finally {
                sockets.forEach(Socket::close)
                relay.close()
                worker.join(1_000)
            }
        }
    }

    @Test
    fun `fresh authenticated role registration replaces a half-open active pair`() {
        RelayServer(ServerSocket(0)).use { relay ->
            val worker = thread(isDaemon = true) { relay.serveForever() }
            val channel = ByteArray(RelayProtocol.CHANNEL_ID_BYTES) { 0x33 }
            val oldMac = Socket("127.0.0.1", relay.port)
            val oldAndroid = Socket("127.0.0.1", relay.port)
            val newAndroid = Socket("127.0.0.1", relay.port)
            val newMac = Socket("127.0.0.1", relay.port)
            val sockets = listOf(oldMac, oldAndroid, newAndroid, newMac)
            try {
                sockets.forEach { it.soTimeout = 2_000 }
                register(oldMac, RelayProtocol.ROLE_MAC, channel)
                register(oldAndroid, RelayProtocol.ROLE_ANDROID, channel)
                assertEquals(RelayProtocol.READY, oldMac.getInputStream().read())
                assertEquals(RelayProtocol.READY, oldAndroid.getInputStream().read())

                register(newAndroid, RelayProtocol.ROLE_ANDROID, channel)
                assertEquals(-1, oldMac.getInputStream().read())
                assertEquals(-1, oldAndroid.getInputStream().read())

                register(newMac, RelayProtocol.ROLE_MAC, channel)
                assertEquals(RelayProtocol.READY, newMac.getInputStream().read())
                assertEquals(RelayProtocol.READY, newAndroid.getInputStream().read())

                val replacementPayload = byteArrayOf(4, 5, 6)
                newAndroid.getOutputStream().apply {
                    write(replacementPayload)
                    flush()
                }
                assertArrayEquals(
                    replacementPayload,
                    newMac.getInputStream().readNBytes(replacementPayload.size),
                )
            } finally {
                sockets.forEach(Socket::close)
                relay.close()
                worker.join(1_000)
            }
        }
    }

    @Test
    fun `invalid registration cannot displace an active pair`() {
        RelayServer(ServerSocket(0)).use { relay ->
            val worker = thread(isDaemon = true) { relay.serveForever() }
            val proof = ByteArray(RelayProtocol.PROOF_BYTES) { 0x44 }
            val wrongProof = ByteArray(RelayProtocol.PROOF_BYTES) { 0x45 }
            val mac = Socket("127.0.0.1", relay.port)
            val android = Socket("127.0.0.1", relay.port)
            val attacker = Socket("127.0.0.1", relay.port)
            val sockets = listOf(mac, android, attacker)
            try {
                sockets.forEach { it.soTimeout = 2_000 }
                register(mac, RelayProtocol.ROLE_MAC, proof)
                register(android, RelayProtocol.ROLE_ANDROID, proof)
                assertEquals(RelayProtocol.READY, mac.getInputStream().read())
                assertEquals(RelayProtocol.READY, android.getInputStream().read())

                attacker.getOutputStream().apply {
                    val epoch = readHello(attacker)
                    val validProof = relayProof(epoch, proof)
                    val invalidProof = relayProof(epoch, wrongProof)
                    write(RelayProtocol.MAGIC)
                    write(RelayProtocol.ROLE_MAC)
                    write(RelayProtocol.channelIdForProof(validProof))
                    write(invalidProof)
                    flush()
                }
                val rejected =
                    try {
                        attacker.getInputStream().read() == -1
                    } catch (_: SocketException) {
                        true
                    }
                assertTrue("Invalid registration must be rejected", rejected)

                val payload = byteArrayOf(4, 3, 2, 1)
                mac.getOutputStream().apply {
                    write(payload)
                    flush()
                }
                assertArrayEquals(payload, android.getInputStream().readNBytes(payload.size))
            } finally {
                sockets.forEach(Socket::close)
                relay.close()
                worker.join(1_000)
            }
        }
    }

    private fun register(
        socket: Socket,
        role: Int,
        seed: ByteArray,
        pairSeed: ByteArray = seed,
        service: RelayService = RelayService.CONTROL,
    ) {
        val proof = relayProof(readHello(socket), seed, pairSeed, service)
        socket.getOutputStream().apply {
            write(RelayProtocol.MAGIC)
            write(role)
            write(RelayProtocol.channelIdForProof(proof))
            write(proof)
            flush()
        }
    }

    private fun readHello(socket: Socket): Long {
        val input = DataInputStream(socket.getInputStream())
        val magic = ByteArray(RelayProtocol.HELLO_MAGIC.size).also(input::readFully)
        assertArrayEquals(RelayProtocol.HELLO_MAGIC, magic)
        return input.readLong()
    }

    private fun relayProof(
        epoch: Long,
        seed: ByteArray,
        pairSeed: ByteArray = seed,
        service: RelayService = RelayService.CONTROL,
    ): ByteArray =
        ByteBuffer
            .allocate(RelayProtocol.PROOF_BYTES)
            .putLong(epoch)
            .put(pairSeed.copyOf(12))
            .put(service.wireId.toByte())
            .put(seed.copyOf(11))
            .array()

    private fun Socket.isRejected(): Boolean =
        try {
            getInputStream().read() == -1
        } catch (_: SocketException) {
            true
        }

    private fun testLimits(
        registrationTimeoutMillis: Int = 2_000,
        maxPendingPairs: Int = 8,
        maxPendingPairsPerIp: Int = maxPendingPairs,
        maxPendingServicesPerPair: Int = minOf(4, maxPendingPairs),
        maxConnectionsPerIp: Int = 32,
        registrationsPerMinutePerIp: Int = 100,
        maxActivePairs: Int = 8,
        maxActivePairsPerIp: Int = minOf(8, maxActivePairs),
        maxActiveServicesPerPair: Int = minOf(4, maxActivePairs),
        maxActiveDataChannels: Int = maxActivePairs - 1,
        idleTimeoutMillis: Int = 2_000,
    ) = RelayLimits(
        maxConnections = 32,
        maxConnectionsPerIp = maxConnectionsPerIp,
        registrationsPerMinutePerIp = registrationsPerMinutePerIp,
        maxPendingPairs = maxPendingPairs,
        maxPendingPairsPerIp = maxPendingPairsPerIp,
        maxPendingServicesPerPair = maxPendingServicesPerPair,
        maxActivePairs = maxActivePairs,
        maxActivePairsPerIp = maxActivePairsPerIp,
        maxActiveServicesPerPair = maxActiveServicesPerPair,
        maxActiveDataChannels = maxActiveDataChannels,
        registrationThreads = 1,
        registrationQueueCapacity = 8,
        bridgeThreads = 16,
        registrationTimeoutMillis = registrationTimeoutMillis,
        pendingTimeoutMillis = 2_000,
        idleTimeoutMillis = idleTimeoutMillis,
        socketBufferBytes = 64 * 1024,
        copyBufferBytes = 8 * 1024,
        bandwidthBytesPerSecond = 64L * 1024 * 1024,
    )
}
