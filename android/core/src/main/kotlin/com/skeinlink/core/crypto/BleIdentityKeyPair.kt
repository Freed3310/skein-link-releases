package com.skeinlink.core.crypto

import java.security.KeyFactory
import java.security.KeyPairGenerator
import java.security.NoSuchAlgorithmException
import java.security.PrivateKey
import java.security.PublicKey
import java.security.interfaces.XECPublicKey
import java.security.spec.PKCS8EncodedKeySpec
import java.security.spec.X509EncodedKeySpec
import javax.crypto.KeyAgreement

const val X25519_KEY_SIZE_BYTES = 32

class BleCryptoUnavailable(
    cause: Throwable,
) : Exception("X25519/ChaCha20-Poly1305 not available on this device's crypto provider", cause)

data class BleX25519KeyPair(
    val publicKeyRaw: ByteArray,
    val privateKey: PrivateKey,
) {
    override fun equals(other: Any?): Boolean =
        other is BleX25519KeyPair && publicKeyRaw.contentEquals(other.publicKeyRaw)

    override fun hashCode(): Int = publicKeyRaw.contentHashCode()
}

object BleX25519 {
    private const val ALGORITHM = "X25519"

    fun generateKeyPair(): BleX25519KeyPair =
        try {
            val jcaPair = KeyPairGenerator.getInstance(ALGORITHM).generateKeyPair()
            val raw = rawPublicKey(jcaPair.public)
            BleX25519KeyPair(raw, jcaPair.private)
        } catch (e: NoSuchAlgorithmException) {
            throw BleCryptoUnavailable(e)
        }

    fun rawPublicKey(publicKey: PublicKey): ByteArray {
        val xecPublicKey = publicKey as? XECPublicKey ?: return decodeRawFromX509(publicKey.encoded)
        return uToLittleEndianBytes(xecPublicKey.u)
    }

    fun publicKeyFromRaw(rawBytes: ByteArray): PublicKey {
        require(rawBytes.size == X25519_KEY_SIZE_BYTES) {
            "X25519 public key must be exactly $X25519_KEY_SIZE_BYTES bytes, was ${rawBytes.size}"
        }
        return try {
            val factory = KeyFactory.getInstance(ALGORITHM)
            factory.generatePublic(X509EncodedKeySpec(wrapRawPublicKeyAsX509(rawBytes)))
        } catch (e: NoSuchAlgorithmException) {
            throw BleCryptoUnavailable(e)
        }
    }

    fun privateKeyFromRawPkcs8(pkcs8Bytes: ByteArray): PrivateKey =
        try {
            KeyFactory.getInstance(ALGORITHM).generatePrivate(PKCS8EncodedKeySpec(pkcs8Bytes))
        } catch (e: NoSuchAlgorithmException) {
            throw BleCryptoUnavailable(e)
        }

    internal fun keyPairFromRawPrivate(privateKeyRaw: ByteArray): BleX25519KeyPair {
        require(privateKeyRaw.size == X25519_KEY_SIZE_BYTES) {
            "X25519 private key must be exactly $X25519_KEY_SIZE_BYTES bytes, was ${privateKeyRaw.size}"
        }
        val privateKey = privateKeyFromRawPkcs8(PKCS8_HEADER + privateKeyRaw)
        val publicKeyRaw =
            try {
                KeyAgreement
                    .getInstance(ALGORITHM)
                    .apply {
                        init(privateKey)
                        doPhase(publicKeyFromRaw(X25519_BASE_POINT), true)
                    }.generateSecret()
            } catch (e: NoSuchAlgorithmException) {
                throw BleCryptoUnavailable(e)
            }
        return BleX25519KeyPair(publicKeyRaw, privateKey)
    }

    private val X509_HEADER =
        byteArrayOf(
            0x30,
            0x2a,
            0x30,
            0x05,
            0x06,
            0x03,
            0x2b,
            0x65,
            0x6e,
            0x03,
            0x21,
            0x00,
        )

    private val PKCS8_HEADER =
        byteArrayOf(
            0x30,
            0x2e,
            0x02,
            0x01,
            0x00,
            0x30,
            0x05,
            0x06,
            0x03,
            0x2b,
            0x65,
            0x6e,
            0x04,
            0x22,
            0x04,
            0x20,
        )

    private val X25519_BASE_POINT = ByteArray(X25519_KEY_SIZE_BYTES).apply { this[0] = 9 }

    private fun wrapRawPublicKeyAsX509(raw: ByteArray): ByteArray = X509_HEADER + raw

    private fun decodeRawFromX509(der: ByteArray): ByteArray {
        require(der.size == X509_HEADER.size + X25519_KEY_SIZE_BYTES) {
            "Unexpected X25519 SubjectPublicKeyInfo length: ${der.size}"
        }
        return der.copyOfRange(X509_HEADER.size, der.size)
    }

    private fun uToLittleEndianBytes(u: java.math.BigInteger): ByteArray {
        val unsigned =
            u.toByteArray().let {
                if (it.size > X25519_KEY_SIZE_BYTES &&
                    it[0] == 0.toByte()
                ) {
                    it.copyOfRange(1, it.size)
                } else {
                    it
                }
            }
        val padded = ByteArray(X25519_KEY_SIZE_BYTES)
        unsigned.copyInto(padded, destinationOffset = X25519_KEY_SIZE_BYTES - unsigned.size)
        return padded.reversedArray()
    }
}
