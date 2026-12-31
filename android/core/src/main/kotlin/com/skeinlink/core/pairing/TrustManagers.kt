package com.skeinlink.core.pairing

import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import javax.net.ssl.X509TrustManager

class PinnedTrustManager(
    private val expectedFingerprint: ByteArray,
) : X509TrustManager {
    override fun checkClientTrusted(
        chain: Array<out X509Certificate>,
        authType: String,
    ) = checkPinned(chain)

    override fun checkServerTrusted(
        chain: Array<out X509Certificate>,
        authType: String,
    ) = checkPinned(chain)

    override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()

    private fun checkPinned(chain: Array<out X509Certificate>) {
        val leaf = chain.firstOrNull() ?: throw CertificateException("Empty certificate chain")
        if (!sha256Fingerprint(leaf).contentEquals(expectedFingerprint)) {
            throw CertificateException("Pinned TLS fingerprint mismatch")
        }
    }
}

class CapturingTrustManager : X509TrustManager {
    var capturedChain: Array<out X509Certificate>? = null
        private set

    override fun checkClientTrusted(
        chain: Array<out X509Certificate>,
        authType: String,
    ) {
        capturedChain = chain
    }

    override fun checkServerTrusted(
        chain: Array<out X509Certificate>,
        authType: String,
    ) {
        capturedChain = chain
    }

    override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
}
