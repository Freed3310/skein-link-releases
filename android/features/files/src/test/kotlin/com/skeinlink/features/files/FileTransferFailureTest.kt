package com.skeinlink.features.files

import org.junit.Assert.assertEquals
import org.junit.Test
import java.io.EOFException
import java.io.IOException
import java.net.ConnectException
import java.net.ProtocolException
import java.net.SocketTimeoutException
import java.net.UnknownHostException
import java.security.cert.CertificateException
import javax.net.ssl.SSLHandshakeException

class FileTransferFailureTest {
    @Test
    fun `a refused connection reads as unreachable`() {
        assertEquals(FileTransferFailure.UNREACHABLE, classify(ConnectException("failed to connect to /192.168.0.5")))
        assertEquals(FileTransferFailure.UNREACHABLE, classify(SocketTimeoutException("timeout")))
        assertEquals(FileTransferFailure.UNREACHABLE, classify(UnknownHostException("skein")))
    }

    @Test
    fun `a rejected handshake reads as a pairing problem, not a network one`() {
        assertEquals(FileTransferFailure.REJECTED, classify(SSLHandshakeException("bad certificate")))
    }

    @Test
    fun `the cause chain is searched, not just the top exception`() {
        val handshake = SSLHandshakeException("pin mismatch").apply { initCause(CertificateException()) }
        val wrapped = IOException("connection closed", handshake)
        assertEquals(FileTransferFailure.REJECTED, classify(wrapped))
    }

    @Test
    fun `a transport close during TLS handshake is interrupted rather than unpaired`() {
        assertEquals(FileTransferFailure.INTERRUPTED, classify(SSLHandshakeException("connection closed")))
    }

    @Test
    fun `a broken stream reads as interrupted`() {
        assertEquals(FileTransferFailure.INTERRUPTED, classify(EOFException()))
    }

    @Test
    fun `Android truncated HTTP body is retryable even when wrapped`() {
        val failure = ProtocolException("unexpected end of stream")
        assertEquals(FileTransferFailure.INTERRUPTED, classify(IOException("download failed", failure)))
        assertEquals(true, isRetryableTransferFailure(failure))
    }

    @Test
    fun `malformed HTTP protocol does not cause endless retries`() {
        val failure = ProtocolException("Unexpected status line: invalid")
        assertEquals(FileTransferFailure.UNKNOWN, classify(failure))
        assertEquals(false, isRetryableTransferFailure(failure))
    }

    @Test
    fun `certificate rejection takes precedence over a truncated stream`() {
        val failure = ProtocolException("unexpected end of stream").apply { initCause(CertificateException()) }
        assertEquals(FileTransferFailure.REJECTED, classify(failure))
        assertEquals(false, isRetryableTransferFailure(failure))
    }

    @Test
    fun `an answer from the Mac is told apart from a network failure`() {
        assertEquals(FileTransferFailure.SERVER, classify(FileTransferException("Mac rejected the upload (HTTP 507)")))
    }

    @Test
    fun `an unrecognised failure stays unknown rather than guessing`() {
        assertEquals(FileTransferFailure.UNKNOWN, classify(IllegalStateException("something else")))
    }

    @Test
    fun `a looping cause chain terminates instead of hanging`() {
        val outer = IOException("outer")
        val inner = IOException("inner", outer)
        outer.initCause(inner)
        assertEquals(FileTransferFailure.UNKNOWN, classify(outer))
    }

    private fun classify(error: Throwable): FileTransferFailure = classifyFileTransferFailure(error)
}
