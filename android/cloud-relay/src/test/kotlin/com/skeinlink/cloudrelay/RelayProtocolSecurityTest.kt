package com.skeinlink.cloudrelay

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.DataInputStream
import kotlin.random.Random

class RelayProtocolSecurityTest {
    @Test
    fun `fixed registration parser leaves opaque payload unread`() {
        val proof = relayProof(epoch = 42)
        val channel = RelayProtocol.channelIdForProof(proof)
        val payload = byteArrayOf(9, 8, 7, 6)
        val input =
            DataInputStream(
                ByteArrayInputStream(
                    RelayProtocol.MAGIC +
                        byteArrayOf(RelayProtocol.ROLE_ANDROID.toByte()) +
                        channel +
                        proof +
                        payload,
                ),
            )

        val registration = RelayProtocol.readRegistration(input, expectedEpoch = 42)

        assertEquals(RelayProtocol.ROLE_ANDROID, registration.role)
        assertArrayEquals(channel, registration.channelId)
        assertArrayEquals(payload, input.readNBytes(payload.size))
    }

    @Test
    fun `malformed registration corpus is always rejected`() {
        val random = Random(0x534B4C4E)

        repeat(4_096) {
            val bytes = ByteArray(random.nextInt(from = 0, until = 128)).also(random::nextBytes)
            if (bytes.isNotEmpty()) bytes[0] = (RelayProtocol.MAGIC[0].toInt() xor 0x01).toByte()

            assertThrows(Exception::class.java) {
                RelayProtocol.readRegistration(DataInputStream(ByteArrayInputStream(bytes)), expectedEpoch = 42)
            }
        }
    }

    @Test
    fun `unknown roles and truncated credentials are rejected`() {
        val proof = relayProof(epoch = 42)
        val channel = RelayProtocol.channelIdForProof(proof)
        val unknownRole = RelayProtocol.MAGIC + byteArrayOf(0x7F) + channel + proof
        val truncatedChannel =
            RelayProtocol.MAGIC +
                byteArrayOf(RelayProtocol.ROLE_MAC.toByte()) +
                channel.copyOf(channel.size - 1)
        val truncatedProof =
            RelayProtocol.MAGIC +
                byteArrayOf(RelayProtocol.ROLE_MAC.toByte()) +
                channel +
                proof.copyOf(proof.size - 1)

        listOf(unknownRole, truncatedChannel, truncatedProof).forEach { bytes ->
            assertThrows(Exception::class.java) {
                RelayProtocol.readRegistration(DataInputStream(ByteArrayInputStream(bytes)), expectedEpoch = 42)
            }
        }
    }

    @Test
    fun `channel id without matching proof is rejected`() {
        val validProof = relayProof(epoch = 42, fill = 0x33)
        val wrongProof = relayProof(epoch = 42, fill = 0x44)
        val bytes =
            RelayProtocol.MAGIC +
                byteArrayOf(RelayProtocol.ROLE_ANDROID.toByte()) +
                RelayProtocol.channelIdForProof(validProof) +
                wrongProof

        assertThrows(IllegalArgumentException::class.java) {
            RelayProtocol.readRegistration(DataInputStream(ByteArrayInputStream(bytes)), expectedEpoch = 42)
        }
    }

    @Test
    fun `legacy R1 registration is rejected without downgrade`() {
        val legacyRegistration =
            "SKLNK-R1".toByteArray(Charsets.US_ASCII) +
                byteArrayOf(RelayProtocol.ROLE_ANDROID.toByte()) +
                ByteArray(RelayProtocol.CHANNEL_ID_BYTES)

        assertThrows(IllegalArgumentException::class.java) {
            RelayProtocol.readRegistration(
                DataInputStream(ByteArrayInputStream(legacyRegistration)),
                expectedEpoch = 42,
            )
        }
    }

    @Test
    fun `proof from a different relay epoch is rejected`() {
        val proof = relayProof(epoch = 41)
        val bytes =
            RelayProtocol.MAGIC +
                byteArrayOf(RelayProtocol.ROLE_ANDROID.toByte()) +
                RelayProtocol.channelIdForProof(proof) +
                proof

        assertThrows(IllegalArgumentException::class.java) {
            RelayProtocol.readRegistration(DataInputStream(ByteArrayInputStream(bytes)), expectedEpoch = 42)
        }
    }

    @Test
    fun `camera registration uses the appended service id`() {
        val proof = relayProof(epoch = 42, service = RelayService.CAMERA)
        val bytes =
            RelayProtocol.MAGIC +
                byteArrayOf(RelayProtocol.ROLE_ANDROID.toByte()) +
                RelayProtocol.channelIdForProof(proof) +
                proof

        val registration =
            RelayProtocol.readRegistration(DataInputStream(ByteArrayInputStream(bytes)), expectedEpoch = 42)

        assertEquals(RelayService.CAMERA, registration.service)
        assertEquals(4, registration.service.wireId)
    }

    @Test
    fun `relay epoch keeps previous day during overlap`() {
        val boundary = RelayEpoch.DURATION_MILLIS * 42

        assertEquals(41, RelayEpoch.advertisedEpoch(boundary))
        assertEquals(41, RelayEpoch.advertisedEpoch(boundary + RelayEpoch.OVERLAP_MILLIS - 1))
        assertEquals(42, RelayEpoch.advertisedEpoch(boundary + RelayEpoch.OVERLAP_MILLIS))
    }

    private fun relayProof(
        epoch: Long,
        fill: Byte = 0x21,
        service: RelayService = RelayService.CONTROL,
    ): ByteArray =
        java.nio.ByteBuffer
            .allocate(RelayProtocol.PROOF_BYTES)
            .putLong(epoch)
            .put(ByteArray(12) { fill })
            .put(service.wireId.toByte())
            .put(ByteArray(11) { (fill + 1).toByte() })
            .array()
}
