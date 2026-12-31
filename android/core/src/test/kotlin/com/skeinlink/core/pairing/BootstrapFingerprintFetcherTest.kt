package com.skeinlink.core.pairing

import com.skeinlink.core.transport.readFrame
import com.skeinlink.core.transport.writeFrame
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withContext
import org.junit.After
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.File
import java.io.IOException
import java.security.KeyStore
import java.security.SecureRandom
import java.util.concurrent.CountDownLatch
import java.util.concurrent.FutureTask
import java.util.concurrent.TimeUnit
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLHandshakeException
import javax.net.ssl.SSLServerSocket
import javax.net.ssl.SSLSocket

class BootstrapFingerprintFetcherTest {
    private val tempFolder = TemporaryFolder().apply { create() }
    private lateinit var server: SSLServerSocket
    private var acceptorThread: Thread? = null
    private lateinit var certificateFingerprint: ByteArray
    private lateinit var keyManagerFactory: KeyManagerFactory

    @Before
    fun startServer() {
        val keystoreFile = File(tempFolder.root, "server.jks")
        val password = "changeit"

        val keytool = File(System.getProperty("java.home"), "bin/keytool").absolutePath
        val process =
            ProcessBuilder(
                keytool,
                "-genkeypair",
                "-alias",
                "skeinlink-test",
                "-keyalg",
                "EC",
                "-storetype",
                "PKCS12",
                "-keystore",
                keystoreFile.absolutePath,
                "-storepass",
                password,
                "-keypass",
                password,
                "-dname",
                "CN=skeinlink-test",
                "-validity",
                "1",
            ).redirectErrorStream(true).start()
        check(process.waitFor() == 0) { "keytool failed: ${process.inputStream.bufferedReader().readText()}" }

        val keyStore =
            KeyStore.getInstance("PKCS12").apply {
                keystoreFile.inputStream().use { load(it, password.toCharArray()) }
            }
        certificateFingerprint = sha256Fingerprint(keyStore.getCertificate("skeinlink-test"))

        keyManagerFactory =
            KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm()).apply {
                init(keyStore, password.toCharArray())
            }
        val serverContext =
            SSLContext.getInstance("TLS").apply {
                init(keyManagerFactory.keyManagers, arrayOf(PinnedTrustManager(certificateFingerprint)), SecureRandom())
            }
        server = serverContext.serverSocketFactory.createServerSocket(0) as SSLServerSocket
    }

    private fun startAcceptingWithNormalHandshake() {
        acceptorThread =
            Thread {
                try {
                    while (!server.isClosed) {
                        (server.accept() as SSLSocket).use { it.startHandshake() }
                    }
                } catch (_: Exception) {
                }
            }.apply {
                isDaemon = true
                start()
            }
    }

    private fun acceptOnceThenResetAfterHandshake() {
        acceptorThread =
            Thread {
                try {
                    (server.accept() as SSLSocket).use { socket ->
                        socket.startHandshake()
                        socket.setSoLinger(true, 0)
                    }
                } catch (_: Exception) {
                }
            }.apply {
                isDaemon = true
                start()
            }
    }

    @After
    fun stopServer() {
        server.close()
        acceptorThread?.join(1_000)
    }

    @Test
    fun `fetches the fingerprint the server actually presents`() =
        runBlocking {
            startAcceptingWithNormalHandshake()
            val fetched = BootstrapFingerprintFetcher().fetchFingerprint("localhost", server.localPort)

            assertArrayEquals(certificateFingerprint, fetched)
        }

    @Test
    fun `bootstrap requests client key managers for mTLS enrollment`() =
        runBlocking {
            startAcceptingWithNormalHandshake()
            var requested = false
            val fetcher =
                BootstrapFingerprintFetcher {
                    requested = true
                    emptyArray()
                }

            fetcher.fetchFingerprint("localhost", server.localPort)

            assertTrue(requested)
        }

    @Test
    fun `PinnedTrustManager accepts a connection matching the pinned fingerprint`() =
        runBlocking {
            startAcceptingWithNormalHandshake()
            val fetched = BootstrapFingerprintFetcher().fetchFingerprint("localhost", server.localPort)

            connectWithPinnedTrust(fetched)
        }

    @Test
    fun `PinnedTrustManager rejects a connection with a different fingerprint`() {
        startAcceptingWithNormalHandshake()
        val wrongFingerprint = ByteArray(32) { 0 }

        assertThrows(SSLHandshakeException::class.java) {
            runBlocking { connectWithPinnedTrust(wrongFingerprint) }
        }
    }

    @Test
    fun `fetches the fingerprint even when the peer resets the connection right after the handshake`() =
        runBlocking {
            acceptOnceThenResetAfterHandshake()

            val fetched = BootstrapFingerprintFetcher().fetchFingerprint("localhost", server.localPort)

            assertArrayEquals(certificateFingerprint, fetched)
        }

    @Test
    fun `peer check uses mutual TLS and proves the current challenge`() {
        val challenge = ByteArray(32) { it.toByte() }
        val finished =
            servePeerCheckOnce { input, output ->
                output.writeFrame(byteArrayOf(1, 8) + "mac-0001".encodeToByteArray() + challenge)
                assertArrayEquals(byteArrayOf(2) + challenge, input.readFrame(33))
                output.writeFrame(byteArrayOf(3, 1) + challenge)
            }

        assertEquals(LanPeerCheckResult.ENROLLED, runBlocking { peerCheck().query(mac()) })
        finished.get(4, TimeUnit.SECONDS)
    }

    @Test
    fun `peer check sends no application frames to a legacy TLS listener`() {
        val finished =
            servePeerCheckOnce(advertisePeerCheck = false) { input, _ ->
                assertEquals(-1, input.read())
            }

        assertThrows(PeerCheckUnavailable::class.java) { runBlocking { peerCheck().query(mac()) } }
        finished.get(4, TimeUnit.SECONDS)
    }

    @Test
    fun `peer check closes before sending proof when the verified endpoint claims another Mac ID`() {
        val finished =
            servePeerCheckOnce { input, output ->
                output.writeFrame(byteArrayOf(1, 8) + "mac-0002".encodeToByteArray() + ByteArray(32))
                assertEquals(-1, input.read())
            }

        val error = assertThrows(IOException::class.java) { runBlocking { peerCheck().query(mac()) } }
        assertEquals("Peer check returned a different Mac ID", error.message)
        finished.get(4, TimeUnit.SECONDS)
    }

    @Test
    fun `peer check rejects a result from a different challenge`() {
        val challenge = ByteArray(32) { 1 }
        val finished =
            servePeerCheckOnce { input, output ->
                output.writeFrame(byteArrayOf(1, 8) + "mac-0001".encodeToByteArray() + challenge)
                assertArrayEquals(byteArrayOf(2) + challenge, input.readFrame(33))
                output.writeFrame(byteArrayOf(3, 1) + ByteArray(32))
            }

        val error = assertThrows(IOException::class.java) { runBlocking { peerCheck().query(mac()) } }
        assertEquals("Invalid peer-check result", error.message)
        finished.get(4, TimeUnit.SECONDS)
    }

    @Test
    fun `cancelling peer check closes the socket when Mac is silent`() {
        val ready = CountDownLatch(1)
        val finished =
            servePeerCheckOnce { input, _ ->
                ready.countDown()
                assertEquals(-1, input.read())
            }

        runBlocking {
            val query = async { peerCheck().query(mac()) }
            try {
                assertTrue(withContext(Dispatchers.IO) { ready.await(4, TimeUnit.SECONDS) })
            } finally {
                query.cancelAndJoin()
            }
        }
        finished.get(4, TimeUnit.SECONDS)
    }

    private fun peerCheck() = LanPeerCheck({ keyManagerFactory.keyManagers }, checkPort = server.localPort)

    @Test
    fun `revocation authenticates the saved Mac and sends only the scoped control frame`() {
        val challenge = ByteArray(32) { it.toByte() }
        val nonce = ByteArray(32) { (it + 32).toByte() }
        val selected = SavedMac(mac(), 1, ByteArray(32).toHexBleKey(), nonce.toHexNonce())
        val finished =
            servePeerCheckOnce { input, output ->
                output.writeFrame(byteArrayOf(1, 8) + "mac-0001".encodeToByteArray() + challenge)
                assertArrayEquals(byteArrayOf(9) + challenge + nonce, input.readFrame(65))
                output.writeFrame(byteArrayOf(10, 1) + challenge)
                assertEquals(-1, input.read())
            }
        assertTrue(runBlocking { peerCheck().revoke(selected, 4_000) })
        finished.get(4, TimeUnit.SECONDS)
    }

    private fun mac() =
        DeviceInfo(
            id = "mac-0001",
            name = "Mac",
            deviceType = DeviceType.MAC,
            host = "localhost",
            port = server.localPort,
            tlsFingerprint = certificateFingerprint.toHexFingerprint(),
            pairedAt = 1,
            lastSeen = 1,
            isReachable = true,
        )

    private fun servePeerCheckOnce(
        advertisePeerCheck: Boolean = true,
        serve: (DataInputStream, DataOutputStream) -> Unit,
    ): FutureTask<Unit> {
        server.needClientAuth = true
        server.soTimeout = 4_000
        val finished =
            FutureTask {
                (server.accept() as SSLSocket).use { socket ->
                    socket.soTimeout = 4_000
                    if (advertisePeerCheck) {
                        socket.sslParameters =
                            socket.sslParameters.apply { applicationProtocols = arrayOf(LanPeerCheckWire.ALPN) }
                    }
                    socket.startHandshake()
                    val actualFingerprint = sha256Fingerprint(socket.session.peerCertificates.first())
                    assertArrayEquals(certificateFingerprint, actualFingerprint)
                    serve(DataInputStream(socket.inputStream), DataOutputStream(socket.outputStream))
                }
            }
        acceptorThread = Thread(finished).apply { start() }
        return finished
    }

    private suspend fun connectWithPinnedTrust(expectedFingerprint: ByteArray) =
        withContext(Dispatchers.IO) {
            val sslContext =
                SSLContext.getInstance("TLS").apply {
                    init(null, arrayOf(PinnedTrustManager(expectedFingerprint)), SecureRandom())
                }
            (sslContext.socketFactory.createSocket("localhost", server.localPort) as SSLSocket).use {
                it.startHandshake()
            }
        }
}
