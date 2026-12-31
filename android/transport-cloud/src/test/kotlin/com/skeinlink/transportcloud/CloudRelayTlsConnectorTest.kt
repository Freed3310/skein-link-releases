package com.skeinlink.transportcloud

import org.junit.After
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertThrows
import org.junit.Before
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.net.ServerSocket
import java.security.KeyStore
import java.security.SecureRandom
import java.util.concurrent.atomic.AtomicReference
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLHandshakeException
import javax.net.ssl.SSLServerSocket
import javax.net.ssl.SSLSocket
import javax.net.ssl.TrustManagerFactory

class CloudRelayTlsConnectorTest {
    private val tempFolder = TemporaryFolder().apply { create() }
    private lateinit var server: SSLServerSocket
    private lateinit var clientContext: SSLContext
    private var acceptorThread: Thread? = null

    @Before
    fun createTlsContexts() {
        val password = "changeit".toCharArray()
        val keystoreFile = File(tempFolder.root, "relay.p12")
        val keytool = File(System.getProperty("java.home"), "bin/keytool").absolutePath
        val process =
            ProcessBuilder(
                keytool,
                "-genkeypair",
                "-alias",
                "relay-test",
                "-keyalg",
                "EC",
                "-storetype",
                "PKCS12",
                "-keystore",
                keystoreFile.absolutePath,
                "-storepass",
                String(password),
                "-keypass",
                String(password),
                "-dname",
                "CN=localhost",
                "-ext",
                "SAN=dns:localhost",
                "-validity",
                "1",
            ).redirectErrorStream(true).start()
        check(process.waitFor() == 0) { "keytool failed: ${process.inputStream.bufferedReader().readText()}" }

        val keyStore =
            KeyStore.getInstance("PKCS12").apply {
                keystoreFile.inputStream().use { load(it, password) }
            }
        val keyManagers =
            KeyManagerFactory
                .getInstance(KeyManagerFactory.getDefaultAlgorithm())
                .apply {
                    init(keyStore, password)
                }.keyManagers
        val trustManagers =
            TrustManagerFactory
                .getInstance(TrustManagerFactory.getDefaultAlgorithm())
                .apply {
                    init(keyStore)
                }.trustManagers
        val serverContext =
            SSLContext.getInstance(CloudRelayTlsConnector.TLS_PROTOCOL).apply {
                init(keyManagers, null, SecureRandom())
            }
        clientContext =
            SSLContext.getInstance(CloudRelayTlsConnector.TLS_PROTOCOL).apply {
                init(null, trustManagers, SecureRandom())
            }
        server = serverContext.serverSocketFactory.createServerSocket(0) as SSLServerSocket
        server.enabledProtocols = arrayOf(CloudRelayTlsConnector.TLS_PROTOCOL)
    }

    @After
    fun closeServer() {
        server.close()
        acceptorThread?.join(1_000)
    }

    @Test
    fun `connects with TLS 1 3 and hostname verification`() {
        val negotiatedProtocol = AtomicReference<String>()
        acceptTlsOnce(negotiatedProtocol)

        CloudRelayTlsConnector(clientContext.socketFactory)
            .connect(endpoint("localhost"), CONNECT_TIMEOUT_MS, HANDSHAKE_TIMEOUT_MS)
            .use { socket ->
                assertEquals(CloudRelayTlsConnector.TLS_PROTOCOL, socket.session.protocol)
                assertArrayEquals(arrayOf(CloudRelayTlsConnector.TLS_PROTOCOL), socket.enabledProtocols)
                assertEquals(
                    CloudRelayTlsConnector.ENDPOINT_IDENTIFICATION_ALGORITHM,
                    socket.sslParameters.endpointIdentificationAlgorithm,
                )
            }

        acceptorThread?.join(1_000)
        assertEquals(CloudRelayTlsConnector.TLS_PROTOCOL, negotiatedProtocol.get())
    }

    @Test
    fun `rejects a trusted certificate for another hostname`() {
        acceptTlsOnce()

        assertThrows(SSLHandshakeException::class.java) {
            CloudRelayTlsConnector(clientContext.socketFactory)
                .connect(endpoint("127.0.0.1"), CONNECT_TIMEOUT_MS, HANDSHAKE_TIMEOUT_MS)
        }
    }

    @Test
    fun `does not fall back when relay speaks plaintext`() {
        server.close()
        val plaintextServer = ServerSocket(0)
        val received = AtomicReference<ByteArray>()
        acceptorThread =
            Thread {
                plaintextServer.accept().use { socket ->
                    received.set(socket.getInputStream().readNBytes(8))
                }
                plaintextServer.close()
            }.apply {
                isDaemon = true
                start()
            }

        assertThrows(Exception::class.java) {
            CloudRelayTlsConnector(clientContext.socketFactory)
                .connect(
                    CloudRelayEndpoint("127.0.0.1", plaintextServer.localPort),
                    CONNECT_TIMEOUT_MS,
                    HANDSHAKE_TIMEOUT_MS,
                )
        }
        acceptorThread?.join(1_000)
        assertFalse(received.get().contentEquals("SKLNK-R1".toByteArray(Charsets.US_ASCII)))
    }

    private fun acceptTlsOnce(negotiatedProtocol: AtomicReference<String>? = null) {
        acceptorThread =
            Thread {
                try {
                    (server.accept() as SSLSocket).use { socket ->
                        socket.startHandshake()
                        negotiatedProtocol?.set(socket.session.protocol)
                    }
                } catch (_: Exception) {
                }
            }.apply {
                isDaemon = true
                start()
            }
    }

    private fun endpoint(host: String) = CloudRelayEndpoint(host, server.localPort)

    private companion object {
        const val CONNECT_TIMEOUT_MS = 2_000
        const val HANDSHAKE_TIMEOUT_MS = 2_000
    }
}
