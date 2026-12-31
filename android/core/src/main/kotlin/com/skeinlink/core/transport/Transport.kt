package com.skeinlink.core.transport

import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.StateFlow

enum class TransportKind { LAN, USB, BLE, CLOUD }

val TransportKind.carriesBulkPayload: Boolean
    get() = this == TransportKind.LAN || this == TransportKind.USB || this == TransportKind.CLOUD

enum class TransportQuality { UNKNOWN, POOR, GOOD, EXCELLENT }

enum class ConnectionState { DISCONNECTED, CONNECTING, CONNECTED }

enum class DeliveryPolicy {
    LATEST_STATE,

    LIVE_EVENT,
}

interface Transport {
    val kind: TransportKind
    val maxPayload: Int
    val quality: TransportQuality
    val supportedDeliveryPolicies: Set<DeliveryPolicy>
        get() = DeliveryPolicy.entries.toSet()
    val connectionState: StateFlow<ConnectionState>
    val incoming: Flow<ByteArray>

    suspend fun send(
        frame: ByteArray,
        deliveryPolicy: DeliveryPolicy,
    )
}
