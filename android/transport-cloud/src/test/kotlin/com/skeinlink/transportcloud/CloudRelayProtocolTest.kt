package com.skeinlink.transportcloud

import com.skeinlink.core.crypto.CloudRelayCredential
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertThrows
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException
import java.nio.ByteBuffer

class CloudRelayProtocolTest {
    @Test
    fun `registration sends Android role channel id and proof`() {
        val channelId = ByteArray(32) { it.toByte() }
        val proof = ByteArray(32) { (it + 32).toByte() }
        val sent = ByteArrayOutputStream()

        CloudRelayProtocol.register(
            input = relayInput(epoch = 42, acknowledgement = 1),
            output = DataOutputStream(sent),
            credentialForEpoch = { epoch ->
                org.junit.Assert.assertEquals(42, epoch)
                CloudRelayCredential(channelId, proof)
            },
        )

        assertArrayEquals(
            "SKLNK-R2".toByteArray(Charsets.US_ASCII) + byteArrayOf(2) + channelId + proof,
            sent.toByteArray(),
        )
    }

    @Test
    fun `registration rejects a relay without ready acknowledgement`() {
        assertThrows(IOException::class.java) {
            CloudRelayProtocol.register(
                input = relayInput(epoch = 42, acknowledgement = 0),
                output = DataOutputStream(ByteArrayOutputStream()),
                credentialForEpoch = { CloudRelayCredential(ByteArray(32), ByteArray(32)) },
            )
        }
    }

    @Test
    fun `registration rejects invalid credential lengths before writing`() {
        assertThrows(IllegalArgumentException::class.java) {
            CloudRelayProtocol.register(
                input = relayInput(epoch = 42, acknowledgement = 1),
                output = DataOutputStream(ByteArrayOutputStream()),
                credentialForEpoch = { CloudRelayCredential(ByteArray(31), ByteArray(32)) },
            )
        }
        assertThrows(IllegalArgumentException::class.java) {
            CloudRelayProtocol.register(
                input = relayInput(epoch = 42, acknowledgement = 1),
                output = DataOutputStream(ByteArrayOutputStream()),
                credentialForEpoch = { CloudRelayCredential(ByteArray(32), ByteArray(31)) },
            )
        }
    }

    @Test
    fun `registration rejects invalid server hello`() {
        assertThrows(IOException::class.java) {
            CloudRelayProtocol.register(
                input = DataInputStream(ByteArrayInputStream(ByteArray(16))),
                output = DataOutputStream(ByteArrayOutputStream()),
                credentialForEpoch = { CloudRelayCredential(ByteArray(32), ByteArray(32)) },
            )
        }
    }

    private fun relayInput(
        epoch: Long,
        acknowledgement: Int,
    ): DataInputStream {
        val bytes =
            "SKLNK-E2".toByteArray(Charsets.US_ASCII) +
                ByteBuffer.allocate(Long.SIZE_BYTES).putLong(epoch).array() +
                byteArrayOf(acknowledgement.toByte())
        return DataInputStream(ByteArrayInputStream(bytes))
    }
}
