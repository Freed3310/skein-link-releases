package com.skeinlink.cloudrelay

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.net.InetAddress
import java.nio.file.Files
import javax.net.ssl.SSLSocket

class RelayTlsTest {
    private val tempFolder = TemporaryFolder().apply { create() }

    @Test
    fun `configuration is fail closed when TLS secrets are missing`() {
        assertThrows(IllegalStateException::class.java) {
            RelayTlsConfiguration.fromEnvironment(emptyMap())
        }
    }

    @Test
    fun `server accepts only TLS 1 3`() {
        val password = "test-password"
        val keyStore = File(tempFolder.root, "relay.p12")
        generateKeyStore(keyStore, password)
        val passwordFile = File(tempFolder.root, "relay-password")
        Files.writeString(passwordFile.toPath(), password)

        RelayTls
            .createServerSocket(
                port = 0,
                configuration = RelayTlsConfiguration(keyStore.toPath(), passwordFile.toPath()),
                bindAddress = InetAddress.getLoopbackAddress(),
            ).use { server ->
                assertArrayEquals(arrayOf(RelayTls.PROTOCOL), server.enabledProtocols)
                assertEquals(false, server.needClientAuth)

                val acceptedProtocol = arrayOfNulls<String>(1)
                val acceptor =
                    Thread {
                        (server.accept() as SSLSocket).use { socket ->
                            socket.startHandshake()
                            acceptedProtocol[0] = socket.session.protocol
                        }
                    }.apply {
                        isDaemon = true
                        start()
                    }

                testClientContext(keyStore, password)
                    .socketFactory
                    .createSocket(InetAddress.getLoopbackAddress(), server.localPort)
                    .use { rawSocket ->
                        val socket = rawSocket as SSLSocket
                        socket.enabledProtocols = arrayOf(RelayTls.PROTOCOL)
                        socket.startHandshake()
                        assertEquals(RelayTls.PROTOCOL, socket.session.protocol)
                    }
                acceptor.join(1_000)
                assertEquals(RelayTls.PROTOCOL, acceptedProtocol[0])
            }
    }

    private fun generateKeyStore(
        output: File,
        password: String,
    ) {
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
                output.absolutePath,
                "-storepass",
                password,
                "-keypass",
                password,
                "-dname",
                "CN=localhost",
                "-validity",
                "1",
            ).redirectErrorStream(true).start()
        check(process.waitFor() == 0) { "keytool failed: ${process.inputStream.bufferedReader().readText()}" }
    }

    private fun testClientContext(
        keyStoreFile: File,
        password: String,
    ): javax.net.ssl.SSLContext {
        val keyStore =
            java.security.KeyStore.getInstance("PKCS12").apply {
                keyStoreFile.inputStream().use { load(it, password.toCharArray()) }
            }
        val trustManagers =
            javax.net.ssl.TrustManagerFactory
                .getInstance(
                    javax.net.ssl.TrustManagerFactory
                        .getDefaultAlgorithm(),
                ).apply { init(keyStore) }
        return javax.net.ssl.SSLContext.getInstance(RelayTls.PROTOCOL).apply {
            init(null, trustManagers.trustManagers, null)
        }
    }
}
