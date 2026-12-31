package com.skeinlink.core.crypto

import java.security.GeneralSecurityException
import java.security.MessageDigest
import java.security.PrivateKey
import java.security.PublicKey
import javax.crypto.Cipher
import javax.crypto.KeyAgreement
import javax.crypto.Mac
import javax.crypto.spec.IvParameterSpec
import javax.crypto.spec.SecretKeySpec

class NoiseHandshakeRejected(
    message: String,
    cause: Throwable? = null,
) : GeneralSecurityException(message, cause)

data class BleSessionKeys(
    val sendKey: ByteArray,
    val receiveKey: ByteArray,
)

class NoiseXXHandshake private constructor(
    private val role: Role,
    private val localStatic: BleX25519KeyPair,
    private val localEphemeral: BleX25519KeyPair,
    prologue: ByteArray,
) {
    enum class Role {
        INITIATOR,
        RESPONDER,
    }

    private enum class Action {
        WRITE_ONE,
        READ_ONE,
        WRITE_TWO,
        READ_TWO,
        WRITE_THREE,
        READ_THREE,
        COMPLETE,
    }

    private val symmetric = NoiseSymmetricState(PROTOCOL_NAME, prologue)
    private val remoteKeys = NoiseRemoteKeys()
    private var action = if (role == Role.INITIATOR) Action.WRITE_ONE else Action.READ_ONE

    val isComplete: Boolean
        get() = action == Action.COMPLETE

    val remoteStaticPublicKey: ByteArray?
        get() = remoteKeys.staticRaw()

    fun writeMessage(payload: ByteArray = ByteArray(0)): ByteArray =
        when (action) {
            Action.WRITE_ONE -> writeMessageOne(payload)
            Action.WRITE_TWO -> writeMessageTwo(payload)
            Action.WRITE_THREE -> writeMessageThree(payload)
            else -> throw NoiseHandshakeRejected("Noise XX is not ready to write at $action")
        }

    fun readMessage(message: ByteArray): ByteArray =
        when (action) {
            Action.READ_ONE -> readMessageOne(message)
            Action.READ_TWO -> readMessageTwo(message)
            Action.READ_THREE -> readMessageThree(message)
            else -> throw NoiseHandshakeRejected("Noise XX is not ready to read at $action")
        }

    fun handshakeHash(): ByteArray {
        if (!isComplete) throw NoiseHandshakeRejected("Noise XX handshake is not complete")
        return symmetric.handshakeHash()
    }

    fun splitKeys(): BleSessionKeys {
        if (!isComplete) throw NoiseHandshakeRejected("Noise XX handshake is not complete")
        val (initiatorToResponder, responderToInitiator) = symmetric.split()
        return if (role == Role.INITIATOR) {
            BleSessionKeys(sendKey = initiatorToResponder, receiveKey = responderToInitiator)
        } else {
            BleSessionKeys(sendKey = responderToInitiator, receiveKey = initiatorToResponder)
        }
    }

    private fun writeMessageOne(payload: ByteArray): ByteArray {
        symmetric.mixHash(localEphemeral.publicKeyRaw)
        action = Action.READ_TWO
        return localEphemeral.publicKeyRaw + symmetric.encryptAndHash(payload)
    }

    private fun readMessageOne(message: ByteArray): ByteArray {
        requireNoiseMessageSize(message, X25519_KEY_SIZE_BYTES, "message 1")
        val ephemeralRaw = message.copyOfRange(0, X25519_KEY_SIZE_BYTES)
        remoteKeys.setEphemeral(ephemeralRaw)
        symmetric.mixHash(ephemeralRaw)
        val payload = symmetric.decryptAndHash(message.copyOfRange(X25519_KEY_SIZE_BYTES, message.size))
        action = Action.WRITE_TWO
        return payload
    }

    private fun writeMessageTwo(payload: ByteArray): ByteArray {
        val remoteEphemeral = remoteKeys.requireEphemeral()
        symmetric.mixHash(localEphemeral.publicKeyRaw)
        symmetric.mixKey(noiseAgree(localEphemeral.privateKey, remoteEphemeral))
        val encryptedStatic = symmetric.encryptAndHash(localStatic.publicKeyRaw)
        symmetric.mixKey(noiseAgree(localStatic.privateKey, remoteEphemeral))
        val encryptedPayload = symmetric.encryptAndHash(payload)
        action = Action.READ_THREE
        return localEphemeral.publicKeyRaw + encryptedStatic + encryptedPayload
    }

    private fun readMessageTwo(message: ByteArray): ByteArray {
        requireNoiseMessageSize(message, MESSAGE_TWO_MIN_SIZE, "message 2")
        val ephemeralRaw = message.copyOfRange(0, X25519_KEY_SIZE_BYTES)
        remoteKeys.setEphemeral(ephemeralRaw)
        symmetric.mixHash(ephemeralRaw)
        symmetric.mixKey(noiseAgree(localEphemeral.privateKey, remoteKeys.requireEphemeral()))

        val staticEnd = X25519_KEY_SIZE_BYTES + ENCRYPTED_KEY_SIZE_BYTES
        remoteKeys.setStatic(symmetric.decryptAndHash(message.copyOfRange(X25519_KEY_SIZE_BYTES, staticEnd)))
        symmetric.mixKey(noiseAgree(localEphemeral.privateKey, remoteKeys.requireStatic()))
        val payload = symmetric.decryptAndHash(message.copyOfRange(staticEnd, message.size))
        action = Action.WRITE_THREE
        return payload
    }

    private fun writeMessageThree(payload: ByteArray): ByteArray {
        val encryptedStatic = symmetric.encryptAndHash(localStatic.publicKeyRaw)
        symmetric.mixKey(noiseAgree(localStatic.privateKey, remoteKeys.requireEphemeral()))
        val encryptedPayload = symmetric.encryptAndHash(payload)
        action = Action.COMPLETE
        return encryptedStatic + encryptedPayload
    }

    private fun readMessageThree(message: ByteArray): ByteArray {
        requireNoiseMessageSize(message, MESSAGE_THREE_MIN_SIZE, "message 3")
        remoteKeys.setStatic(symmetric.decryptAndHash(message.copyOfRange(0, ENCRYPTED_KEY_SIZE_BYTES)))
        symmetric.mixKey(noiseAgree(localEphemeral.privateKey, remoteKeys.requireStatic()))
        val payload = symmetric.decryptAndHash(message.copyOfRange(ENCRYPTED_KEY_SIZE_BYTES, message.size))
        action = Action.COMPLETE
        return payload
    }

    companion object {
        const val PROTOCOL_NAME = "Noise_XX_25519_ChaChaPoly_SHA256"
        private const val AEAD_TAG_SIZE_BYTES = 16
        private const val ENCRYPTED_KEY_SIZE_BYTES = X25519_KEY_SIZE_BYTES + AEAD_TAG_SIZE_BYTES
        private const val MESSAGE_TWO_MIN_SIZE = X25519_KEY_SIZE_BYTES + ENCRYPTED_KEY_SIZE_BYTES + AEAD_TAG_SIZE_BYTES
        private const val MESSAGE_THREE_MIN_SIZE = ENCRYPTED_KEY_SIZE_BYTES + AEAD_TAG_SIZE_BYTES

        fun initiator(
            localStatic: BleX25519KeyPair,
            prologue: ByteArray,
            localEphemeral: BleX25519KeyPair = BleX25519.generateKeyPair(),
        ): NoiseXXHandshake = NoiseXXHandshake(Role.INITIATOR, localStatic, localEphemeral, prologue)

        fun responder(
            localStatic: BleX25519KeyPair,
            prologue: ByteArray,
            localEphemeral: BleX25519KeyPair = BleX25519.generateKeyPair(),
        ): NoiseXXHandshake = NoiseXXHandshake(Role.RESPONDER, localStatic, localEphemeral, prologue)
    }
}

private class NoiseRemoteKeys {
    private var ephemeral: PublicKey? = null
    private var static: PublicKey? = null
    private var staticRaw: ByteArray? = null

    fun setEphemeral(raw: ByteArray) {
        ephemeral = decodeNoisePublicKey(raw)
    }

    fun setStatic(raw: ByteArray) {
        if (raw.size != X25519_KEY_SIZE_BYTES) {
            throw NoiseHandshakeRejected("Noise XX decrypted static key has ${raw.size} bytes")
        }
        static = decodeNoisePublicKey(raw)
        staticRaw = raw.copyOf()
    }

    fun requireEphemeral(): PublicKey =
        ephemeral ?: throw NoiseHandshakeRejected("Noise XX remote ephemeral key is missing")

    fun requireStatic(): PublicKey = static ?: throw NoiseHandshakeRejected("Noise XX remote static key is missing")

    fun staticRaw(): ByteArray? = staticRaw?.copyOf()
}

private class NoiseSymmetricState(
    protocolName: String,
    prologue: ByteArray,
) {
    private var chainingKey: ByteArray
    private var hash: ByteArray
    private var cipherKey: ByteArray? = null
    private var nonce = 0L

    init {
        val protocolBytes = protocolName.toByteArray(Charsets.US_ASCII)
        hash =
            if (protocolBytes.size <= HASH_SIZE_BYTES) {
                protocolBytes.copyOf(HASH_SIZE_BYTES)
            } else {
                noiseSha256(protocolBytes)
            }
        chainingKey = hash.copyOf()
        mixHash(prologue)
    }

    fun mixHash(data: ByteArray) {
        hash = noiseSha256(hash + data)
    }

    fun mixKey(inputKeyMaterial: ByteArray) {
        val outputs = noiseHkdf(chainingKey, inputKeyMaterial, 2)
        chainingKey = outputs[0]
        cipherKey = outputs[1]
        nonce = 0L
    }

    fun encryptAndHash(plaintext: ByteArray): ByteArray {
        val ciphertext = cipherKey?.let { noiseEncrypt(it, nonce++, hash, plaintext) } ?: plaintext.copyOf()
        mixHash(ciphertext)
        return ciphertext
    }

    fun decryptAndHash(ciphertext: ByteArray): ByteArray {
        val plaintext = cipherKey?.let { noiseDecrypt(it, nonce++, hash, ciphertext) } ?: ciphertext.copyOf()
        mixHash(ciphertext)
        return plaintext
    }

    fun handshakeHash(): ByteArray = hash.copyOf()

    fun split(): Pair<ByteArray, ByteArray> {
        val outputs = noiseHkdf(chainingKey, ByteArray(0), 2)
        return outputs[0] to outputs[1]
    }

    private companion object {
        const val HASH_SIZE_BYTES = 32
    }
}

private fun requireNoiseMessageSize(
    message: ByteArray,
    minimum: Int,
    label: String,
) {
    if (message.size < minimum) {
        throw NoiseHandshakeRejected("Noise XX $label is too short: ${message.size}, expected at least $minimum")
    }
}

private fun decodeNoisePublicKey(raw: ByteArray): PublicKey =
    try {
        BleX25519.publicKeyFromRaw(raw)
    } catch (e: GeneralSecurityException) {
        throw NoiseHandshakeRejected("Noise XX received an invalid X25519 public key", e)
    } catch (e: IllegalArgumentException) {
        throw NoiseHandshakeRejected("Noise XX received an invalid X25519 public key", e)
    }

private fun noiseEncrypt(
    key: ByteArray,
    counter: Long,
    associatedData: ByteArray,
    plaintext: ByteArray,
): ByteArray =
    try {
        noiseCipher(Cipher.ENCRYPT_MODE, key, counter).run {
            updateAAD(associatedData)
            doFinal(plaintext)
        }
    } catch (e: GeneralSecurityException) {
        throw NoiseHandshakeRejected("Noise XX handshake encryption failed", e)
    }

private fun noiseDecrypt(
    key: ByteArray,
    counter: Long,
    associatedData: ByteArray,
    ciphertext: ByteArray,
): ByteArray =
    try {
        noiseCipher(Cipher.DECRYPT_MODE, key, counter).run {
            updateAAD(associatedData)
            doFinal(ciphertext)
        }
    } catch (e: GeneralSecurityException) {
        throw NoiseHandshakeRejected("Noise XX handshake authentication failed", e)
    }

private fun noiseCipher(
    mode: Int,
    key: ByteArray,
    counter: Long,
): Cipher =
    Cipher.getInstance("ChaCha20-Poly1305").apply {
        init(mode, SecretKeySpec(key, "ChaCha20"), IvParameterSpec(noiseNonce(counter)))
    }

private fun noiseNonce(counter: Long): ByteArray {
    if (counter < 0) throw NoiseHandshakeRejected("Noise XX nonce exhausted")
    return ByteArray(NOISE_NONCE_SIZE_BYTES).also { nonceBytes ->
        for (index in 0 until Long.SIZE_BYTES) {
            nonceBytes[NOISE_NONCE_PREFIX_SIZE_BYTES + index] = (counter ushr (Byte.SIZE_BITS * index)).toByte()
        }
    }
}

private fun noiseHkdf(
    chainingKey: ByteArray,
    inputKeyMaterial: ByteArray,
    outputCount: Int,
): List<ByteArray> {
    val temporaryKey = noiseHmac(chainingKey, inputKeyMaterial)
    val outputs = mutableListOf<ByteArray>()
    var previous = ByteArray(0)
    for (index in 1..outputCount) {
        previous = noiseHmac(temporaryKey, previous + byteArrayOf(index.toByte()))
        outputs += previous
    }
    return outputs
}

private fun noiseHmac(
    key: ByteArray,
    data: ByteArray,
): ByteArray =
    Mac
        .getInstance("HmacSHA256")
        .apply { init(SecretKeySpec(key, "HmacSHA256")) }
        .doFinal(data)

private fun noiseSha256(data: ByteArray): ByteArray = MessageDigest.getInstance("SHA-256").digest(data)

private fun noiseAgree(
    privateKey: PrivateKey,
    publicKey: PublicKey,
): ByteArray =
    try {
        KeyAgreement
            .getInstance("X25519")
            .apply {
                init(privateKey)
                doPhase(publicKey, true)
            }.generateSecret()
            .also { secret ->
                if (secret.all { it == 0.toByte() }) {
                    throw NoiseHandshakeRejected("Noise XX rejected a low-order X25519 public key")
                }
            }
    } catch (e: NoiseHandshakeRejected) {
        throw e
    } catch (e: GeneralSecurityException) {
        throw NoiseHandshakeRejected("Noise XX X25519 agreement failed", e)
    }

private const val NOISE_NONCE_SIZE_BYTES = 12
private const val NOISE_NONCE_PREFIX_SIZE_BYTES = 4
