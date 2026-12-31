package com.skeinlink.transportlan

import android.content.Context
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import kotlinx.coroutines.suspendCancellableCoroutine
import java.io.IOException
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException

const val SKEINLINK_CONTROL_SERVICE_TYPE = "_skeinlink._tcp."

class NsdDiscovery(
    context: Context,
    private val serviceType: String = SKEINLINK_CONTROL_SERVICE_TYPE,
) {
    private val nsdManager = context.getSystemService(Context.NSD_SERVICE) as NsdManager

    suspend fun resolve(deviceId: String): Pair<String, Int> =
        suspendCancellableCoroutine { cont ->
            lateinit var discoveryListener: NsdManager.DiscoveryListener

            @Suppress("SwallowedException")
            fun stopDiscovery() {
                try {
                    nsdManager.stopServiceDiscovery(discoveryListener)
                } catch (e: IllegalArgumentException) {
                }
            }

            discoveryListener =
                object : NsdManager.DiscoveryListener {
                    override fun onDiscoveryStarted(serviceType: String) = Unit

                    @Suppress("DEPRECATION")
                    override fun onServiceFound(serviceInfo: NsdServiceInfo) {
                        if (serviceInfo.serviceName != deviceId) return
                        nsdManager.resolveService(
                            serviceInfo,
                            object : NsdManager.ResolveListener {
                                override fun onResolveFailed(
                                    info: NsdServiceInfo,
                                    errorCode: Int,
                                ) {
                                    stopDiscovery()
                                    if (cont.isActive) {
                                        cont.resumeWithException(IOException("NSD resolve failed: $errorCode"))
                                    }
                                }

                                override fun onServiceResolved(info: NsdServiceInfo) {
                                    stopDiscovery()
                                    val host = info.host?.hostAddress
                                    if (cont.isActive) {
                                        if (host != null) {
                                            cont.resume(host to info.port)
                                        } else {
                                            cont.resumeWithException(IOException("NSD resolved service with no host"))
                                        }
                                    }
                                }
                            },
                        )
                    }

                    override fun onServiceLost(serviceInfo: NsdServiceInfo) = Unit

                    override fun onDiscoveryStopped(serviceType: String) = Unit

                    override fun onStartDiscoveryFailed(
                        serviceType: String,
                        errorCode: Int,
                    ) {
                        if (cont.isActive) {
                            cont.resumeWithException(IOException("NSD discovery start failed: $errorCode"))
                        }
                    }

                    override fun onStopDiscoveryFailed(
                        serviceType: String,
                        errorCode: Int,
                    ) = Unit
                }

            nsdManager.discoverServices(serviceType, NsdManager.PROTOCOL_DNS_SD, discoveryListener)
            cont.invokeOnCancellation { stopDiscovery() }
        }
}
