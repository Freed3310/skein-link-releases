package com.skeinlink.core.pairing

import com.skeinlink.core.transport.readFrame
import com.skeinlink.core.transport.writeFrame
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException
import java.nio.ByteBuffer
import java.security.MessageDigest
import java.util.UUID
import javax.net.ssl.SSLSocket

class LanPeerActivation(
    private val macId: String,
    private val preparationNonce: String,
    private val selectionRevision: Long,
    private val settingsFrame: ByteArray,
) {
    fun configure(socket: SSLSocket) {
        socket.sslParameters = socket.sslParameters.apply { applicationProtocols = arrayOf(ALPN) }
    }

    fun awaitReady(socket: SSLSocket) {
        requireActivation(socket.applicationProtocol == ALPN, "Mac does not support activation")
        val input = DataInputStream(socket.inputStream)
        val output = DataOutputStream(socket.outputStream)
        val hello =
            input.readFrame(LanPeerCheckWire.MAX_FRAME_SIZE) ?: throw IOException("Missing activation challenge")
        val (macIdFromChannel, challenge) = LanPeerCheckWire.readHello(hello)
        val request = request(challenge)
        requireActivation(macIdFromChannel == macId, "Wrong Mac for activation")
        output.writeFrame(request)
        output.writeFrame(settingsFrame)
        val ready = input.readFrame(request.size)
        requireActivation(
            ready != null && ready.contentEquals(request.copyOf().also { it[0] = READY }),
            "Mac did not confirm activation",
        )
    }

    internal fun request(challenge: ByteArray): ByteArray {
        require(challenge.size == 32 && selectionRevision > 0)
        val nonce = preparationNonce.hexNonceToBytes().also { require(it.size == PAIRING_NONCE_SIZE_BYTES) }
        return ByteBuffer
            .allocate(73)
            .put(ACTIVATE)
            .put(challenge)
            .put(nonce)
            .putLong(selectionRevision)
            .array()
    }

    private companion object {
        const val ALPN = "skeinlink-active-peer/1"
        const val ACTIVATE: Byte = 7
        const val READY: Byte = 8
    }
}

private fun requireActivation(
    valid: Boolean,
    message: String,
) {
    if (!valid) throw IOException(message)
}

fun pairingBleDiscoveryUuid(nonce: String): UUID {
    val bytes = nonce.hexNonceToBytes()
    require(bytes.size == PAIRING_NONCE_SIZE_BYTES)
    val digest = MessageDigest.getInstance("SHA-256").digest("skeinlink-ble-discovery/1".encodeToByteArray() + bytes)
    val buffer = ByteBuffer.wrap(digest)
    return UUID(buffer.long, buffer.long)
}
