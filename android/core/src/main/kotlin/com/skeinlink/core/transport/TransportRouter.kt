package com.skeinlink.core.transport

import com.skeinlink.core.protocol.TransportPriority
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.flowOf

class TransportRouter(
    private val transports: List<Transport>,
    private val priorityChanges: Flow<List<String>>? = null,
    private val priorityOrder: () -> List<String> = { TransportPriority.DEFAULT },
) {
    init {
        require(transports.isNotEmpty()) { "TransportRouter needs at least one transport" }
    }

    fun route(payloadSize: Int): Transport? =
        transports
            .filter { it.maxPayload >= payloadSize }
            .minByOrNull { it.maxPayload }

    fun routeConnected(
        payloadSize: Int,
        deliveryPolicy: DeliveryPolicy,
    ): Transport? =
        eligibleTransports(payloadSize, deliveryPolicy)
            .asSequence()
            .filter { it.connectionState.value == ConnectionState.CONNECTED }
            .maxWithOrNull(compareBy<Transport> { preference(it.kind) }.thenBy { it.quality.ordinal })

    fun connectionState(
        payloadSize: Int,
        deliveryPolicy: DeliveryPolicy,
    ): Flow<ConnectionState> {
        val eligible = eligibleTransports(payloadSize, deliveryPolicy)
        if (eligible.isEmpty()) return flowOf(ConnectionState.DISCONNECTED)
        return combine(eligible.map { it.connectionState }) { states ->
            when {
                routeConnected(payloadSize, deliveryPolicy) != null -> ConnectionState.CONNECTED
                states.any { it == ConnectionState.CONNECTING } -> ConnectionState.CONNECTING
                else -> ConnectionState.DISCONNECTED
            }
        }.distinctUntilChanged()
    }

    fun activeTransport(
        payloadSize: Int,
        deliveryPolicy: DeliveryPolicy,
    ): Flow<Transport?> {
        val eligible = eligibleTransports(payloadSize, deliveryPolicy)
        if (eligible.isEmpty()) return flowOf(null)
        val connectionChanges = combine(eligible.map { it.connectionState }) { Unit }
        val orderChanges = priorityChanges ?: flowOf(priorityOrder())
        return combine(connectionChanges, orderChanges) { _, _ ->
            routeConnected(payloadSize, deliveryPolicy)
        }.distinctUntilChanged()
    }

    suspend fun send(
        frame: ByteArray,
        deliveryPolicy: DeliveryPolicy,
    ): Boolean {
        val transport = routeConnected(frame.size, deliveryPolicy) ?: return false
        transport.send(frame, deliveryPolicy)
        return true
    }

    private fun eligibleTransports(
        payloadSize: Int,
        deliveryPolicy: DeliveryPolicy,
    ): List<Transport> =
        transports.filter {
            it.maxPayload >= payloadSize && deliveryPolicy in it.supportedDeliveryPolicies
        }

    private fun preference(kind: TransportKind): Int {
        val order = TransportPriority.normalize(priorityOrder())
        val index = order.indexOf(identifierFor(kind))
        if (index < 0) return -1
        return order.size - index
    }

    private fun identifierFor(kind: TransportKind): String =
        when (kind) {
            TransportKind.LAN -> TransportPriority.LAN
            TransportKind.USB -> TransportPriority.USB
            TransportKind.BLE -> TransportPriority.BLE
            TransportKind.CLOUD -> TransportPriority.CLOUD
        }
}
