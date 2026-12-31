package com.skeinlink.core.transport

import java.util.concurrent.ConcurrentHashMap

object DataPlaneEndpoints {
    private val cloudForwarded = ConcurrentHashMap<Int, Int>()

    @Volatile private var verifiedLanHost: String? = null

    fun publishVerifiedLan(host: String) {
        verifiedLanHost = host
    }

    fun clearLan() {
        verifiedLanHost = null
    }

    fun publishCloud(
        remotePort: Int,
        localPort: Int,
    ) {
        cloudForwarded[remotePort] = localPort
    }

    fun withdrawCloud(remotePort: Int) {
        cloudForwarded.remove(remotePort)
    }

    fun clearCloud() = cloudForwarded.clear()

    fun resolve(
        host: String,
        remotePort: Int,
    ): Pair<String, Int> =
        when (ActiveTransportHolder.current.value?.kind) {
            TransportKind.CLOUD -> {
                val localPort =
                    checkNotNull(cloudForwarded[remotePort]) {
                        "Cloud tunnel for port $remotePort is not ready"
                    }
                LOOPBACK to localPort
            }
            TransportKind.LAN -> (verifiedLanHost ?: host) to remotePort
            else -> CableEndpoints.resolve(host, remotePort)
        }

    private const val LOOPBACK = "127.0.0.1"
}
