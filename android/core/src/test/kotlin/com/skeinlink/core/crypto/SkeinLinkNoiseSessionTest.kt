package com.skeinlink.core.crypto

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test
import java.util.HexFormat

class SkeinLinkNoiseSessionTest {
    @Test
    @Suppress("LongMethod")
    fun `deterministic Skein Link v2 vector matches macOS byte for byte`() {
        fun key(start: Int): BleX25519KeyPair = BleX25519.keyPairFromRawPrivate(ByteArray(32) { (start + it).toByte() })

        val initiatorStatic = key(0x00)
        val responderStatic = key(0x40)
        val initiator =
            SkeinLinkNoiseInitiator(
                initiatorStatic,
                SessionDomain.BLE_V2,
                responderStatic.publicKeyRaw,
                key(0x20),
            )
        val responder =
            SkeinLinkNoiseResponder(
                responderStatic,
                SessionDomain.BLE_V2,
                initiatorStatic.publicKeyRaw,
                key(0x60),
            )
        val one = initiator.messageOne()
        val two = responder.receiveMessageOne(one)
        val three = initiator.receiveMessageTwo(two)
        val finished = responder.receiveMessageThree(three)
        val initiatorSession = initiator.receiveFinished(finished.message)
        val i2r = initiatorSession.sendCipher.encrypt("golden-i2r".toByteArray())
        val r2i = finished.session.sendCipher.encrypt("golden-r2i".toByteArray())
        assertArrayEquals(
            hex("534b413201358072d6365880d1aeea329adf9121383851ed21a28e3b75e965d0d2cd166254"),
            one,
        )
        assertArrayEquals(
            hex(
                "534b413202675dd574ed7789310b3d2e7681f3790b466c773b1521fecf36577958371ea52f" +
                    "7e1866de56d6c9b805d589b5e65bd14858f21fba6e576ce64993fbf55eb0045703b766a" +
                    "f1664dde30e648ab4ebf5688212807f8d3eb25eda125a2d17a81729a0",
            ),
            two,
        )
        assertArrayEquals(
            hex(
                "534b4132031dc00df062a51249321a8f8349c312567dc00ed837b5fc3fa4c72162d39a4973" +
                    "cf997040237ad47781060f8aafe19e3f6b4026cbeec9ed988f2fccef071e3f6a",
            ),
            three,
        )
        assertArrayEquals(
            hex(
                "534b41320400000000000000000000000068fab73bcb3b675dd90a85b1fe743bbcccf92635" +
                    "705cf7346a5300ee337f1647ba98acc178627a2cb859accf8669dfa218435d19f32baba299" +
                    "f45c1714843e30d1dc9a785262b07b6d",
            ),
            finished.message,
        )
        assertArrayEquals(
            hex("f245bd5c184b7b70fab610f6c77c6b0088613a03751fd56e64dfc94834ddced4"),
            initiatorSession.handshakeHash,
        )
        assertArrayEquals(hex("000000000000000000000000f9df90467f511b344c7de60ca2ebea5a2e064e32dcd34b0a4af9"), i2r)
        assertArrayEquals(
            hex("000000000000000000000001a583f4a67fd6a311cd0f75079652a0ea934e380c701f42353e08"),
            r2i,
        )
    }

    @Test
    fun `v2 envelope finished and record AAD establish a usable session`() {
        val initiatorStatic = BleX25519.generateKeyPair()
        val responderStatic = BleX25519.generateKeyPair()
        val initiator =
            SkeinLinkNoiseInitiator(
                localStatic = initiatorStatic,
                domain = SessionDomain.BLE_V2,
                expectedRemoteStaticPublicKey = responderStatic.publicKeyRaw,
            )
        val responder =
            SkeinLinkNoiseResponder(
                localStatic = responderStatic,
                domain = SessionDomain.BLE_V2,
                expectedRemoteStaticPublicKey = initiatorStatic.publicKeyRaw,
            )

        val messageOne = initiator.messageOne()
        val messageTwo = responder.receiveMessageOne(messageOne)
        val messageThree = initiator.receiveMessageTwo(messageTwo)
        val responderFinished = responder.receiveMessageThree(messageThree)
        val initiatorSession = initiator.receiveFinished(responderFinished.message)

        assertEquals(37, messageOne.size)
        assertEquals(101, messageTwo.size)
        assertEquals(69, messageThree.size)
        assertEquals(90, responderFinished.message.size)
        assertArrayEquals(responderStatic.publicKeyRaw, initiatorSession.remoteStaticPublicKey)
        assertArrayEquals(initiatorStatic.publicKeyRaw, responderFinished.session.remoteStaticPublicKey)
        assertArrayEquals(initiatorSession.handshakeHash, responderFinished.session.handshakeHash)

        val firstInitiatorRecord = initiatorSession.sendCipher.encrypt("hello".toByteArray())
        assertArrayEquals(
            "hello".toByteArray(),
            responderFinished.session.receiveCipher.decrypt(firstInitiatorRecord),
        )
        val firstResponderApplicationRecord = responderFinished.session.sendCipher.encrypt("world".toByteArray())
        assertArrayEquals(
            "world".toByteArray(),
            initiatorSession.receiveCipher.decrypt(firstResponderApplicationRecord),
        )
    }

    @Test
    fun `v1 raw handshake unknown domain wrong pin and tampered finished fail closed`() {
        val initiatorStatic = BleX25519.generateKeyPair()
        val responderStatic = BleX25519.generateKeyPair()
        assertThrows(NoiseHandshakeRejected::class.java) {
            SkeinLinkNoiseInitiator(initiatorStatic, SessionDomain.BLE, responderStatic.publicKeyRaw)
        }

        val rawRejectingResponder = SkeinLinkNoiseResponder(responderStatic, SessionDomain.BLE_V2, null)
        assertThrows(NoiseHandshakeRejected::class.java) {
            rawRejectingResponder.receiveMessageOne(ByteArray(64))
        }

        val wrongType = "SKA2".toByteArray(Charsets.US_ASCII) + byteArrayOf(2) + ByteArray(32)
        assertThrows(NoiseHandshakeRejected::class.java) {
            SkeinLinkNoiseResponder(responderStatic, SessionDomain.BLE_V2, null).receiveMessageOne(wrongType)
        }
        val lowOrderKey = "SKA2".toByteArray(Charsets.US_ASCII) + byteArrayOf(1) + ByteArray(32)
        assertThrows(NoiseHandshakeRejected::class.java) {
            SkeinLinkNoiseResponder(responderStatic, SessionDomain.BLE_V2, null).receiveMessageOne(lowOrderKey)
        }

        val initiator = SkeinLinkNoiseInitiator(initiatorStatic, SessionDomain.BLE_V2, ByteArray(32) { 1 })
        val responder = SkeinLinkNoiseResponder(responderStatic, SessionDomain.BLE_V2, initiatorStatic.publicKeyRaw)
        assertThrows(NoiseHandshakeRejected::class.java) {
            initiator.receiveMessageTwo(responder.receiveMessageOne(initiator.messageOne()))
        }

        val finishedInitiator =
            SkeinLinkNoiseInitiator(initiatorStatic, SessionDomain.BLE_V2, responderStatic.publicKeyRaw)
        val finishedResponder =
            SkeinLinkNoiseResponder(responderStatic, SessionDomain.BLE_V2, initiatorStatic.publicKeyRaw)
        val messageTwo = finishedResponder.receiveMessageOne(finishedInitiator.messageOne())
        val messageThree = finishedInitiator.receiveMessageTwo(messageTwo)
        val finished = finishedResponder.receiveMessageThree(messageThree).message
        finished[finished.lastIndex] = (finished.last() + 1).toByte()
        assertThrows(BleCiphertextRejected::class.java) { finishedInitiator.receiveFinished(finished) }
    }

    @Test
    fun `different transport domains cannot complete the handshake`() {
        val initiator =
            SkeinLinkNoiseInitiator(
                BleX25519.generateKeyPair(),
                SessionDomain.USB_V2,
                expectedRemoteStaticPublicKey = null,
            )
        val responder =
            SkeinLinkNoiseResponder(
                BleX25519.generateKeyPair(),
                SessionDomain.BLE_V2,
                expectedRemoteStaticPublicKey = null,
            )

        assertThrows(NoiseHandshakeRejected::class.java) {
            initiator.receiveMessageTwo(responder.receiveMessageOne(initiator.messageOne()))
        }
    }

    private fun hex(value: String): ByteArray = HexFormat.of().parseHex(value)
}
