package com.skeinlink.core.pairing

import kotlinx.serialization.ExperimentalSerializationApi
import kotlinx.serialization.Serializable
import kotlinx.serialization.SerializationException
import kotlinx.serialization.cbor.Cbor
import kotlinx.serialization.decodeFromByteArray
import kotlinx.serialization.encodeToByteArray

const val CURRENT_PAIRING_PROTOCOL_VERSION = 1

const val FINGERPRINT_SIZE_BYTES = 32

const val PAIRING_NONCE_SIZE_BYTES = 32

const val BLE_KEY_SIZE_BYTES = 32

const val MAX_PAIRING_OFFER_LIFETIME_MS = 10 * 60 * 1_000L

private const val MAX_STRING_FIELD_LENGTH = 128

class InvalidPairingPayload(
    message: String,
) : Exception(message)

@Serializable
data class PairingPayload(
    val protocolVersion: Int,
    val macDeviceId: String,
    val macName: String,
    val macHost: String,
    val macPort: Int,
    val macCertFingerprint: String,
    val pairingNonce: String,
    val expiresAt: Long,
    val macBleStaticKey: String? = null,
    val peerPlatform: String? = null,
) {
    init {
        if (macDeviceId.isBlank() || macDeviceId.length > MAX_STRING_FIELD_LENGTH) {
            throw InvalidPairingPayload("macDeviceId must be non-blank and at most $MAX_STRING_FIELD_LENGTH chars")
        }
        if (macName.isBlank() || macName.length > MAX_STRING_FIELD_LENGTH) {
            throw InvalidPairingPayload("macName must be non-blank and at most $MAX_STRING_FIELD_LENGTH chars")
        }
        if (macHost.isBlank() || macHost.length > MAX_STRING_FIELD_LENGTH) {
            throw InvalidPairingPayload("macHost must be non-blank and at most $MAX_STRING_FIELD_LENGTH chars")
        }
        if (macPort !in 1..65535) {
            throw InvalidPairingPayload("macPort must be a valid TCP port (1..65535), was $macPort")
        }
        val fingerprintSize =
            macCertFingerprint.hexDecodedSizeOrNull(String::hexFingerprintToBytes)
        if (fingerprintSize != FINGERPRINT_SIZE_BYTES) {
            throw InvalidPairingPayload(
                "macCertFingerprint must be a valid $FINGERPRINT_SIZE_BYTES-byte hex " +
                    "fingerprint, decoded to $fingerprintSize bytes",
            )
        }
        val nonceSize = pairingNonce.hexDecodedSizeOrNull(String::hexNonceToBytes)
        if (nonceSize != PAIRING_NONCE_SIZE_BYTES) {
            throw InvalidPairingPayload(
                "pairingNonce must be a valid $PAIRING_NONCE_SIZE_BYTES-byte hex nonce, " +
                    "decoded to $nonceSize bytes",
            )
        }
        if (expiresAt <= 0) {
            throw InvalidPairingPayload("expiresAt must be a positive epoch-millis timestamp, was $expiresAt")
        }
        macBleStaticKey?.let { key ->
            val bleKeySize = key.hexDecodedSizeOrNull(String::hexBleKeyToBytes)
            if (bleKeySize != BLE_KEY_SIZE_BYTES) {
                throw InvalidPairingPayload(
                    "macBleStaticKey must be a valid $BLE_KEY_SIZE_BYTES-byte hex key, decoded to $bleKeySize bytes",
                )
            }
        }
        peerPlatform?.let { platform ->
            if (platform.isBlank() || platform.length > MAX_STRING_FIELD_LENGTH) {
                throw InvalidPairingPayload(
                    "peerPlatform must be non-blank and at most $MAX_STRING_FIELD_LENGTH chars",
                )
            }
        }
    }

    fun isExpired(nowMillis: Long = System.currentTimeMillis()): Boolean = nowMillis >= expiresAt

    fun isWithinValidityWindow(nowMillis: Long = System.currentTimeMillis()): Boolean {
        if (isExpired(nowMillis)) return false
        val latestAllowed =
            if (nowMillis > Long.MAX_VALUE - MAX_PAIRING_OFFER_LIFETIME_MS) {
                Long.MAX_VALUE
            } else {
                nowMillis + MAX_PAIRING_OFFER_LIFETIME_MS
            }
        return expiresAt <= latestAllowed
    }

    fun toDeviceInfo(
        pairedAt: Long,
        lastSeen: Long,
    ): DeviceInfo =
        DeviceInfo(
            id = macDeviceId,
            name = macName,
            deviceType = resolveDesktopDeviceType(peerPlatform = peerPlatform, deviceId = macDeviceId),
            host = macHost,
            port = macPort,
            tlsFingerprint = macCertFingerprint,
            pairedAt = pairedAt,
            lastSeen = lastSeen,
            isReachable = true,
        )
}

class UnsupportedPairingProtocolVersion(
    val foundVersion: Int,
) : Exception(
        "Unsupported pairing protocol version: $foundVersion (this build supports $CURRENT_PAIRING_PROTOCOL_VERSION)",
    )

@OptIn(ExperimentalSerializationApi::class)
object PairingPayloadCodec {
    fun encode(payload: PairingPayload): ByteArray = Cbor.encodeToByteArray(payload)

    fun decode(bytes: ByteArray): PairingPayload {
        val payload = Cbor.decodeFromByteArray<PairingPayload>(bytes)
        if (payload.protocolVersion != CURRENT_PAIRING_PROTOCOL_VERSION) {
            throw UnsupportedPairingProtocolVersion(payload.protocolVersion)
        }
        return payload
    }
}
