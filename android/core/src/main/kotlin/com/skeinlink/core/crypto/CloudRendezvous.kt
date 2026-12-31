package com.skeinlink.core.crypto

import java.nio.ByteBuffer
import java.security.MessageDigest
import javax.crypto.KeyAgreement
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec

data class CloudRelayCredential(
    val channelId: ByteArray,
    val proof: ByteArray,
)

enum class CloudRelayService(
    val wireId: Int,
    val derivationName: String,
) {
    CONTROL(0, "control"),
    FILES(1, "files"),
    MIRROR(2, "mirror"),
    MICROPHONE(3, "microphone"),
    CAMERA(4, "camera"),
    ;

    companion object {
        fun fromName(service: String?): CloudRelayService =
            when (service) {
                null -> CONTROL
                "files" -> FILES
                "mirror" -> MIRROR
                "microphone" -> MICROPHONE
                "camera" -> CAMERA
                else -> throw IllegalArgumentException("Unknown cloud relay service $service")
            }
    }
}

object CloudRendezvous {
    private val PAIR_DOMAIN = "SkeinLink-Cloud-Relay-Pair-v2".toByteArray(Charsets.US_ASCII)
    private val CHANNEL_DOMAIN = "SkeinLink-Cloud-Relay-Channel-v2".toByteArray(Charsets.US_ASCII)

    fun channelId(
        pairId: String,
        localStatic: BleX25519KeyPair,
        remoteStaticPublicRaw: ByteArray,
        service: String? = null,
        epoch: Long = 0,
        requestId: String? = null,
    ): ByteArray = credential(pairId, localStatic, remoteStaticPublicRaw, service, epoch, requestId).channelId

    fun credential(
        pairId: String,
        localStatic: BleX25519KeyPair,
        remoteStaticPublicRaw: ByteArray,
        service: String? = null,
        epoch: Long = 0,
        requestId: String? = null,
    ): CloudRelayCredential {
        require(pairId.isNotBlank()) { "Cloud pair id must not be blank" }
        require(epoch >= 0) { "Cloud relay epoch must not be negative" }
        require(requestId == null || requestId.isNotBlank()) { "Cloud data request id must not be blank" }
        require(requestId == null || service != null) { "Cloud control credential cannot have a request id" }
        val relayService = CloudRelayService.fromName(service)
        val remote = BleX25519.publicKeyFromRaw(remoteStaticPublicRaw)
        val sharedSecret =
            KeyAgreement
                .getInstance("X25519")
                .apply {
                    init(localStatic.privateKey)
                    doPhase(remote, true)
                }.generateSecret()
        return try {
            val pairIdBytes = lengthPrefixed(pairId.toByteArray(Charsets.UTF_8))
            val epochBytes = ByteBuffer.allocate(Long.SIZE_BYTES).putLong(epoch).array()
            val requestScope =
                requestId?.let { lengthPrefixed(it.toByteArray(Charsets.UTF_8)) }
                    ?: byteArrayOf()
            val pairEpochId = hmac(sharedSecret, PAIR_DOMAIN + pairIdBytes + epochBytes).copyOf(PAIR_ID_BYTES)
            val capability =
                hmac(
                    sharedSecret,
                    CHANNEL_DOMAIN +
                        pairIdBytes +
                        lengthPrefixed(relayService.derivationName.toByteArray(Charsets.US_ASCII)) +
                        epochBytes +
                        requestScope,
                ).copyOf(CAPABILITY_BYTES)
            val proof = epochBytes + pairEpochId + byteArrayOf(relayService.wireId.toByte()) + capability
            CloudRelayCredential(
                channelId = MessageDigest.getInstance("SHA-256").digest(proof),
                proof = proof,
            )
        } finally {
            sharedSecret.fill(0)
        }
    }

    private fun lengthPrefixed(value: ByteArray): ByteArray =
        byteArrayOf(
            (value.size ushr 24).toByte(),
            (value.size ushr 16).toByte(),
            (value.size ushr 8).toByte(),
            value.size.toByte(),
        ) + value

    private fun hmac(
        key: ByteArray,
        value: ByteArray,
    ): ByteArray =
        Mac
            .getInstance("HmacSHA256")
            .apply { init(SecretKeySpec(key, "HmacSHA256")) }
            .doFinal(value)

    private const val PAIR_ID_BYTES = 12
    private const val CAPABILITY_BYTES = 11
}
