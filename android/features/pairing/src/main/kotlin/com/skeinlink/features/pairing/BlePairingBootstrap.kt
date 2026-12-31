package com.skeinlink.features.pairing

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import androidx.core.content.ContextCompat
import com.skeinlink.core.transport.ConnectionState
import com.skeinlink.identity.BlePeerIdentity
import com.skeinlink.identity.BleStaticIdentity
import com.skeinlink.transportble.BleGattServerManager
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.withTimeoutOrNull

class BlePairingBootstrap(
    private val context: Context,
) {
    private var server: BleGattServerManager? = null

    fun start() {
        if (server != null || !hasBlePermissions()) return
        val manager = BleGattServerManager(context)
        server = manager
        manager.start()
    }

    fun stop() {
        server?.stop()
        server = null
    }

    suspend fun awaitHandshake(timeoutMs: Long): ByteArray? {
        val manager = server ?: return null
        return withTimeoutOrNull(timeoutMs) {
            manager.connectionState.first { it == ConnectionState.CONNECTED }
            manager.remoteStaticPublicKey
        }
    }

    fun localStaticPublicKey(): ByteArray = BleStaticIdentity.getOrCreate(context).publicKeyRaw

    fun clearPeerIdentity() {
        BlePeerIdentity.clear(context)
    }

    private fun hasBlePermissions(): Boolean =
        ContextCompat.checkSelfPermission(context, Manifest.permission.BLUETOOTH_ADVERTISE) ==
            PackageManager.PERMISSION_GRANTED &&
            ContextCompat.checkSelfPermission(context, Manifest.permission.BLUETOOTH_CONNECT) ==
            PackageManager.PERMISSION_GRANTED
}
