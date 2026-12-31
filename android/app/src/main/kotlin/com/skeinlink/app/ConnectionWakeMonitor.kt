package com.skeinlink.app

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.util.Log
import java.util.concurrent.ConcurrentHashMap

internal class ConnectionWakeMonitor(
    context: Context,
    onChanged: () -> Unit,
) : AutoCloseable {
    private val manager = requireNotNull(context.getSystemService(ConnectivityManager::class.java))
    private val registered = mutableListOf<ConnectivityManager.NetworkCallback>()

    init {
        val ordinary = callback(onChanged)
        register(ordinary) { manager.registerDefaultNetworkCallback(ordinary) }
        val physical = callback(onChanged)
        register(physical) {
            manager.registerNetworkCallback(
                NetworkRequest
                    .Builder()
                    .addTransportType(NetworkCapabilities.TRANSPORT_WIFI)
                    .addTransportType(NetworkCapabilities.TRANSPORT_ETHERNET)
                    .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
                    .build(),
                physical,
            )
        }
    }

    override fun close() {
        registered.forEach { callback ->
            try {
                manager.unregisterNetworkCallback(callback)
            } catch (error: IllegalArgumentException) {
                Log.w("ConnectionWake", "Network callback already unregistered", error)
            }
        }
        registered.clear()
    }

    private fun register(
        callback: ConnectivityManager.NetworkCallback,
        registration: () -> Unit,
    ) {
        try {
            registration()
            registered += callback
        } catch (
            @Suppress("TooGenericExceptionCaught") error: RuntimeException,
        ) {
            Log.w("ConnectionWake", "Network wakeups unavailable; periodic retry remains active", error)
        }
    }

    private fun callback(onChanged: () -> Unit) =
        object : ConnectivityManager.NetworkCallback() {
            private val validated = ConcurrentHashMap.newKeySet<Network>()

            override fun onAvailable(network: Network) = onChanged()

            override fun onCapabilitiesChanged(
                network: Network,
                capabilities: NetworkCapabilities,
            ) {
                if (capabilities.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED) &&
                    validated.add(network)
                ) {
                    onChanged()
                }
            }

            override fun onLost(network: Network) {
                validated.remove(network)
                onChanged()
            }
        }
}
