package com.skeinlink.core.transport

import com.skeinlink.core.crypto.BleCiphertextRejected
import com.skeinlink.core.crypto.BleX25519
import com.skeinlink.core.crypto.NoiseHandshakeRejected
import com.skeinlink.core.crypto.SessionDomain
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.PipedInputStream
import java.io.PipedOutputStream
import java.util.concurrent.ExecutionException
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

class SecureStreamSessionTest {
    @Test
    fun `both sides derive matching keys and exchange frames`() {
        harness().use { wire ->
            wire.initiator.writeFrame("привет с Mac".toByteArray())
            assertArrayEquals("привет с Mac".toByteArray(), wire.responder.readFrame())

            wire.responder.writeFrame("привет с Android".toByteArray())
            assertArrayEquals("привет с Android".toByteArray(), wire.initiator.readFrame())
        }
    }

    @Test
    fun `frame order is preserved across many messages`() {
        harness().use { wire ->
            repeat(50) { index -> wire.initiator.writeFrame("frame-$index".toByteArray()) }
            repeat(50) { index ->
                assertEquals("frame-$index", wire.responder.readFrame()?.decodeToString())
            }
        }
    }

    @Test
    fun `empty and large frames survive the round trip`() {
        harness().use { wire ->
            wire.initiator.writeFrame(ByteArray(0))
            assertArrayEquals(ByteArray(0), wire.responder.readFrame())

            val large = ByteArray(256 * 1024) { (it % 251).toByte() }
            wire.initiator.writeFrame(large)
            assertArrayEquals(large, wire.responder.readFrame())
        }
    }

    @Test
    fun `clean end of stream reads as null rather than an error`() {
        harness().use { wire ->
            wire.initiator.writeFrame("last".toByteArray())
            assertArrayEquals("last".toByteArray(), wire.responder.readFrame())
            wire.closeInitiatorOutput()
            assertNull(wire.responder.readFrame())
        }
    }

    @Test
    fun `tampered ciphertext is rejected`() {
        harness().use { wire ->
            wire.corruptNextFrame = true
            wire.initiator.writeFrame("перевод 100 рублей".toByteArray())
            assertThrows(BleCiphertextRejected::class.java) { wire.responder.readFrame() }
        }
    }

    @Test
    fun `replayed frame is rejected`() {
        harness().use { wire ->
            wire.replayNextFrame = true
            wire.initiator.writeFrame("однократное действие".toByteArray())
            assertArrayEquals("однократное действие".toByteArray(), wire.responder.readFrame())
            assertThrows(BleCiphertextRejected::class.java) { wire.responder.readFrame() }
        }
    }

    @Test
    fun `usb domain differs from the ble default`() {
        assertFalse(SessionDomain.USB_V2.contentEquals(SessionDomain.BLE_V2))
    }

    @Test
    fun `handshake rejects a remote static key that is not pinned`() {
        val toResponderInput = PipedInputStream(1 shl 16)
        val toResponderOutput = PipedOutputStream(toResponderInput)
        val toInitiatorInput = PipedInputStream(1 shl 16)
        val toInitiatorOutput = PipedOutputStream(toInitiatorInput)
        val initiatorStatic = BleX25519.generateKeyPair()
        val responderStatic = BleX25519.generateKeyPair()
        val unrelatedStatic = BleX25519.generateKeyPair()
        val executor = Executors.newFixedThreadPool(2)
        try {
            val initiator =
                executor.submit<SecureStreamSession> {
                    SecureStreamSession.handshake(
                        input = DataInputStream(toInitiatorInput),
                        output = DataOutputStream(toResponderOutput),
                        localStatic = initiatorStatic,
                        isInitiator = true,
                        domainSeparator = SessionDomain.CLOUD_V2,
                        expectedRemoteStaticPublicKey = responderStatic.publicKeyRaw,
                    )
                }
            val responder =
                executor.submit<SecureStreamSession> {
                    SecureStreamSession.handshake(
                        input = DataInputStream(toResponderInput),
                        output = DataOutputStream(toInitiatorOutput),
                        localStatic = responderStatic,
                        isInitiator = false,
                        domainSeparator = SessionDomain.CLOUD_V2,
                        expectedRemoteStaticPublicKey = unrelatedStatic.publicKeyRaw,
                    )
                }

            val failure =
                assertThrows(ExecutionException::class.java) {
                    responder.get(10, TimeUnit.SECONDS)
                }
            assertTrue(failure.cause is NoiseHandshakeRejected)
            initiator.cancel(true)
        } finally {
            executor.shutdownNow()
        }
    }

    private fun harness(
        initiatorDomain: ByteArray = SessionDomain.USB_V2,
        responderDomain: ByteArray = SessionDomain.USB_V2,
    ): Harness = Harness(initiatorDomain, responderDomain)

    private class Harness(
        initiatorDomain: ByteArray,
        responderDomain: ByteArray,
    ) : AutoCloseable {
        var corruptNextFrame = false
        var replayNextFrame = false

        private val toRelay = pipe()
        private val toResponder = pipe()
        private val backToInitiator = pipe()
        private val executor = Executors.newFixedThreadPool(3)

        val initiator: SecureStreamSession
        val responder: SecureStreamSession

        init {
            val relayInput = DataInputStream(toRelay.first)
            val relayOutput = DataOutputStream(toResponder.second)
            executor.submit {
                repeat(2) {
                    val magic = ByteArray(SecureStreamSession.SESSION_MAGIC.size)
                    relayInput.readFully(magic)
                    relayOutput.write(magic)
                    relayInput.readFrame()?.let { relayOutput.writeFrame(it) }
                }
                while (true) {
                    val frame = relayInput.readFrame() ?: break
                    if (corruptNextFrame) {
                        corruptNextFrame = false
                        frame[frame.size - 1] = (frame[frame.size - 1].toInt() xor 0x01).toByte()
                    }
                    relayOutput.writeFrame(frame)
                    if (replayNextFrame) {
                        replayNextFrame = false
                        relayOutput.writeFrame(frame)
                    }
                }
                relayOutput.flush()
                toResponder.second.close()
            }

            val initiatorFuture =
                executor.submit<SecureStreamSession> {
                    SecureStreamSession.handshake(
                        input = DataInputStream(backToInitiator.first),
                        output = DataOutputStream(toRelay.second),
                        localStatic = BleX25519.generateKeyPair(),
                        isInitiator = true,
                        domainSeparator = initiatorDomain,
                    )
                }
            val responderFuture =
                executor.submit<SecureStreamSession> {
                    SecureStreamSession.handshake(
                        input = DataInputStream(toResponder.first),
                        output = DataOutputStream(backToInitiator.second),
                        localStatic = BleX25519.generateKeyPair(),
                        isInitiator = false,
                        domainSeparator = responderDomain,
                    )
                }
            initiator = initiatorFuture.get(TIMEOUT_SECONDS, TimeUnit.SECONDS)
            responder = responderFuture.get(TIMEOUT_SECONDS, TimeUnit.SECONDS)
        }

        fun closeInitiatorOutput() {
            toRelay.second.close()
        }

        override fun close() {
            executor.shutdownNow()
        }

        private companion object {
            const val TIMEOUT_SECONDS = 10L
            const val PIPE_CAPACITY = 1 shl 20

            fun pipe(): Pair<PipedInputStream, PipedOutputStream> {
                val input = PipedInputStream(PIPE_CAPACITY)
                return input to PipedOutputStream(input)
            }
        }
    }
}
