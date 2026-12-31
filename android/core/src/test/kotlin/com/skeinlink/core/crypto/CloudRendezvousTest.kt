package com.skeinlink.core.crypto

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Test
import java.security.MessageDigest
import java.util.HexFormat

class CloudRendezvousTest {
    @Test
    fun `paired peers derive the same opaque channel id`() {
        val android = BleX25519.generateKeyPair()
        val mac = BleX25519.generateKeyPair()

        assertArrayEquals(
            CloudRendezvous.channelId("mac-1", android, mac.publicKeyRaw),
            CloudRendezvous.channelId("mac-1", mac, android.publicKeyRaw),
        )
    }

    @Test
    fun `paired peers derive the same relay proof`() {
        val android = BleX25519.generateKeyPair()
        val mac = BleX25519.generateKeyPair()

        assertArrayEquals(
            CloudRendezvous.credential("mac-1", android, mac.publicKeyRaw).proof,
            CloudRendezvous.credential("mac-1", mac, android.publicKeyRaw).proof,
        )
    }

    @Test
    fun `channel id commits to proof without exposing it`() {
        val android = BleX25519.generateKeyPair()
        val mac = BleX25519.generateKeyPair()
        val credential = CloudRendezvous.credential("mac-1", android, mac.publicKeyRaw)

        assertArrayEquals(
            MessageDigest.getInstance("SHA-256").digest(credential.proof),
            credential.channelId,
        )
        assertFalse(credential.proof.contentEquals(credential.channelId))
    }

    @Test
    fun `different pair ids cannot share a relay channel`() {
        val android = BleX25519.generateKeyPair()
        val mac = BleX25519.generateKeyPair()

        assertFalse(
            CloudRendezvous.channelId("mac-1", android, mac.publicKeyRaw).contentEquals(
                CloudRendezvous.channelId("mac-2", android, mac.publicKeyRaw),
            ),
        )
    }

    @Test
    fun `service channels are symmetric and isolated`() {
        val android = BleX25519.generateKeyPair()
        val mac = BleX25519.generateKeyPair()

        val androidFiles = CloudRendezvous.channelId("mac-1", android, mac.publicKeyRaw, service = "files")
        val macFiles = CloudRendezvous.channelId("mac-1", mac, android.publicKeyRaw, service = "files")
        val mirror = CloudRendezvous.channelId("mac-1", android, mac.publicKeyRaw, service = "mirror")
        val control = CloudRendezvous.channelId("mac-1", android, mac.publicKeyRaw)

        assertArrayEquals(androidFiles, macFiles)
        assertFalse(androidFiles.contentEquals(mirror))
        assertFalse(androidFiles.contentEquals(control))
    }

    @Test
    fun `pair id boundaries cannot collide through concatenation`() {
        val android = BleX25519.generateKeyPair()
        val mac = BleX25519.generateKeyPair()

        val first = CloudRendezvous.credential("ab", android, mac.publicKeyRaw, service = "files")
        val second = CloudRendezvous.credential("a", android, mac.publicKeyRaw, service = "files")

        assertFalse(first.proof.contentEquals(second.proof))
        assertFalse(first.channelId.contentEquals(second.channelId))
    }

    @Test
    fun `relay credential rotates with the relay epoch`() {
        val android = BleX25519.generateKeyPair()
        val mac = BleX25519.generateKeyPair()

        val first = CloudRendezvous.credential("mac-1", android, mac.publicKeyRaw, epoch = 41)
        val second = CloudRendezvous.credential("mac-1", android, mac.publicKeyRaw, epoch = 42)

        assertFalse(first.proof.contentEquals(second.proof))
        assertFalse(first.channelId.contentEquals(second.channelId))
    }

    @Test
    fun `data request ids isolate consecutive tunnels without splitting pair quotas`() {
        val android = BleX25519.generateKeyPair()
        val mac = BleX25519.generateKeyPair()
        val first =
            CloudRendezvous.credential(
                "mac-1",
                android,
                mac.publicKeyRaw,
                service = "files",
                epoch = 42,
                requestId = "request-1",
            )
        val matching =
            CloudRendezvous.credential(
                "mac-1",
                mac,
                android.publicKeyRaw,
                service = "files",
                epoch = 42,
                requestId = "request-1",
            )
        val next =
            CloudRendezvous.credential(
                "mac-1",
                android,
                mac.publicKeyRaw,
                service = "files",
                epoch = 42,
                requestId = "request-2",
            )

        assertArrayEquals(first.proof, matching.proof)
        assertArrayEquals(first.channelId, matching.channelId)
        assertFalse(first.channelId.contentEquals(next.channelId))
        assertArrayEquals(first.proof.copyOfRange(8, 21), next.proof.copyOfRange(8, 21))
    }

    @Test
    fun `relay proof carries epoch scoped pair id and service class`() {
        val android = BleX25519.generateKeyPair()
        val mac = BleX25519.generateKeyPair()
        val credential =
            CloudRendezvous.credential("mac-1", android, mac.publicKeyRaw, service = "mirror", epoch = 42)

        assertArrayEquals(HEX.parseHex("000000000000002a"), credential.proof.copyOfRange(0, 8))
        assertEquals(CloudRelayService.MIRROR.wireId, credential.proof[20].toInt())
    }

    @Test
    fun `camera uses its own relay service class`() {
        val android = BleX25519.generateKeyPair()
        val mac = BleX25519.generateKeyPair()
        val credential =
            CloudRendezvous.credential("mac-1", android, mac.publicKeyRaw, service = "camera", epoch = 42)

        assertEquals(CloudRelayService.CAMERA.wireId, credential.proof[20].toInt())
        assertEquals(4, CloudRelayService.CAMERA.wireId)
    }

    @Test
    fun `relay credential matches cross platform vector`() {
        val localPrivateRaw = HEX.parseHex("000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f")
        val local =
            BleX25519KeyPair(
                publicKeyRaw = HEX.parseHex("8f40c5adb68f25624ae5b214ea767a6ec94d829d3d7b5e1ad1ba6f3e2138285f"),
                privateKey = BleX25519.privateKeyFromRawPkcs8(X25519_PKCS8_PREFIX + localPrivateRaw),
            )
        val remotePublic = HEX.parseHex("358072d6365880d1aeea329adf9121383851ed21a28e3b75e965d0d2cd166254")

        val credential = CloudRendezvous.credential("mac-1", local, remotePublic, service = "files", epoch = 42)

        assertArrayEquals(
            HEX.parseHex("000000000000002a705aa7693108d5147680bbe50131888228aedc1fee75ceba"),
            credential.proof,
        )
        assertArrayEquals(
            HEX.parseHex("a704c8bdbdb25421343cf0f33c074d0068979c9d3e5861757c897b35a497c566"),
            credential.channelId,
        )

        val requestCredential =
            CloudRendezvous.credential(
                "mac-1",
                local,
                remotePublic,
                service = "files",
                epoch = 42,
                requestId = "request-1",
            )
        assertArrayEquals(
            HEX.parseHex("000000000000002a705aa7693108d5147680bbe501bb63359a4c33b78a42fe6c"),
            requestCredential.proof,
        )
        assertArrayEquals(
            HEX.parseHex("e58cb6f1ed203d09144c178d3260bf7552992756d584b9f5a61da36e316c86c2"),
            requestCredential.channelId,
        )
    }

    private companion object {
        val HEX: HexFormat = HexFormat.of()
        val X25519_PKCS8_PREFIX: ByteArray = HEX.parseHex("302e020100300506032b656e04220420")
    }
}
