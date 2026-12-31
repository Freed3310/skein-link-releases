package com.skeinlink.core.crypto

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.HexFormat
import javax.crypto.Cipher
import javax.crypto.spec.IvParameterSpec
import javax.crypto.spec.SecretKeySpec

class NoiseXXHandshakeTest {
    @Test
    @Suppress("LongMethod")
    fun `revision 34 cacophony vector matches byte for byte`() {
        val initiator =
            NoiseXXHandshake.initiator(
                localStatic = keyPair("e61ef9919cde45dd5f82166404bd08e38bceb5dfdfded0a34c8df7ed542214d1"),
                localEphemeral = keyPair("893e28b9dc6ca8d611ab664754b8ceb7bac5117349a4439a6b0569da977c464a"),
                prologue = hex("4a6f686e2047616c74"),
            )
        val responder =
            NoiseXXHandshake.responder(
                localStatic = keyPair("4a3acbfdb163dec651dfa3194dece676d437029c62a408b4c5ea9114246e4893"),
                localEphemeral = keyPair("bbdb4cdbd309f1a1f2e1456967fe288cadd6f712d65dc7b7793d5e63da6b375b"),
                prologue = hex("4a6f686e2047616c74"),
            )

        val messageOne = initiator.writeMessage(hex("4c756477696720766f6e204d69736573"))
        assertArrayEquals(
            hex("ca35def5ae56cec33dc2036731ab14896bc4c75dbb07a61f879f8e3afa4c79444c756477696720766f6e204d69736573"),
            messageOne,
        )
        assertArrayEquals(hex("4c756477696720766f6e204d69736573"), responder.readMessage(messageOne))

        val messageTwo = responder.writeMessage(hex("4d757272617920526f746862617264"))
        assertArrayEquals(
            hex(
                "95ebc60d2b1fa672c1f46a8aa265ef51bfe38e7ccb39ec5be34069f144808843" +
                    "81cbad1f276e038c48378ffce2b65285e08d6b68aaa3629a5a8639392490e5b9" +
                    "bd5269c2f1e4f488ed8831161f19b7815528f8982ffe09be9b5c412f8a0db50f" +
                    "8814c7194e83f23dbd8d162c9326ad",
            ),
            messageTwo,
        )
        assertArrayEquals(hex("4d757272617920526f746862617264"), initiator.readMessage(messageTwo))

        val messageThree = initiator.writeMessage(hex("462e20412e20486179656b"))
        assertArrayEquals(
            hex(
                "c7195ffacac1307ff99046f219750fc47693e23c3cb08b89c2af808b444850a80" +
                    "ae475b9df0f169ae80a89be0865b57f58c9fea0d4ec82a286427402f113e4b6ae" +
                    "769a1d95941d49b25030",
            ),
            messageThree,
        )
        assertArrayEquals(hex("462e20412e20486179656b"), responder.readMessage(messageThree))

        assertTrue(initiator.isComplete)
        assertTrue(responder.isComplete)
        assertArrayEquals(
            hex("c8e5f64e846193be2a834104c2a009868d6c9f3bd3c186299888b488b2f1f58e"),
            initiator.handshakeHash(),
        )
        assertArrayEquals(initiator.handshakeHash(), responder.handshakeHash())

        val initiatorKeys = initiator.splitKeys()
        val responderKeys = responder.splitKeys()
        assertArrayEquals(initiatorKeys.sendKey, responderKeys.receiveKey)
        assertArrayEquals(initiatorKeys.receiveKey, responderKeys.sendKey)
        assertArrayEquals(
            hex("96763ed773f8e47bb3712f0e29b3060ffc956ffc146cee53d5e1df"),
            noiseTransportEncrypt(responderKeys.sendKey, 0, hex("4361726c204d656e676572")),
        )
        assertArrayEquals(
            hex("3e40f15f6f3a46ae446b253bf8b1d9ffb6ed9b174d272328ff91a7e2e5c79c07f5"),
            noiseTransportEncrypt(initiatorKeys.sendKey, 0, hex("4a65616e2d426170746973746520536179")),
        )
    }

    @Test
    fun `tampered second message and wrong turn fail closed`() {
        val initiator = NoiseXXHandshake.initiator(BleX25519.generateKeyPair(), byteArrayOf(1))
        val responder = NoiseXXHandshake.responder(BleX25519.generateKeyPair(), byteArrayOf(1))
        val messageOne = initiator.writeMessage()
        responder.readMessage(messageOne)
        val messageTwo = responder.writeMessage().also { it[it.lastIndex] = (it.last() + 1).toByte() }

        assertThrows(NoiseHandshakeRejected::class.java) { initiator.readMessage(messageTwo) }
        assertThrows(NoiseHandshakeRejected::class.java) { responder.writeMessage() }
    }

    @Test
    fun `different prologue is cryptographically rejected`() {
        val initiator = NoiseXXHandshake.initiator(BleX25519.generateKeyPair(), byteArrayOf(1))
        val responder = NoiseXXHandshake.responder(BleX25519.generateKeyPair(), byteArrayOf(2))
        responder.readMessage(initiator.writeMessage())

        assertThrows(NoiseHandshakeRejected::class.java) { initiator.readMessage(responder.writeMessage()) }
    }

    private fun keyPair(privateKeyHex: String): BleX25519KeyPair = BleX25519.keyPairFromRawPrivate(hex(privateKeyHex))

    private fun hex(value: String): ByteArray = HEX.parseHex(value)

    private fun noiseTransportEncrypt(
        key: ByteArray,
        counter: Long,
        plaintext: ByteArray,
    ): ByteArray {
        val nonce = ByteArray(12)
        for (index in 0 until Long.SIZE_BYTES) {
            nonce[4 + index] = (counter ushr (Byte.SIZE_BITS * index)).toByte()
        }
        return Cipher
            .getInstance("ChaCha20-Poly1305")
            .apply { init(Cipher.ENCRYPT_MODE, SecretKeySpec(key, "ChaCha20"), IvParameterSpec(nonce)) }
            .doFinal(plaintext)
    }

    private companion object {
        val HEX: HexFormat = HexFormat.of()
    }
}
