package com.skeinlink.core.pairing

import com.skeinlink.core.transport.readFrame
import com.skeinlink.core.transport.writeFrame
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.supervisorScope
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException
import java.net.InetSocketAddress
import javax.net.ssl.KeyManager
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocket

class LanPeerCheck internal constructor(
    private val clientKeyManagers: () -> Array<KeyManager>,
    private val checkPort: Int,
) {
    constructor(clientKeyManagers: () -> Array<KeyManager>) : this(clientKeyManagers, PEER_CHECK_PORT)

    suspend fun query(
        device: DeviceInfo,
        timeoutMillis: Int = 5_000,
    ): LanPeerCheckResult = exchange(device, timeoutMillis, LanPeerCheckWire::proof, LanPeerCheckWire::readResult)

    suspend fun prepare(
        payload: PairingPayload,
        androidPublicKey: ByteArray,
    ): LanPairingPreparation =
        exchange(
            device = payload.toDeviceInfo(0, 0),
            timeoutMillis = 5_000,
            request = { challenge ->
                LanPeerCheckWire.prepare(
                    challenge,
                    payload.pairingNonce.hexNonceToBytes(),
                    androidPublicKey,
                    requireNotNull(payload.macBleStaticKey).hexBleKeyToBytes(),
                )
            },
            result = LanPeerCheckWire::readPreparation,
        )

    suspend fun abortPreparation(payload: PairingPayload): LanPairingPreparation =
        exchange(
            device = payload.toDeviceInfo(0, 0),
            timeoutMillis = 5_000,
            request = { challenge -> LanPeerCheckWire.abort(challenge, payload.pairingNonce.hexNonceToBytes()) },
            result = LanPeerCheckWire::readPreparation,
        )

    suspend fun revoke(
        mac: SavedMac,
        timeoutMillis: Int,
    ): Boolean =
        exchange(
            device = mac.device,
            timeoutMillis = timeoutMillis,
            request = { challenge -> LanPeerCheckWire.revoke(challenge, mac.preparationNonce?.hexNonceToBytes()) },
            result = LanPeerCheckWire::readRevocation,
        )

    private suspend fun <T> exchange(
        device: DeviceInfo,
        timeoutMillis: Int,
        request: (ByteArray) -> ByteArray,
        result: (ByteArray, ByteArray) -> T,
    ): T =
        withContext(Dispatchers.IO) {
            require(timeoutMillis > 0)
            val pin = PinnedTrustManager(device.tlsFingerprint.hexFingerprintToBytes())
            val tls = SSLContext.getInstance("TLS").apply { init(clientKeyManagers(), arrayOf(pin), null) }
            supervisorScope {
                (tls.socketFactory.createSocket() as SSLSocket).use { socket ->
                    val exchange =
                        async {
                            socket.sslParameters =
                                socket.sslParameters.apply { applicationProtocols = arrayOf(LanPeerCheckWire.ALPN) }
                            socket.connect(InetSocketAddress(device.host, checkPort), timeoutMillis)
                            socket.soTimeout = timeoutMillis
                            socket.startHandshake()
                            if (socket.applicationProtocol != LanPeerCheckWire.ALPN) throw PeerCheckUnavailable()
                            verifyPeer(socket, device.id, request, result)
                        }
                    try {
                        withTimeout(timeoutMillis.toLong()) { exchange.await() }
                    } finally {
                        exchange.cancel()
                    }
                }
            }
        }

    private fun <T> verifyPeer(
        socket: SSLSocket,
        expectedMacId: String,
        request: (ByteArray) -> ByteArray,
        result: (ByteArray, ByteArray) -> T,
    ): T {
        val input = DataInputStream(socket.inputStream)
        val output = DataOutputStream(socket.outputStream)
        val (macId, challenge) = LanPeerCheckWire.readHello(input.readControlFrame())
        if (macId != expectedMacId) throw IOException("Peer check returned a different Mac ID")
        output.writeFrame(request(challenge))
        return result(input.readControlFrame(), challenge)
    }

    private fun DataInputStream.readControlFrame(): ByteArray =
        readFrame(LanPeerCheckWire.MAX_FRAME_SIZE) ?: throw IOException("Incomplete peer check")

    private companion object {
        const val PEER_CHECK_PORT = 58_003
    }
}

class PeerCheckUnavailable : IOException("Mac did not negotiate the peer-check protocol")

enum class LanPeerCheckResult {
    NOT_ENROLLED,
    ENROLLED,
}

enum class LanPairingPreparation {
    WAITING_FOR_MAC,
    PREPARED,
    REJECTED,
}
