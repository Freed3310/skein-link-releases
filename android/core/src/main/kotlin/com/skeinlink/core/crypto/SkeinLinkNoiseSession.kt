package com.skeinlink.core.crypto

import java.security.MessageDigest

data class SkeinLinkNoiseSession(
    val sendCipher: BleSessionCipher,
    val receiveCipher: BleSessionCipher,
    val remoteStaticPublicKey: ByteArray,
    val handshakeHash: ByteArray,
)

data class SkeinLinkNoiseResponderFinished(
    val message: ByteArray,
    val session: SkeinLinkNoiseSession,
)

class SkeinLinkNoiseInitiator(
    localStatic: BleX25519KeyPair,
    private val domain: ByteArray,
    private val expectedRemoteStaticPublicKey: ByteArray?,
    localEphemeral: BleX25519KeyPair = BleX25519.generateKeyPair(),
) {
    private val handshake =
        NoiseXXHandshake.initiator(
            localStatic = localStatic,
            localEphemeral = localEphemeral,
            prologue = skeinLinkNoisePrologue(domain),
        )
    private var pendingSession: SkeinLinkNoiseSession? = null

    fun messageOne(): ByteArray = encodeNoiseEnvelope(NoiseEnvelopeType.ONE, handshake.writeMessage())

    fun receiveMessageTwo(message: ByteArray): ByteArray {
        handshake.readMessage(decodeNoiseEnvelope(message, NoiseEnvelopeType.TWO))
        verifyRemoteIdentity(handshake.remoteStaticPublicKey, expectedRemoteStaticPublicKey)
        val messageThree = handshake.writeMessage()
        pendingSession = completedSession(handshake, domain)
        return encodeNoiseEnvelope(NoiseEnvelopeType.THREE, messageThree)
    }

    fun receiveFinished(message: ByteArray): SkeinLinkNoiseSession {
        val session = pendingSession ?: throw NoiseHandshakeRejected("Noise XX message 3 has not been sent")
        val plaintext = session.receiveCipher.decrypt(decodeNoiseEnvelope(message, NoiseEnvelopeType.FINISHED))
        if (!MessageDigest.isEqual(skeinLinkNoiseFinished(session.handshakeHash), plaintext)) {
            throw NoiseHandshakeRejected("Noise XX Finished payload does not match the handshake")
        }
        pendingSession = null
        return session
    }
}

class SkeinLinkNoiseResponder(
    localStatic: BleX25519KeyPair,
    private val domain: ByteArray,
    private val expectedRemoteStaticPublicKey: ByteArray?,
    localEphemeral: BleX25519KeyPair = BleX25519.generateKeyPair(),
) {
    private val handshake =
        NoiseXXHandshake.responder(
            localStatic = localStatic,
            localEphemeral = localEphemeral,
            prologue = skeinLinkNoisePrologue(domain),
        )

    fun receiveMessageOne(message: ByteArray): ByteArray {
        handshake.readMessage(decodeNoiseEnvelope(message, NoiseEnvelopeType.ONE))
        return encodeNoiseEnvelope(NoiseEnvelopeType.TWO, handshake.writeMessage())
    }

    fun receiveMessageThree(message: ByteArray): SkeinLinkNoiseResponderFinished {
        handshake.readMessage(decodeNoiseEnvelope(message, NoiseEnvelopeType.THREE))
        verifyRemoteIdentity(handshake.remoteStaticPublicKey, expectedRemoteStaticPublicKey)
        val session = completedSession(handshake, domain)
        val finished = session.sendCipher.encrypt(skeinLinkNoiseFinished(session.handshakeHash))
        return SkeinLinkNoiseResponderFinished(
            message = encodeNoiseEnvelope(NoiseEnvelopeType.FINISHED, finished),
            session = session,
        )
    }
}

private enum class NoiseEnvelopeType(
    val wireValue: Byte,
    val bodySize: Int,
) {
    ONE(1, 32),
    TWO(2, 96),
    THREE(3, 64),
    FINISHED(4, 85),
}

private fun encodeNoiseEnvelope(
    type: NoiseEnvelopeType,
    body: ByteArray,
): ByteArray {
    if (body.size != type.bodySize) {
        throw NoiseHandshakeRejected("Noise AKE ${type.name} body has ${body.size} bytes, expected ${type.bodySize}")
    }
    return NOISE_ENVELOPE_MAGIC + byteArrayOf(type.wireValue) + body
}

private fun decodeNoiseEnvelope(
    message: ByteArray,
    expectedType: NoiseEnvelopeType,
): ByteArray {
    val expectedSize = NOISE_ENVELOPE_MAGIC.size + 1 + expectedType.bodySize
    if (message.size != expectedSize ||
        !message.copyOfRange(0, NOISE_ENVELOPE_MAGIC.size).contentEquals(NOISE_ENVELOPE_MAGIC)
    ) {
        throw NoiseHandshakeRejected("Noise AKE envelope has invalid magic or size")
    }
    if (message[NOISE_ENVELOPE_MAGIC.size] != expectedType.wireValue) {
        throw NoiseHandshakeRejected("Noise AKE envelope is out of order")
    }
    return message.copyOfRange(NOISE_ENVELOPE_MAGIC.size + 1, message.size)
}

private fun completedSession(
    handshake: NoiseXXHandshake,
    domain: ByteArray,
): SkeinLinkNoiseSession {
    val keys = handshake.splitKeys()
    val hash = handshake.handshakeHash()
    val associatedData = skeinLinkNoiseAssociatedData(hash, domain)
    return SkeinLinkNoiseSession(
        sendCipher = BleSessionCipher(keys.sendKey, associatedData),
        receiveCipher = BleSessionCipher(keys.receiveKey, associatedData),
        remoteStaticPublicKey = requireNotNull(handshake.remoteStaticPublicKey),
        handshakeHash = hash,
    )
}

private fun verifyRemoteIdentity(
    actual: ByteArray?,
    expected: ByteArray?,
) {
    if (expected != null && (actual == null || !MessageDigest.isEqual(expected, actual))) {
        throw NoiseHandshakeRejected("Noise XX remote static identity does not match the paired device")
    }
}

private fun skeinLinkNoisePrologue(domain: ByteArray): ByteArray =
    SKEINLINK_NOISE_PROLOGUE_PREFIX + encodedNoiseDomain(domain)

private fun skeinLinkNoiseAssociatedData(
    handshakeHash: ByteArray,
    domain: ByteArray,
): ByteArray = handshakeHash + encodedNoiseDomain(domain)

private fun encodedNoiseDomain(domain: ByteArray): ByteArray {
    if (!ALLOWED_NOISE_DOMAINS.any { it.contentEquals(domain) }) {
        throw NoiseHandshakeRejected("Unsupported Skein Link AKE v2 domain")
    }
    return byteArrayOf((domain.size ushr 8).toByte(), domain.size.toByte()) + domain
}

private fun skeinLinkNoiseFinished(handshakeHash: ByteArray): ByteArray =
    SKEINLINK_NOISE_FINISHED_PREFIX + handshakeHash

private val NOISE_ENVELOPE_MAGIC = "SKA2".toByteArray(Charsets.US_ASCII)
private val SKEINLINK_NOISE_PROLOGUE_PREFIX = "SkeinLink-AKE-v2\u0000".toByteArray(Charsets.US_ASCII)
private val SKEINLINK_NOISE_FINISHED_PREFIX = "SkeinLink-AKE-Finished-v2".toByteArray(Charsets.US_ASCII)
private val ALLOWED_NOISE_DOMAINS = listOf(SessionDomain.BLE_V2, SessionDomain.USB_V2, SessionDomain.CLOUD_V2)
