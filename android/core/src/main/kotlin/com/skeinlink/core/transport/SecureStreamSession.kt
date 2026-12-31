package com.skeinlink.core.transport

import com.skeinlink.core.crypto.BleSessionCipher
import com.skeinlink.core.crypto.BleX25519KeyPair
import com.skeinlink.core.crypto.SessionDomain
import com.skeinlink.core.crypto.SkeinLinkNoiseInitiator
import com.skeinlink.core.crypto.SkeinLinkNoiseResponder
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException

class SecureStreamSession private constructor(
    private val input: DataInputStream,
    private val output: DataOutputStream,
    private val sendCipher: BleSessionCipher,
    private val receiveCipher: BleSessionCipher,
) {
    fun writeFrame(plaintext: ByteArray) {
        output.writeFrame(sendCipher.encrypt(plaintext))
    }

    fun readFrame(): ByteArray? {
        val frame = input.readFrame() ?: return null
        return receiveCipher.decrypt(frame)
    }

    companion object {
        internal val SESSION_MAGIC = "SKLNK-U2".toByteArray(Charsets.US_ASCII)

        private const val MAX_RESYNC_BYTES = 1 shl 20

        fun handshake(
            input: DataInputStream,
            output: DataOutputStream,
            localStatic: BleX25519KeyPair,
            isInitiator: Boolean,
            domainSeparator: ByteArray = SessionDomain.USB_V2,
            expectedRemoteStaticPublicKey: ByteArray? = null,
        ): SecureStreamSession {
            val noiseSession =
                if (isInitiator) {
                    val initiator =
                        SkeinLinkNoiseInitiator(
                            localStatic = localStatic,
                            domain = domainSeparator,
                            expectedRemoteStaticPublicKey = expectedRemoteStaticPublicKey,
                        )
                    writeHandshake(output, initiator.messageOne())
                    val messageThree = initiator.receiveMessageTwo(readHandshake(input))
                    writeHandshake(output, messageThree)
                    initiator.receiveFinished(readHandshake(input))
                } else {
                    val responder =
                        SkeinLinkNoiseResponder(
                            localStatic = localStatic,
                            domain = domainSeparator,
                            expectedRemoteStaticPublicKey = expectedRemoteStaticPublicKey,
                        )
                    writeHandshake(output, responder.receiveMessageOne(readHandshake(input)))
                    val finished = responder.receiveMessageThree(readHandshake(input))
                    writeHandshake(output, finished.message)
                    finished.session
                }

            return SecureStreamSession(
                input = input,
                output = output,
                sendCipher = noiseSession.sendCipher,
                receiveCipher = noiseSession.receiveCipher,
            )
        }

        private fun writeHandshake(
            output: DataOutputStream,
            payload: ByteArray,
        ) {
            output.write(SESSION_MAGIC)
            output.writeFrame(payload)
        }

        private fun readHandshake(input: DataInputStream): ByteArray {
            awaitSessionMagic(input)
            return input.readFrame() ?: throw IOException("Peer closed the stream before its handshake")
        }

        private fun awaitSessionMagic(input: DataInputStream) {
            val window = ByteArray(SESSION_MAGIC.size)
            var filled = 0
            var skipped = 0
            while (true) {
                val next = input.read()
                if (next < 0) throw IOException("Peer closed the stream before its handshake")
                if (filled < window.size) {
                    window[filled] = next.toByte()
                    filled++
                } else {
                    System.arraycopy(window, 1, window, 0, window.size - 1)
                    window[window.size - 1] = next.toByte()
                    skipped++
                }
                if (filled == window.size && window.contentEquals(SESSION_MAGIC)) return
                require(skipped <= MAX_RESYNC_BYTES) { "No session marker after $skipped bytes" }
            }
        }
    }
}
