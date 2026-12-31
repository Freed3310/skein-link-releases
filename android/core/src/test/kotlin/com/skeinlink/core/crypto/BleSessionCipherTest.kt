package com.skeinlink.core.crypto

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertThrows
import org.junit.Test
import java.util.concurrent.atomic.AtomicLong
import kotlin.random.Random

class BleSessionCipherTest {
    private fun randomKey(): ByteArray = Random.Default.nextBytes(32)

    @Test
    fun `round-trips plaintext through the same key`() {
        val key = randomKey()
        val sender = BleSessionCipher(key)
        val receiver = BleSessionCipher(key)

        val plaintext = "hello over BLE".toByteArray()
        val ciphertext = sender.encrypt(plaintext)
        val decrypted = receiver.decrypt(ciphertext)

        assertArrayEquals(plaintext, decrypted)
    }

    @Test
    fun `each message gets a distinct nonce even for identical plaintext`() {
        val cipher = BleSessionCipher(randomKey())
        val plaintext = "same text".toByteArray()

        val first = cipher.encrypt(plaintext)
        val second = cipher.encrypt(plaintext)

        assertNotEquals(
            "ciphertexts for identical plaintext must differ (nonce advances)",
            first.toList(),
            second.toList(),
        )
    }

    @Test
    fun `a tampered ciphertext fails authentication instead of decrypting to garbage`() {
        val key = randomKey()
        val sender = BleSessionCipher(key)
        val receiver = BleSessionCipher(key)

        val ciphertext = sender.encrypt("do not tamper with me".toByteArray()).copyOf()
        ciphertext[ciphertext.size - 1] = (ciphertext[ciphertext.size - 1] + 1).toByte()

        assertThrows(BleCiphertextRejected::class.java) { receiver.decrypt(ciphertext) }
    }

    @Test
    fun `decrypting with the wrong key fails authentication`() {
        val sender = BleSessionCipher(randomKey())
        val wrongReceiver = BleSessionCipher(randomKey())

        val ciphertext = sender.encrypt("secret".toByteArray())

        assertThrows(BleCiphertextRejected::class.java) { wrongReceiver.decrypt(ciphertext) }
    }

    @Test
    fun `an accepted nonce cannot be replayed`() {
        val key = randomKey()
        val sender = BleSessionCipher(key)
        val receiver = BleSessionCipher(key)
        val ciphertext = sender.encrypt("one time".toByteArray())

        assertArrayEquals("one time".toByteArray(), receiver.decrypt(ciphertext))
        assertThrows(BleCiphertextRejected::class.java) { receiver.decrypt(ciphertext) }
    }

    @Test
    fun `a later authenticated counter survives a dropped earlier message`() {
        val key = randomKey()
        val sender = BleSessionCipher(key)
        val receiver = BleSessionCipher(key)
        sender.encrypt("dropped".toByteArray())
        val second = sender.encrypt("delivered".toByteArray())

        assertArrayEquals("delivered".toByteArray(), receiver.decrypt(second))
    }

    @Test
    fun `many sequential messages all round-trip correctly`() {
        val key = randomKey()
        val sender = BleSessionCipher(key)
        val receiver = BleSessionCipher(key)

        repeat(500) { i ->
            val plaintext = "message-$i".toByteArray()
            assertArrayEquals(plaintext, receiver.decrypt(sender.encrypt(plaintext)))
        }
    }

    @Test
    fun `encryption counter cannot wrap and reuse nonce zero`() {
        val cipher = BleSessionCipher(randomKey())
        val counter =
            BleSessionCipher::class.java
                .getDeclaredField("nonceCounter")
                .apply { isAccessible = true }
                .get(cipher) as AtomicLong
        counter.set(-1L)

        assertThrows(BleCipherCounterExhausted::class.java) { cipher.encrypt(ByteArray(0)) }
        assertThrows(BleCipherCounterExhausted::class.java) { cipher.encrypt(ByteArray(0)) }
    }
}
