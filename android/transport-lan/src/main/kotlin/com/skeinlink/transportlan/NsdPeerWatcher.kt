package com.skeinlink.transportlan

import android.content.Context
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.util.Log
import com.skeinlink.core.pairing.LanPeerCheck
import com.skeinlink.core.pairing.SavedMac
import com.skeinlink.core.transport.ReconnectSignal
import com.skeinlink.identity.AndroidClientIdentity
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.channels.awaitClose
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.callbackFlow
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.filterNotNull
import kotlinx.coroutines.flow.firstOrNull
import kotlinx.coroutines.isActive
import kotlinx.coroutines.withTimeoutOrNull
import java.io.IOException
import java.util.concurrent.atomic.AtomicLong

internal class NsdPeerWatcher(
    context: Context,
) {
    private val manager = context.getSystemService(Context.NSD_SERVICE) as NsdManager

    fun changes(deviceId: String): Flow<Pair<String, Int>?> =
        callbackFlow {
            val listener = listener(deviceId, { trySend(it) }, { close(it) })
            manager.discoverServices(SKEINLINK_CONTROL_SERVICE_TYPE, NsdManager.PROTOCOL_DNS_SD, listener)
            awaitClose {
                try {
                    manager.stopServiceDiscovery(listener)
                } catch (error: IllegalArgumentException) {
                    Log.d("NsdPeerWatcher", "Discovery already stopped", error)
                }
            }
        }.distinctUntilChanged()

    suspend fun observe(
        deviceId: String,
        reconnect: ReconnectSignal,
        onEndpoint: (Pair<String, Int>) -> Unit,
    ) {
        while (currentCoroutineContext().isActive) {
            val before = reconnect.requests.value
            try {
                changes(deviceId).collect { endpoint ->
                    if (endpoint != null) {
                        onEndpoint(endpoint)
                        reconnect.request()
                    }
                }
            } catch (error: CancellationException) {
                throw error
            } catch (
                @Suppress("TooGenericExceptionCaught") error: Exception,
            ) {
                Log.w("NsdPeerWatcher", "NSD observation unavailable; TCP retry remains active", error)
            }
            reconnect.awaitChange(before, 60_000)
        }
    }

    private fun listener(
        deviceId: String,
        onEndpoint: (Pair<String, Int>?) -> Unit,
        onFailure: (IOException?) -> Unit,
    ) = object : NsdManager.DiscoveryListener {
        private val resolutionRevision = AtomicLong()

        override fun onDiscoveryStarted(serviceType: String) = Unit

        override fun onServiceFound(info: NsdServiceInfo) {
            if (info.serviceName != deviceId) return
            val revision = resolutionRevision.incrementAndGet()
            resolve(info, onEndpoint) { resolutionRevision.get() == revision }
        }

        override fun onServiceLost(info: NsdServiceInfo) {
            if (info.serviceName != deviceId) return
            resolutionRevision.incrementAndGet()
            onEndpoint(null)
        }

        override fun onDiscoveryStopped(serviceType: String) = onFailure(null)

        override fun onStartDiscoveryFailed(
            serviceType: String,
            errorCode: Int,
        ) = onFailure(IOException("NSD discovery start failed: $errorCode"))

        override fun onStopDiscoveryFailed(
            serviceType: String,
            errorCode: Int,
        ) = onFailure(IOException("NSD discovery stop failed: $errorCode"))
    }

    @Suppress("DEPRECATION")
    private fun resolve(
        info: NsdServiceInfo,
        onEndpoint: (Pair<String, Int>?) -> Unit,
        isCurrent: () -> Boolean,
    ) {
        try {
            manager.resolveService(
                info,
                object : NsdManager.ResolveListener {
                    override fun onResolveFailed(
                        info: NsdServiceInfo,
                        errorCode: Int,
                    ) {
                        Log.w(
                            "NsdPeerWatcher",
                            "Could not resolve paired service: $errorCode; retry remains active",
                        )
                    }

                    override fun onServiceResolved(info: NsdServiceInfo) {
                        if (isCurrent()) info.host?.hostAddress?.let { onEndpoint(it to info.port) }
                    }
                },
            )
        } catch (
            @Suppress("TooGenericExceptionCaught") error: RuntimeException,
        ) {
            Log.w("NsdPeerWatcher", "Service resolution unavailable; TCP retry remains active", error)
        }
    }
}


suspend fun revokeSavedMacOverLan(
    context: Context,
    mac: SavedMac,
): Boolean {
    val peerCheck = LanPeerCheck(AndroidClientIdentity::keyManagers)
    if (tryRevoke(peerCheck, mac)) return true
    val endpoint =
        try {
            withTimeoutOrNull(1_500) {
                NsdPeerWatcher(context).changes(mac.device.id).filterNotNull().firstOrNull()
            }
        } catch (error: IOException) {
            Log.d("LanPeerRevocation", "Could not resolve saved Mac", error)
            null
        } catch (error: SecurityException) {
            Log.d("LanPeerRevocation", "Local discovery unavailable", error)
            null
        }
    return endpoint != null &&
        endpoint.first != mac.device.host &&
        tryRevoke(peerCheck, mac.copy(device = mac.device.copy(host = endpoint.first)))
}

private suspend fun tryRevoke(
    peerCheck: LanPeerCheck,
    mac: SavedMac,
): Boolean =
    try {
        withTimeoutOrNull(1_500) { peerCheck.revoke(mac, timeoutMillis = 2_000) } == true
    } catch (error: IOException) {
        Log.d("LanPeerRevocation", "Mac did not confirm revocation", error)
        false
    }
