package com.skeinlink.core.pairing

import kotlinx.serialization.ExperimentalSerializationApi
import kotlinx.serialization.cbor.Cbor
import kotlinx.serialization.decodeFromByteArray
import kotlinx.serialization.encodeToByteArray

@OptIn(ExperimentalSerializationApi::class)
object DeviceInfoCodec {
    fun encode(deviceInfo: DeviceInfo): ByteArray = Cbor.encodeToByteArray(deviceInfo)

    fun decode(bytes: ByteArray): DeviceInfo = Cbor.decodeFromByteArray(bytes)
}

@OptIn(ExperimentalSerializationApi::class)
object PairingRegistryCodec {
    fun encode(registry: PairingRegistry): ByteArray = Cbor.encodeToByteArray(registry)

    fun decode(bytes: ByteArray): PairingRegistry = Cbor.decodeFromByteArray(bytes)
}
