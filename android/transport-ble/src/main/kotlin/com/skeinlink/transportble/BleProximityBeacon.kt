package com.skeinlink.transportble

import android.annotation.SuppressLint
import android.bluetooth.le.AdvertiseCallback
import android.bluetooth.le.AdvertiseData
import android.bluetooth.le.AdvertiseSettings
import android.bluetooth.le.AdvertiseSettings.ADVERTISE_MODE_BALANCED
import android.bluetooth.le.AdvertiseSettings.ADVERTISE_MODE_LOW_LATENCY
import android.bluetooth.le.BluetoothLeAdvertiser
import android.os.ParcelUuid
import android.util.Log
import com.skeinlink.core.pairing.DeviceType
import java.nio.ByteBuffer
import java.security.MessageDigest
import java.util.UUID

internal fun proximityUuid(
    peer: DeviceType?,
    handshakeHash: ByteArray,
): UUID? {
    if (peer != DeviceType.WINDOWS) return null
    val digest = MessageDigest.getInstance("SHA-256")
    digest.update("SkeinLink/BLE/RSSI/v1".toByteArray())
    val bytes = ByteBuffer.wrap(digest.digest(handshakeHash))
    return UUID(bytes.long, bytes.long)
}

internal enum class ProximityRequest {
    START,
    BURST,
    STOP,
}

internal fun proximityRequest(payload: ByteArray): ProximityRequest? =
    when {
        payload.size != 8 -> null
        payload.contentEquals("SLRSSI1+".toByteArray()) -> ProximityRequest.START
        payload.contentEquals("SLRSSI2+".toByteArray()) -> ProximityRequest.BURST
        payload.contentEquals("SLRSSI1-".toByteArray()) -> ProximityRequest.STOP
        else -> null
    }

@SuppressLint("MissingPermission")
internal class BleProximityBeacon {
    private var active: Pair<BluetoothLeAdvertiser, AdvertiseCallback>? = null

    @Synchronized
    fun start(
        advertiser: BluetoothLeAdvertiser?,
        uuid: UUID,
        burst: Boolean,
    ) {
        stop()
        if (advertiser == null) {
            Log.w(TAG, "No advertiser for Windows RSSI")
            return
        }
        val callback =
            object : AdvertiseCallback() {
                override fun onStartSuccess(settingsInEffect: AdvertiseSettings) {
                    Log.i(TAG, "Windows RSSI beacon started burst=$burst")
                }

                override fun onStartFailure(errorCode: Int) {
                    Log.w(TAG, "Windows RSSI beacon rejected: $errorCode")
                }
            }
        val mode = if (burst) ADVERTISE_MODE_LOW_LATENCY else ADVERTISE_MODE_BALANCED
        val settings =
            AdvertiseSettings
                .Builder()
                .setConnectable(false)
                .setTimeout(if (burst) BURST_MS else LEASE_MS)
                .setAdvertiseMode(mode)
                .setTxPowerLevel(AdvertiseSettings.ADVERTISE_TX_POWER_MEDIUM)
                .build()
        val data = AdvertiseData.Builder().addServiceUuid(ParcelUuid(uuid)).build()
        try {
            advertiser.startAdvertising(settings, data, callback)
            active = advertiser to callback
        } catch (error: SecurityException) {
            Log.w(TAG, "Bluetooth advertising permission unavailable", error)
        } catch (error: IllegalStateException) {
            Log.w(TAG, "Cannot start Windows RSSI beacon", error)
        }
    }

    @Synchronized
    fun stop() {
        val (advertiser, callback) = active ?: return
        active = null
        try {
            advertiser.stopAdvertising(callback)
            Log.i(TAG, "Windows RSSI beacon stopped")
        } catch (error: SecurityException) {
            Log.w(TAG, "Bluetooth advertising permission unavailable", error)
        } catch (error: IllegalStateException) {
            Log.w(TAG, "Cannot stop Windows RSSI beacon", error)
        }
    }

    private companion object {
        const val BURST_MS = 6_000
        const val LEASE_MS = 30_000
        const val TAG = "BleProximityBeacon"
    }
}
