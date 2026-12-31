package com.skeinlink.core.crypto

import java.security.GeneralSecurityException
import java.util.concurrent.atomic.AtomicLong
import javax.crypto.Cipher
import javax.crypto.spec.IvParameterSpec
import javax.crypto.spec.SecretKeySpec

class BleCiphertextRejected(
    cause: Throwable,
) : Exception("BLE frame failed authentication — dropped, not applied", cause)

class BleCipherCounterExhausted : IllegalStateException("BLE message nonce counter exhausted")

class BleSessionCipher(
    key: ByteArray,
    associatedData: ByteArray = ByteArray(0),
) {
    init {
        require(key.size == 32) { "ChaCha20-Poly1305 key must be 32 bytes, was ${key.size}" }
    }

    private val secretKey = SecretKeySpec(key, "ChaCha20")
    private val associatedData = associatedData.copyOf()
    private val nonceCounter = AtomicLong(0)
    private val decryptLock = Any()
    private var lastReceivedNonce: ByteArray? = null

    fun encrypt(plaintext: ByteArray): ByteArray {
        val nonce = nonceFor(nextEncryptionCounter())
        val cipher = Cipher.getInstance("ChaCha20-Poly1305")
        cipher.init(Cipher.ENCRYPT_MODE, secretKey, IvParameterSpec(nonce))
        cipher.updateAAD(associatedData)
        return nonce + cipher.doFinal(plaintext)
    }

    private fun nextEncryptionCounter(): Long {
        while (true) {
            val current = nonceCounter.get()
            if (current == -1L) throw BleCipherCounterExhausted()
            if (nonceCounter.compareAndSet(current, current + 1)) return current
        }
    }

    fun decrypt(frame: ByteArray): ByteArray {
        val nonce = validatedNonce(frame)
        val ciphertext = frame.copyOfRange(NONCE_SIZE_BYTES, frame.size)
        return synchronized(decryptLock) {
            requireFreshNonce(nonce)
            try {
                val cipher = Cipher.getInstance("ChaCha20-Poly1305")
                cipher.init(Cipher.DECRYPT_MODE, secretKey, IvParameterSpec(nonce))
                cipher.updateAAD(associatedData)
                cipher.doFinal(ciphertext).also { lastReceivedNonce = nonce }
            } catch (e: GeneralSecurityException) {
                throw BleCiphertextRejected(e)
            }
        }
    }

    private fun validatedNonce(frame: ByteArray): ByteArray {
        if (frame.size < NONCE_SIZE_BYTES + AUTH_TAG_SIZE_BYTES) {
            throw rejected("Frame too short to contain a nonce and authentication tag")
        }
        val nonce = frame.copyOfRange(0, NONCE_SIZE_BYTES)
        if (nonce.take(NONCE_PREFIX_SIZE_BYTES).any { it != 0.toByte() }) {
            throw rejected("BLE nonce has an invalid prefix")
        }
        return nonce
    }

    private fun requireFreshNonce(nonce: ByteArray) {
        val previous = lastReceivedNonce
        if (previous != null && compareUnsigned(nonce, previous) <= 0) {
            throw rejected("BLE nonce was replayed or moved backwards")
        }
    }

    private fun compareUnsigned(
        left: ByteArray,
        right: ByteArray,
    ): Int {
        for (index in left.indices) {
            val difference = (left[index].toInt() and 0xFF) - (right[index].toInt() and 0xFF)
            if (difference != 0) return difference
        }
        return 0
    }

    private fun rejected(message: String): BleCiphertextRejected =
        BleCiphertextRejected(IllegalArgumentException(message))

    private fun nonceFor(counter: Long): ByteArray {
        val nonce = ByteArray(NONCE_SIZE_BYTES)
        for (i in 0 until 8) {
            nonce[NONCE_SIZE_BYTES - 1 - i] = (counter shr (8 * i)).toByte()
        }
        return nonce
    }

    companion object {
        private const val NONCE_SIZE_BYTES = 12
        private const val NONCE_PREFIX_SIZE_BYTES = 4
        private const val AUTH_TAG_SIZE_BYTES = 16
    }
}
