package com.skeinlink.cloudrelay

import java.io.Closeable
import java.io.IOException
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketException
import java.util.Base64
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.RejectedExecutionException
import java.util.concurrent.ScheduledThreadPoolExecutor
import java.util.concurrent.SynchronousQueue
import java.util.concurrent.ThreadPoolExecutor
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong

class RelayServer(
    private val serverSocket: ServerSocket,
    private val limits: RelayLimits = RelayLimits(),
    private val clockMillis: () -> Long = System::currentTimeMillis,
) : Closeable {
    private val registrationExecutor =
        ThreadPoolExecutor(
            limits.registrationThreads,
            limits.registrationThreads,
            0L,
            TimeUnit.MILLISECONDS,
            ArrayBlockingQueue(limits.registrationQueueCapacity),
            relayThreadFactory("register"),
            ThreadPoolExecutor.AbortPolicy(),
        )
    private val bridgeExecutor =
        ThreadPoolExecutor(
            limits.bridgeThreads,
            limits.bridgeThreads,
            0L,
            TimeUnit.MILLISECONDS,
            SynchronousQueue(),
            relayThreadFactory("bridge"),
            ThreadPoolExecutor.AbortPolicy(),
        )
    private val maintenance = ScheduledThreadPoolExecutor(1, relayThreadFactory("maintenance"))
    private val lock = Any()
    private val pending = mutableMapOf<String, PendingPair>()
    private val active = mutableMapOf<String, PendingPair>()
    private val metrics = RelayMetrics()
    private val admission = RelayAdmission(limits, metrics)

    val port: Int get() = serverSocket.localPort

    init {
        maintenance.scheduleAtFixedRate(::expireStalePairs, 1, 1, TimeUnit.SECONDS)
        maintenance.scheduleAtFixedRate(
            {
                val state =
                    synchronized(lock) {
                        "${admission.snapshot()} pending=${pending.size} active=${active.size}"
                    }
                println("relay_metrics $state ${metrics.snapshot()}")
            },
            60,
            60,
            TimeUnit.SECONDS,
        )
    }

    fun serveForever() {
        while (!serverSocket.isClosed) {
            try {
                val socket = configured(serverSocket.accept())
                val client = admission.admit(socket)
                if (client == null) {
                    metrics.connectionRejects.incrementAndGet()
                    socket.closeQuietly()
                } else {
                    submitRegistration(client)
                }
            } catch (e: SocketException) {
                if (!serverSocket.isClosed) throw e
            }
        }
    }

    private fun configured(socket: Socket): Socket =
        socket.apply {
            keepAlive = true
            tcpNoDelay = true
            receiveBufferSize = limits.socketBufferBytes
            sendBufferSize = limits.socketBufferBytes
            soTimeout = limits.registrationTimeoutMillis
        }

    private fun submitRegistration(client: RelayClient) {
        try {
            registrationExecutor.execute { register(client) }
        } catch (_: RejectedExecutionException) {
            metrics.registrationRejects.incrementAndGet()
            client.close()
        }
    }

    private fun register(client: RelayClient) {
        try {
            val epoch = RelayEpoch.advertisedEpoch(clockMillis())
            RelayProtocol.writeHello(client.socket, epoch)
            val registration = RelayProtocol.readRegistration(client.socket, epoch)
            if (!admission.allowRegistration(client.ip)) {
                metrics.registrationRejects.incrementAndGet()
                client.close()
                return
            }
            client.socket.soTimeout = 0
            val key = Base64.getEncoder().encodeToString(registration.channelId)
            val decision = synchronized(lock) { registerLocked(key, registration, client) }
            decision.displaced?.close()
            if (decision.rejected) {
                metrics.pairRejects.incrementAndGet()
                client.close()
            } else {
                decision.complete?.let { bridge(key, it) }
            }
        } catch (_: Exception) {
            metrics.registrationFailures.incrementAndGet()
            client.close()
        }
    }

    private fun registerLocked(
        key: String,
        registration: RelayRegistration,
        client: RelayClient,
    ): RegistrationDecision {
        val needsPendingSlot = !pending.containsKey(key) && !active.containsKey(key)
        val pendingPairKeysForIp =
            pending.values
                .asSequence()
                .filter { it.containsIp(client.ip) }
                .map(PendingPair::pairKey)
                .toSet()
        val pairAlreadyPendingForIp = registration.pairKey in pendingPairKeysForIp
        val pendingLimitReached =
            needsPendingSlot &&
                (
                    pending.size >= limits.maxPendingPairs ||
                        (!pairAlreadyPendingForIp && pendingPairKeysForIp.size >= limits.maxPendingPairsPerIp) ||
                        pending.values.count { it.pairKey == registration.pairKey } >=
                        limits.maxPendingServicesPerPair ||
                        pending.values.any {
                            it.pairKey == registration.pairKey && it.service == registration.service
                        }
                )
        val decision =
            if (pendingLimitReached) {
                RegistrationDecision(rejected = true)
            } else {
                val displaced = active.remove(key)
                val pair =
                    pending.getOrPut(key) {
                        PendingPair(
                            pairKey = registration.pairKey,
                            service = registration.service,
                            epoch = registration.epoch,
                            createdAtMillis = clockMillis(),
                        )
                    }
                pair.replace(registration.role, client)?.close()
                when {
                    !pair.isComplete -> RegistrationDecision(displaced = displaced)
                    activeLimitReached(pair) -> {
                        pending.remove(key)
                        pair.close()
                        RegistrationDecision(displaced = displaced, rejected = true)
                    }
                    else -> {
                        pending.remove(key)
                        active[key] = pair
                        metrics.matchedPairs.incrementAndGet()
                        RegistrationDecision(displaced = displaced, complete = pair)
                    }
                }
            }
        return decision
    }

    private fun activeLimitReached(pair: PendingPair): Boolean {
        val dataCapacityReached =
            !pair.service.isControl &&
                active.values.count { !it.service.isControl } >= limits.maxActiveDataChannels
        val pairServiceCapacityReached =
            active.values.count { it.pairKey == pair.pairKey } >= limits.maxActiveServicesPerPair
        val serviceAlreadyActive =
            active.values.any { it.pairKey == pair.pairKey && it.service == pair.service }
        val ipPairCapacityReached =
            pair.ipAddresses.any { ip ->
                val pairKeysForIp =
                    active.values
                        .asSequence()
                        .filter { it.containsIp(ip) }
                        .map(PendingPair::pairKey)
                        .toSet()
                pair.pairKey !in pairKeysForIp && pairKeysForIp.size >= limits.maxActivePairsPerIp
            }
        return active.size >= limits.maxActivePairs ||
            dataCapacityReached ||
            pairServiceCapacityReached ||
            serviceAlreadyActive ||
            ipPairCapacityReached
    }

    private fun bridge(
        key: String,
        pair: PendingPair,
    ) {
        val mac = requireNotNull(pair.mac)
        val android = requireNotNull(pair.android)
        try {
            listOf(mac, android).forEach {
                it.socket.soTimeout = 0
                it.socket.getOutputStream().apply {
                    write(RelayProtocol.READY)
                    flush()
                }
            }
            bridgeExecutor.execute { pipe(key, pair, mac, android) }
            bridgeExecutor.execute { pipe(key, pair, android, mac) }
        } catch (_: Exception) {
            metrics.bridgeRejects.incrementAndGet()
            synchronized(lock) { if (active[key] === pair) active.remove(key) }
            pair.close()
        }
    }

    private fun pipe(
        key: String,
        pair: PendingPair,
        source: RelayClient,
        destination: RelayClient,
    ) {
        val buffer = ByteArray(limits.copyBufferBytes)
        try {
            val input = source.socket.getInputStream()
            val output = destination.socket.getOutputStream()
            while (true) {
                val count = input.read(buffer)
                if (count < 0) break
                pair.touch()
                destination.bandwidth.acquire(count)
                output.write(buffer, 0, count)
                metrics.forwardedBytes.addAndGet(count.toLong())
            }
            output.flush()
        } catch (_: IOException) {
        } finally {
            synchronized(lock) { if (active[key] === pair) active.remove(key) }
            pair.close()
        }
    }

    internal fun expireStalePairs() {
        admission.cleanupRegistrationWindows()
        val now = clockMillis()
        val advertisedEpoch = RelayEpoch.advertisedEpoch(now)
        val pendingCutoff = now - limits.pendingTimeoutMillis
        val activeCutoff = now - limits.idleTimeoutMillis
        val (expiredPending, expiredActive) =
            synchronized(lock) {
                val stalePending =
                    pending
                        .filterValues {
                            it.createdAtMillis < pendingCutoff || it.epoch != advertisedEpoch
                        }.values
                        .toList()
                val staleActive =
                    active
                        .filterValues {
                            it.lastActivityMillis.get() < activeCutoff || it.epoch != advertisedEpoch
                        }.values
                        .toList()
                pending.entries.removeIf {
                    it.value.createdAtMillis < pendingCutoff || it.value.epoch != advertisedEpoch
                }
                active.entries.removeIf {
                    it.value.lastActivityMillis.get() < activeCutoff || it.value.epoch != advertisedEpoch
                }
                stalePending to staleActive
            }
        if (expiredPending.isNotEmpty()) metrics.pendingTimeouts.addAndGet(expiredPending.size.toLong())
        if (expiredActive.isNotEmpty()) metrics.idleTimeouts.addAndGet(expiredActive.size.toLong())
        (expiredPending + expiredActive).distinct().forEach(PendingPair::close)
    }

    override fun close() {
        serverSocket.close()
        val pairs =
            synchronized(lock) {
                (pending.values + active.values).distinct().also {
                    pending.clear()
                    active.clear()
                }
            }
        pairs.forEach(PendingPair::close)
        registrationExecutor.shutdownNow()
        bridgeExecutor.shutdownNow()
        maintenance.shutdownNow()
    }
}

data class RelayLimits(
    val maxConnections: Int = 512,
    val maxConnectionsPerIp: Int = 64,
    val registrationsPerMinutePerIp: Int = 120,
    val maxPendingPairs: Int = 128,
    val maxPendingPairsPerIp: Int = 16,
    val maxPendingServicesPerPair: Int = 4,
    val maxActivePairs: Int = 32,
    val maxActivePairsPerIp: Int = 8,
    val maxActiveServicesPerPair: Int = 4,
    val maxActiveDataChannels: Int = 24,
    val registrationThreads: Int = 8,
    val registrationQueueCapacity: Int = 128,
    val bridgeThreads: Int = 64,
    val registrationTimeoutMillis: Int = 5_000,
    val pendingTimeoutMillis: Long = 30_000,
    val idleTimeoutMillis: Int = 15 * 60_000,
    val socketBufferBytes: Int = 256 * 1024,
    val copyBufferBytes: Int = 64 * 1024,
    val bandwidthBytesPerSecond: Long = 64L * 1024 * 1024,
) {
    init {
        require(maxConnections > 0 && maxConnectionsPerIp > 0)
        require(registrationThreads > 0 && registrationQueueCapacity > 0 && bridgeThreads >= 2)
        require(maxPendingPairs > 0 && maxPendingPairsPerIp in 1..maxPendingPairs)
        require(maxActivePairs > 0 && maxActivePairsPerIp in 1..maxActivePairs)
        require(maxPendingServicesPerPair in 1..maxPendingPairs)
        require(maxActiveServicesPerPair in 1..maxActivePairs)
        require(maxActiveDataChannels in 1 until maxActivePairs)
        require(registrationsPerMinutePerIp > 0)
        require(registrationTimeoutMillis > 0 && pendingTimeoutMillis > 0 && idleTimeoutMillis > 0)
        require(socketBufferBytes > 0 && copyBufferBytes > 0 && bandwidthBytesPerSecond > 0)
    }

    companion object {
        fun fromEnvironment(environment: Map<String, String> = System.getenv()): RelayLimits =
            RelayLimits(
                maxConnections = environment.positiveInt("SKEINLINK_RELAY_MAX_CONNECTIONS", 512),
                maxConnectionsPerIp = environment.positiveInt("SKEINLINK_RELAY_MAX_CONNECTIONS_PER_IP", 64),
                registrationsPerMinutePerIp = environment.positiveInt("SKEINLINK_RELAY_REGISTRATIONS_PER_MINUTE", 120),
                maxPendingPairs = environment.positiveInt("SKEINLINK_RELAY_MAX_PENDING_PAIRS", 128),
                maxPendingPairsPerIp = environment.positiveInt("SKEINLINK_RELAY_MAX_PENDING_PAIRS_PER_IP", 16),
                maxPendingServicesPerPair =
                    environment.positiveInt("SKEINLINK_RELAY_MAX_PENDING_SERVICES_PER_PAIR", 4),
                maxActivePairs = environment.positiveInt("SKEINLINK_RELAY_MAX_ACTIVE_PAIRS", 32),
                maxActivePairsPerIp = environment.positiveInt("SKEINLINK_RELAY_MAX_ACTIVE_PAIRS_PER_IP", 8),
                maxActiveServicesPerPair =
                    environment.positiveInt("SKEINLINK_RELAY_MAX_ACTIVE_SERVICES_PER_PAIR", 4),
                maxActiveDataChannels = environment.positiveInt("SKEINLINK_RELAY_MAX_ACTIVE_DATA_CHANNELS", 24),
                bandwidthBytesPerSecond =
                    environment.positiveLong("SKEINLINK_RELAY_BYTES_PER_SECOND", 64L * 1024 * 1024),
            )
    }
}

private data class RegistrationDecision(
    val displaced: PendingPair? = null,
    val complete: PendingPair? = null,
    val rejected: Boolean = false,
)

private data class PendingPair(
    val pairKey: String,
    val service: RelayService,
    val epoch: Long,
    var mac: RelayClient? = null,
    var android: RelayClient? = null,
    val createdAtMillis: Long,
) {
    val lastActivityMillis = AtomicLong(createdAtMillis)
    val isComplete: Boolean get() = mac != null && android != null
    val ipAddresses: Set<String> get() = setOfNotNull(mac?.ip, android?.ip)

    fun containsIp(ip: String): Boolean = mac?.ip == ip || android?.ip == ip

    fun touch() {
        lastActivityMillis.set(System.currentTimeMillis())
    }

    fun replace(
        role: Int,
        client: RelayClient,
    ): RelayClient? =
        when (role) {
            RelayProtocol.ROLE_MAC -> mac.also { mac = client }
            RelayProtocol.ROLE_ANDROID -> android.also { android = client }
            else -> error("Unknown role $role")
        }

    fun close() {
        mac?.close()
        android?.close()
    }
}

private class RelayAdmission(
    private val limits: RelayLimits,
    private val metrics: RelayMetrics,
) {
    private val lock = Any()
    private val openByIp = mutableMapOf<String, Int>()
    private val registrationWindows = mutableMapOf<String, ArrayDeque<Long>>()
    private var openConnections = 0

    fun admit(socket: Socket): RelayClient? {
        val ip = socket.inetAddress.hostAddress ?: "unknown"
        synchronized(lock) {
            val perIp = openByIp[ip] ?: 0
            if (openConnections >= limits.maxConnections || perIp >= limits.maxConnectionsPerIp) return null
            openConnections += 1
            openByIp[ip] = perIp + 1
            metrics.acceptedConnections.incrementAndGet()
        }
        return RelayClient(socket, ip, limits.bandwidthBytesPerSecond, ::released)
    }

    fun allowRegistration(ip: String): Boolean {
        val now = System.currentTimeMillis()
        synchronized(lock) {
            val window = registrationWindows.getOrPut(ip) { ArrayDeque() }
            val cutoff = now - TimeUnit.MINUTES.toMillis(1)
            while (window.firstOrNull()?.let { it < cutoff } == true) window.removeFirst()
            if (window.size >= limits.registrationsPerMinutePerIp) return false
            window.addLast(now)
            return true
        }
    }

    fun snapshot(): String = synchronized(lock) { "open=$openConnections" }

    fun cleanupRegistrationWindows() {
        val cutoff = System.currentTimeMillis() - TimeUnit.MINUTES.toMillis(1)
        synchronized(lock) {
            registrationWindows.values.forEach { window ->
                while (window.firstOrNull()?.let { it < cutoff } == true) window.removeFirst()
            }
            registrationWindows.entries.removeIf { it.value.isEmpty() }
        }
    }

    private fun released(client: RelayClient) {
        synchronized(lock) {
            openConnections = (openConnections - 1).coerceAtLeast(0)
            val remaining = (openByIp[client.ip] ?: 1) - 1
            if (remaining <= 0) openByIp.remove(client.ip) else openByIp[client.ip] = remaining
        }
    }
}

private class RelayClient(
    val socket: Socket,
    val ip: String,
    bytesPerSecond: Long,
    private val onClose: (RelayClient) -> Unit,
) {
    private val closed = AtomicBoolean()
    val bandwidth = BandwidthLimiter(bytesPerSecond)

    fun close() {
        if (!closed.compareAndSet(false, true)) return
        socket.closeQuietly()
        onClose(this)
    }
}

internal class BandwidthLimiter(
    private val bytesPerSecond: Long,
    private val nanoTime: () -> Long = System::nanoTime,
    private val sleepNanos: (Long) -> Unit = { nanos ->
        if (nanos > 0) TimeUnit.NANOSECONDS.sleep(nanos)
    },
) {
    private var availableAtNanos = nanoTime()

    @Synchronized
    fun acquire(bytes: Int) {
        val now = nanoTime()
        val duration = bytes.toDouble() / bytesPerSecond.toDouble() * 1_000_000_000.0
        val start = maxOf(now, availableAtNanos)
        availableAtNanos = start + duration.toLong()
        val wait = start - now
        if (wait > 0) sleepNanos(wait)
    }
}

private class RelayMetrics {
    val acceptedConnections = AtomicLong()
    val connectionRejects = AtomicLong()
    val registrationRejects = AtomicLong()
    val registrationFailures = AtomicLong()
    val pairRejects = AtomicLong()
    val bridgeRejects = AtomicLong()
    val pendingTimeouts = AtomicLong()
    val idleTimeouts = AtomicLong()
    val matchedPairs = AtomicLong()
    val forwardedBytes = AtomicLong()

    fun snapshot(): String {
        val rejects = connectionRejects.get() + registrationRejects.get() + pairRejects.get() + bridgeRejects.get()
        return "accepted=${acceptedConnections.get()} " +
            "rejects=$rejects " +
            "registration_failures=${registrationFailures.get()} pending_timeouts=${pendingTimeouts.get()} " +
            "idle_timeouts=${idleTimeouts.get()} " +
            "matched=${matchedPairs.get()} bytes=${forwardedBytes.get()}"
    }
}

private fun relayThreadFactory(kind: String): java.util.concurrent.ThreadFactory =
    java.util.concurrent.ThreadFactory { runnable ->
        Thread(runnable, "SkeinLink-Relay-$kind").apply { isDaemon = true }
    }

private fun Socket.closeQuietly() {
    runCatching { close() }
}

private fun Map<String, String>.positiveInt(
    name: String,
    default: Int,
): Int {
    val raw = this[name] ?: return default
    return requireNotNull(raw.toIntOrNull()?.takeIf { it > 0 }) { "Invalid $name" }
}

private fun Map<String, String>.positiveLong(
    name: String,
    default: Long,
): Long {
    val raw = this[name] ?: return default
    return requireNotNull(raw.toLongOrNull()?.takeIf { it > 0 }) { "Invalid $name" }
}
