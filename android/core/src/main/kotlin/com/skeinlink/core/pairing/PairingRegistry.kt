package com.skeinlink.core.pairing

import kotlinx.serialization.Serializable

@Serializable
data class SavedMac(
    val device: DeviceInfo,
    val trustRevision: Long,
    val x25519PublicKey: String? = null,
    val preparationNonce: String? = null,
    val activationConfirmed: Boolean = false,
) {
    init {
        require(device.deviceType != DeviceType.ANDROID && device.id.isNotBlank())
        require(trustRevision > 0)
        x25519PublicKey?.let { require(it.hexBleKeyToBytes().size == 32) }
        preparationNonce?.let {
            require(
                it.hexNonceToBytes().size == PAIRING_NONCE_SIZE_BYTES && x25519PublicKey != null,
            )
        }
    }
}

@Serializable
data class PairingRegistry(
    val macs: List<SavedMac> = emptyList(),
    val activeMacId: String? = null,
    val selectionRevision: Long = 0,
) {
    init {
        require(macs.map { it.device.id }.distinct().size == macs.size)
        require(activeMacId == null || macs.any { it.device.id == activeMacId })
        require(selectionRevision >= 0 && macs.all { it.trustRevision <= selectionRevision })
    }

    val activeMac: SavedMac? get() = macs.firstOrNull { it.device.id == activeMacId }

    fun addConfirmed(
        device: DeviceInfo,
        x25519PublicKey: String?,
        preparationNonce: String? = null,
    ): PairingRegistry {
        require(macs.none { it.device.id == device.id }) { "Mac already saved" }
        val revision = selectionRevision + 1
        return copy(
            macs = macs + SavedMac(device, revision, x25519PublicKey, preparationNonce),
            activeMacId = device.id,
            selectionRevision = revision,
        )
    }

    fun select(macId: String): PairingRegistry =
        if (macId == activeMacId) this else copy(activeMacId = macId, selectionRevision = selectionRevision + 1)

    fun forget(macId: String): PairingRegistry {
        require(macs.any { it.device.id == macId })
        val remaining = macs.filterNot { it.device.id == macId }
        val selectionChanged = activeMacId == macId || activeMacId == null && remaining.isNotEmpty()
        return copy(
            macs = remaining,
            activeMacId = if (selectionChanged) remaining.firstOrNull()?.device?.id else activeMacId,
            selectionRevision = if (selectionChanged) selectionRevision + 1 else selectionRevision,
        )
    }

    fun updateDeviceType(
        macId: String,
        trustRevision: Long,
        deviceType: DeviceType,
    ): PairingRegistry =
        if (deviceType == DeviceType.ANDROID) {
            this
        } else {
            copy(
                macs =
                    macs.map { mac ->
                        if (mac.device.id == macId &&
                            mac.trustRevision == trustRevision &&
                            mac.device.deviceType != deviceType
                        ) {
                            mac.copy(device = mac.device.copy(deviceType = deviceType))
                        } else {
                            mac
                        }
                    },
            )
        }

    fun updateEndpoint(
        macId: String,
        trustRevision: Long,
        host: String,
        port: Int,
        lastSeen: Long,
    ): PairingRegistry =
        copy(
            macs =
                macs.map { mac ->
                    if (mac.device.id == macId && mac.trustRevision == trustRevision) {
                        val device = mac.device.copy(host = host, port = port, lastSeen = lastSeen, isReachable = true)
                        mac.copy(device = device)
                    } else {
                        mac
                    }
                },
        )
}
