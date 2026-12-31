package com.skeinlink.features.mirror

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.util.Log
import com.skeinlink.core.pairing.PinnedTrustManager
import com.skeinlink.core.pairing.hexFingerprintToBytes
import com.skeinlink.core.transport.DataPlaneEndpoints
import com.skeinlink.identity.AndroidClientIdentity
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import java.net.InetSocketAddress
import java.net.Socket
import java.security.SecureRandom
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocket
import kotlin.coroutines.resume

private const val TAG = "MirrorSocket"
private const val CONNECT_TIMEOUT_MS = 7_000
private const val PHYSICAL_NETWORK_LOOKUP_TIMEOUT_MS = 1_000L

internal suspend fun connectMirrorSocket(
    context: Context,
    host: String,
    fingerprint: String,
): SSLSocket =
    withContext(Dispatchers.IO) {
        val trustManager = PinnedTrustManager(fingerprint.hexFingerprintToBytes())
        val sslContext =
            SSLContext.getInstance("TLS").apply {
                init(AndroidClientIdentity.keyManagers(), arrayOf(trustManager), SecureRandom())
            }
        val rawSocket = Socket()
        val endpoint = DataPlaneEndpoints.resolve(host, MIRROR_STREAM_PORT)
        if (endpoint.first != "127.0.0.1") {
            physicalLanNetwork(context)?.let { network ->
                runCatching { network.bindSocket(rawSocket) }
                    .onFailure { Log.w(TAG, "Could not bind mirror stream to physical LAN", it) }
            }
        }
        var ownedSocket: Socket = rawSocket
        var connected = false
        try {
            rawSocket.connect(InetSocketAddress(endpoint.first, endpoint.second), CONNECT_TIMEOUT_MS)
            val securedSocket =
                sslContext.socketFactory.createSocket(rawSocket, host, MIRROR_STREAM_PORT, true) as SSLSocket
            ownedSocket = securedSocket
            securedSocket.tcpNoDelay = true
            securedSocket.keepAlive = true
            securedSocket.startHandshake()
            connected = true
            securedSocket
        } finally {
            if (!connected) runCatching { ownedSocket.close() }
        }
    }

private suspend fun physicalLanNetwork(context: Context): Network? {
    val manager = context.getSystemService(ConnectivityManager::class.java)
    val request =
        NetworkRequest
            .Builder()
            .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
            .addTransportType(NetworkCapabilities.TRANSPORT_WIFI)
            .addTransportType(NetworkCapabilities.TRANSPORT_ETHERNET)
            .build()
    return try {
        withTimeoutOrNull(PHYSICAL_NETWORK_LOOKUP_TIMEOUT_MS) {
            suspendCancellableCoroutine { continuation ->
                val callback =
                    object : ConnectivityManager.NetworkCallback() {
                        override fun onAvailable(network: Network) {
                            runCatching { manager.unregisterNetworkCallback(this) }
                            if (continuation.isActive) continuation.resume(network)
                        }
                    }
                continuation.invokeOnCancellation {
                    runCatching { manager.unregisterNetworkCallback(callback) }
                }
                manager.registerNetworkCallback(request, callback)
            }
        }
    } catch (error: SecurityException) {
        Log.w(TAG, "Could not inspect physical LAN; using the default route", error)
        null
    }
}
