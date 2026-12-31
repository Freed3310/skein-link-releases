package com.skeinlink.features.pairing

import android.content.Context
import android.util.Log
import androidx.datastore.core.DataMigration
import androidx.datastore.core.DataStore
import androidx.datastore.preferences.core.Preferences
import androidx.datastore.preferences.core.edit
import androidx.datastore.preferences.core.stringPreferencesKey
import androidx.datastore.preferences.preferencesDataStore
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.DeviceInfoCodec
import com.skeinlink.core.pairing.DeviceType
import com.skeinlink.core.pairing.PairedDeviceStore
import com.skeinlink.core.pairing.PairingRegistry
import com.skeinlink.core.pairing.PairingRegistryCodec
import com.skeinlink.core.pairing.hexBleKeyToBytes
import com.skeinlink.core.pairing.resolvedDesktopType
import com.skeinlink.core.pairing.toHexBleKey
import com.skeinlink.identity.BlePeerIdentity
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.map
import kotlinx.serialization.SerializationException
import java.util.Base64

private const val TAG = "PairedDeviceDataStore"
internal val LEGACY_PAIRING_KEY = stringPreferencesKey("paired_device_cbor_b64")
internal val PAIRING_REGISTRY_KEY = stringPreferencesKey("pairing_registry_v2_cbor_b64")
private val Context.pairingDataStore by preferencesDataStore(
    name = "pairing",
    produceMigrations = { context ->
        listOf(
            PairingRegistryMigration {
                BlePeerIdentity.pinnedPublicKey(context)?.takeIf { it.size == 32 }?.toHexBleKey()
            },
        )
    },
)

class PairedDeviceDataStore internal constructor(
    internal val dataStore: DataStore<Preferences>,
) : PairedDeviceStore {
    constructor(context: Context) : this(context.applicationContext.pairingDataStore)

    val registry: Flow<PairingRegistry> = dataStore.data.map(Preferences::readRegistry)

    suspend fun addConfirmed(
        expectedRevision: Long,
        device: DeviceInfo,
        x25519PublicKey: String?,
        preparationNonce: String? = null,
    ) = updateSelection(expectedRevision) { it.addConfirmed(device, x25519PublicKey, preparationNonce) }

    suspend fun select(
        expectedRevision: Long,
        macId: String,
    ) = updateSelection(expectedRevision) { it.select(macId) }

    suspend fun forget(
        expectedRevision: Long,
        macId: String,
    ) = updateSelection(expectedRevision) { it.forget(macId) }

    suspend fun confirmActivation(
        expectedRevision: Long,
        macId: String,
    ) = updateSelection(expectedRevision) { current ->
        val mac = current.activeMac
        check(mac?.device?.id == macId && mac.preparationNonce != null)
        if (mac.activationConfirmed) {
            current
        } else {
            current.copy(
                macs = current.macs.map { if (it == mac) it.copy(activationConfirmed = true) else it },
            )
        }
    }

    suspend fun pinPeerKey(
        selectionRevision: Long,
        macId: String,
        publicKey: ByteArray,
    ): Boolean {
        require(publicKey.size == 32)
        val saved =
            dataStore
                .edit { preferences ->
                    val current = preferences.readRegistry()
                    val active = current.activeMac ?: return@edit
                    if (current.selectionRevision != selectionRevision || active.device.id != macId) return@edit
                    if (active.x25519PublicKey != null) return@edit
                    val pinned = active.copy(x25519PublicKey = publicKey.toHexBleKey())
                    preferences[PAIRING_REGISTRY_KEY] =
                        current.copy(macs = current.macs.map { if (it == active) pinned else it }).encode()
                }.readRegistry()
        return saved.selectionRevision == selectionRevision &&
            saved.activeMac
                ?.takeIf { it.device.id == macId }
                ?.x25519PublicKey
                ?.hexBleKeyToBytes()
                ?.contentEquals(publicKey) == true
    }

    private suspend fun updateSelection(
        expectedRevision: Long,
        update: (PairingRegistry) -> PairingRegistry,
    ): PairingRegistry =
        dataStore
            .edit { preferences ->
                val current = preferences.readRegistry()
                check(current.selectionRevision == expectedRevision) { "Pairing selection changed" }
                val next = update(current)
                if (next != current) preferences[PAIRING_REGISTRY_KEY] = next.encode()
            }.readRegistry()

    override suspend fun save(device: DeviceInfo) {
        dataStore.edit { preferences ->
            val current = preferences.readRegistry()
            val active = current.activeMac?.device
            if (active?.id == device.id && active.tlsFingerprint == device.tlsFingerprint) return@edit
            check(current.macs.isEmpty()) { "The original pairing flow requires an empty registry" }
            preferences[PAIRING_REGISTRY_KEY] = current.addConfirmed(device, null).encode()
        }
    }

    override suspend fun load(): DeviceInfo? = registry.first().activeMac?.device

    suspend fun updateEndpoint(
        device: DeviceInfo,
        host: String,
        port: Int,
        lastSeen: Long = System.currentTimeMillis(),
    ) {
        dataStore.edit { preferences ->
            val current = preferences.readRegistry()
            val mac = current.activeMac ?: return@edit
            if (mac.device.id != device.id ||
                mac.device.pairedAt != device.pairedAt ||
                mac.device.tlsFingerprint != device.tlsFingerprint
            ) {
                return@edit
            }
            val updated = current.updateEndpoint(device.id, mac.trustRevision, host, port, lastSeen)
            preferences[PAIRING_REGISTRY_KEY] = updated.encode()
        }
    }

    override suspend fun clear() {
        dataStore.edit { preferences ->
            val current = preferences.readRegistry()
            check(current.macs.size <= 1) { "Use pair-specific removal for a multi-Mac registry" }
            preferences.remove(LEGACY_PAIRING_KEY)
            val cleared = PairingRegistry(selectionRevision = current.selectionRevision + 1)
            preferences[PAIRING_REGISTRY_KEY] = cleared.encode()
        }
    }
}

internal class PairingRegistryMigration(
    private val legacyBlePin: () -> String?,
) : DataMigration<Preferences> {
    override suspend fun shouldMigrate(currentData: Preferences): Boolean =
        currentData[PAIRING_REGISTRY_KEY] == null && currentData[LEGACY_PAIRING_KEY] != null

    override suspend fun migrate(currentData: Preferences): Preferences {
        val legacy = currentData[LEGACY_PAIRING_KEY]?.let(::decodeLegacyDevice) ?: return currentData
        val pin =
            try {
                legacyBlePin()
            } catch (e: IllegalArgumentException) {
                Log.w(TAG, "Could not read legacy BLE pin", e)
                null
            }
        val registry = PairingRegistry().addConfirmed(legacy, pin)
        return currentData.toMutablePreferences().apply {
            this[PAIRING_REGISTRY_KEY] = registry.encode()
            remove(LEGACY_PAIRING_KEY)
        }
    }

    override suspend fun cleanUp() = Unit

    private fun decodeLegacyDevice(encoded: String): DeviceInfo? =
        try {
            DeviceInfoCodec.decode(Base64.getDecoder().decode(encoded))
        } catch (e: IllegalArgumentException) {
            Log.w(TAG, "Corrupt paired-device Base64, discarding", e)
            null
        } catch (e: SerializationException) {
            Log.w(TAG, "Corrupt paired-device CBOR, discarding", e)
            null
        }
}

suspend fun PairedDeviceDataStore.updateDeviceType(
    macId: String,
    trustRevision: Long,
    deviceType: DeviceType,
) {
    if (deviceType == DeviceType.ANDROID) return
    dataStore.edit { preferences ->
        val current = preferences.readRegistry()
        val updated = current.updateDeviceType(macId, trustRevision, deviceType)
        if (updated != current) {
            preferences[PAIRING_REGISTRY_KEY] = updated.encode()
        }
    }
}

private fun Preferences.readRegistry(): PairingRegistry {
    val decoded =
        this[PAIRING_REGISTRY_KEY]?.let { PairingRegistryCodec.decode(Base64.getDecoder().decode(it)) }
            ?: return PairingRegistry()
    val normalizedMacs =
        decoded.macs.map { mac ->
            val resolved = mac.device.resolvedDesktopType()
            if (resolved != mac.device.deviceType) {
                mac.copy(device = mac.device.copy(deviceType = resolved))
            } else {
                mac
            }
        }
    return if (normalizedMacs == decoded.macs) decoded else decoded.copy(macs = normalizedMacs)
}

private fun PairingRegistry.encode(): String = Base64.getEncoder().encodeToString(PairingRegistryCodec.encode(this))
