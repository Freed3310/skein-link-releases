package com.skeinlink.features.files

import java.io.EOFException
import java.io.InterruptedIOException
import java.net.ConnectException
import java.net.NoRouteToHostException
import java.net.PortUnreachableException
import java.net.ProtocolException
import java.net.SocketException
import java.net.SocketTimeoutException
import java.net.UnknownHostException
import java.security.cert.CertificateException
import javax.net.ssl.SSLException
import javax.net.ssl.SSLHandshakeException
import javax.net.ssl.SSLPeerUnverifiedException

enum class FileTransferFailure {
    UNREACHABLE,

    REJECTED,

    INTERRUPTED,

    SERVER,

    LOCAL,

    UNKNOWN,
}

internal fun classifyFileTransferFailure(error: Throwable): FileTransferFailure {
    val causes = mutableListOf<Throwable>()
    var current: Throwable? = error
    val seen = mutableSetOf<Throwable>()
    while (current != null && seen.add(current)) {
        causes += current
        current = current.cause
    }
    val certificateRejected =
        causes.any { it is SSLPeerUnverifiedException || it is CertificateException }
    return if (certificateRejected) {
        FileTransferFailure.REJECTED
    } else {
        causes.firstNotNullOfOrNull(::classifyOne) ?: FileTransferFailure.UNKNOWN
    }
}

private fun classifyOne(error: Throwable): FileTransferFailure? =
    when (error) {
        is SSLHandshakeException ->
            if (error.message?.contains("closed", ignoreCase = true) == true ||
                error.message?.contains("EOF", ignoreCase = true) == true
            ) {
                FileTransferFailure.INTERRUPTED
            } else {
                FileTransferFailure.REJECTED
            }
        is ConnectException, is NoRouteToHostException, is PortUnreachableException, is UnknownHostException ->
            FileTransferFailure.UNREACHABLE
        is SocketTimeoutException -> FileTransferFailure.UNREACHABLE
        is FileTransferException -> FileTransferFailure.SERVER
        is ProtocolException ->
            if (error.message?.equals("unexpected end of stream", ignoreCase = true) == true) {
                FileTransferFailure.INTERRUPTED
            } else {
                null
            }
        is EOFException, is SSLException, is SocketException, is InterruptedIOException ->
            FileTransferFailure.INTERRUPTED
        is java.io.IOException ->
            if (isOutOfSpaceError(error)) FileTransferFailure.LOCAL else null
        else -> null
    }

internal fun isOutOfSpaceError(error: Throwable): Boolean {
    val text = error.message.orEmpty()
    return text.contains("No space left", ignoreCase = true) ||
        text.contains("ENOSPC", ignoreCase = true) ||
        text.contains("insufficient_space", ignoreCase = true)
}
