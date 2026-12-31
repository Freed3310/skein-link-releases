package com.skeinlink.transportcloud

import com.skeinlink.core.crypto.CloudRelayCredential
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.DataInputStream
import java.io.DataOutputStream
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

class CloudPeerRegistrationTest {
    @Test
    fun `delayed peer arrival outlives initial timeout then restores authentication timeout`() {
        val executor = Executors.newSingleThreadExecutor()
        try {
            ServerSocket(0).use { server ->
                val relay =
                    executor.submit {
                        server.accept().use { peer ->
                            val output = DataOutputStream(peer.getOutputStream())
                            output.writeBytes("SKLNK-E2")
                            output.writeLong(42)
                            output.flush()
                            DataInputStream(peer.getInputStream()).readFully(ByteArray(73))
                            Thread.sleep(250)
                            output.writeByte(1)
                            output.flush()
                        }
                    }
                Socket("127.0.0.1", server.localPort).use { socket ->
                    socket.soTimeout = 100
                    CloudPeerRegistration.register(
                        socket,
                        DataInputStream(socket.getInputStream()),
                        DataOutputStream(socket.getOutputStream()),
                    ) { CloudRelayCredential(ByteArray(32), ByteArray(32)) }
                    assertEquals(10000, socket.soTimeout)
                }
                relay.get(5, TimeUnit.SECONDS)
            }
        } finally {
            executor.shutdownNow()
        }
    }

    @Test
    fun `relay standby expiry is distinguished from an invalid acknowledgement`() {
        val hello =
            "SKLNK-E2".toByteArray() +
                java.nio.ByteBuffer
                    .allocate(8)
                    .putLong(42)
                    .array()
        val immediateClose =
            assertThrows(CloudPeerWaitExpiredException::class.java) {
                CloudRelayProtocol.register(
                    DataInputStream(java.io.ByteArrayInputStream(hello)),
                    DataOutputStream(java.io.ByteArrayOutputStream()),
                ) { CloudRelayCredential(ByteArray(32), ByteArray(32)) }
            }
        assertFalse(immediateClose.standbyExpired)
        assertTrue(CloudPeerWaitExpiredException(java.io.EOFException(), 30000).standbyExpired)
        assertTrue(CloudPeerWaitExpiredException(java.net.SocketTimeoutException(), 60000).standbyExpired)
        val rejected =
            assertThrows(java.io.IOException::class.java) {
                CloudRelayProtocol.register(
                    DataInputStream(java.io.ByteArrayInputStream(hello + byteArrayOf(0))),
                    DataOutputStream(java.io.ByteArrayOutputStream()),
                ) { CloudRelayCredential(ByteArray(32), ByteArray(32)) }
            }
        assertEquals("Relay rejected the cloud channel", rejected.message)
    }
}
