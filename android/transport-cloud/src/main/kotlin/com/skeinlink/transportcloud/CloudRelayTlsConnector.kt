package com.skeinlink.transportcloud

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.DataInputStream
import java.io.IOException
import java.net.InetSocketAddress
import java.net.Socket
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocket
import javax.net.ssl.SSLSocketFactory

internal class CloudRelayTlsConnector(
    private val socketFactory: SSLSocketFactory = SSLContext.getDefault().socketFactory,
) {
    internal fun createSocket(): Socket =
        socketFactory.createSocket() as? SSLSocket
            ?: throw IOException("TLS socket factory returned a non-TLS socket")

    fun connect(
        endpoint: CloudRelayEndpoint,
        connectTimeoutMillis: Int,
        handshakeTimeoutMillis: Int,
    ): SSLSocket =
        connect(
            socket = createSocket(),
            endpoint = endpoint,
            connectTimeoutMillis = connectTimeoutMillis,
            handshakeTimeoutMillis = handshakeTimeoutMillis,
        )

    internal fun connect(
        socket: Socket,
        endpoint: CloudRelayEndpoint,
        connectTimeoutMillis: Int,
        handshakeTimeoutMillis: Int,
    ): SSLSocket {
        val tlsSocket = socket as? SSLSocket ?: throw IOException("Relay socket is not a TLS socket")
        try {
            require(tlsSocket.supportedProtocols.contains(TLS_PROTOCOL)) {
                "$TLS_PROTOCOL is not supported by this device"
            }
            tlsSocket.enabledProtocols = arrayOf(TLS_PROTOCOL)
            tlsSocket.sslParameters =
                tlsSocket.sslParameters.apply {
                    endpointIdentificationAlgorithm = ENDPOINT_IDENTIFICATION_ALGORITHM
                }
            tlsSocket.keepAlive = true
            tlsSocket.tcpNoDelay = true
            tlsSocket.connect(InetSocketAddress(endpoint.host, endpoint.port), connectTimeoutMillis)
            tlsSocket.soTimeout = handshakeTimeoutMillis
            tlsSocket.startHandshake()
            return tlsSocket
        } catch (
            @Suppress("TooGenericExceptionCaught") error: Exception,
        ) {
            runCatching { tlsSocket.close() }
            throw error
        }
    }

    companion object {
        const val TLS_PROTOCOL = "TLSv1.3"
        const val ENDPOINT_IDENTIFICATION_ALGORITHM = "HTTPS"
    }
}

suspend fun checkCloudRelay(endpoint: CloudRelayEndpoint): Unit =
    withContext(Dispatchers.IO) {
        CloudRelayTlsConnector().connect(endpoint, 5_000, 5_000).use { socket ->
            CloudRelayProtocol.readEpoch(DataInputStream(socket.getInputStream()))
        }
        Unit
    }
