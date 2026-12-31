package com.skeinlink.transportble

import android.content.Context
import android.util.Log
import com.skeinlink.core.transport.ConnectionState
import com.skeinlink.core.transport.DeliveryPolicy
import com.skeinlink.core.transport.Transport
import com.skeinlink.core.transport.TransportKind
import com.skeinlink.core.transport.TransportQuality
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.withTimeoutOrNull

private const val MINIMUM_ATT_MTU = 23
private const val ATT_HEADER_BYTES = 3
private const val FRAME_HEADER_BYTES = 6
private const val MAXIMUM_CHUNKS = 4_096
private const val CIPHER_OVERHEAD_BYTES = 12 + 16
private const val MAX_REASSEMBLED_BLE_PAYLOAD_BYTES =
    MAXIMUM_CHUNKS * (MINIMUM_ATT_MTU - ATT_HEADER_BYTES - FRAME_HEADER_BYTES) - CIPHER_OVERHEAD_BYTES

class BleTransport(
    context: Context,
    expectedPeerKey: ByteArray? = null,
    discoveryUuid: java.util.UUID = GattProfile.SERVICE_UUID,
) : Transport {
    override val kind = TransportKind.BLE

    override val maxPayload = MAX_REASSEMBLED_BLE_PAYLOAD_BYTES
    override var quality: TransportQuality = TransportQuality.UNKNOWN
        private set
    override val supportedDeliveryPolicies = setOf(DeliveryPolicy.LATEST_STATE, DeliveryPolicy.LIVE_EVENT)

    private val gattServer = BleGattServerManager(context, expectedPeerKey, discoveryUuid)

    override val connectionState: StateFlow<ConnectionState> = gattServer.connectionState
    override val incoming: Flow<ByteArray> = gattServer.incoming

    fun start() {
        gattServer.start()
        quality = TransportQuality.POOR
    }

    suspend fun notifyPeerSwitch() {
        if (connectionState.value != ConnectionState.CONNECTED) return
        try {
            withTimeoutOrNull(1_000) { gattServer.send("SLSWITCH".toByteArray()) }
                ?: Log.w("BleTransport", "Peer switch notification timed out")
        } catch (e: SecurityException) {
            Log.w("BleTransport", "Bluetooth permission lost during peer switch", e)
        }
    }

    fun stop() {
        gattServer.stop()
    }

    override suspend fun send(
        frame: ByteArray,
        deliveryPolicy: DeliveryPolicy,
    ) {
        when (deliveryPolicy) {
            DeliveryPolicy.LATEST_STATE -> gattServer.send(frame)
            DeliveryPolicy.LIVE_EVENT -> gattServer.sendNotification(frame)
        }
    }
}
