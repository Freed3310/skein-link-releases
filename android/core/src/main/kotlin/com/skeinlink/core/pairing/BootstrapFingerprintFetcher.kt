package com.skeinlink.core.pairing

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.net.InetSocketAddress
import java.security.SecureRandom
import java.security.cert.CertificateException
import javax.net.ssl.KeyManager
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocket

interface FingerprintFetcher {
    suspend fun fetchFingerprint(
        host: String,
        port: Int,
        timeoutMillis: Int = 5_000,
    ): ByteArray
}

class BootstrapFingerprintFetcher(
    private val clientKeyManagers: () -> Array<KeyManager> = { emptyArray() },
) : FingerprintFetcher {
    override suspend fun fetchFingerprint(
        host: String,
        port: Int,
        timeoutMillis: Int,
    ): ByteArray =
        withContext(Dispatchers.IO) {
            val capturingTrustManager = CapturingTrustManager()
            val sslContext =
                SSLContext.getInstance("TLS").apply {
                    init(clientKeyManagers(), arrayOf(capturingTrustManager), SecureRandom())
                }

            (sslContext.socketFactory.createSocket() as SSLSocket).use { socket ->
                socket.connect(InetSocketAddress(host, port), timeoutMillis)
                socket.soTimeout = timeoutMillis
                socket.startHandshake()
            }

            val leaf =
                capturingTrustManager.capturedChain?.firstOrNull()
                    ?: throw CertificateException("Peer presented no certificate")
            sha256Fingerprint(leaf)
        }
}
