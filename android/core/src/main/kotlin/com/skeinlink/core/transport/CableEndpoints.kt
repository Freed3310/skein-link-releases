package com.skeinlink.core.transport

import java.util.concurrent.ConcurrentHashMap

object CableEndpoints {
    private val forwarded = ConcurrentHashMap<Int, Int>()

    @Volatile
    var openOnDemand: ((Int) -> Int?)? = null

    fun publish(
        remotePort: Int,
        localPort: Int,
    ) {
        forwarded[remotePort] = localPort
    }

    fun withdraw(remotePort: Int) {
        forwarded.remove(remotePort)
    }

    fun clear() = forwarded.clear()

    fun resolve(
        host: String,
        remotePort: Int,
    ): Pair<String, Int> {
        val localPort = forwarded[remotePort] ?: openOnDemand?.invoke(remotePort)
        return if (localPort == null) host to remotePort else LOOPBACK to localPort
    }

    fun localPortFor(remotePort: Int): Int? = forwarded[remotePort]

    fun isForwarded(remotePort: Int): Boolean = forwarded.containsKey(remotePort)

    private const val LOOPBACK = "127.0.0.1"
}
