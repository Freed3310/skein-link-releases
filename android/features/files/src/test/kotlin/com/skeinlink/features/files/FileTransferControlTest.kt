package com.skeinlink.features.files

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.cancel
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertFalse
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.net.HttpURLConnection
import java.net.SocketException
import java.net.URL

class FileTransferControlTest {
    @Test
    fun `a socket attached after route shutdown is closed before it can connect`() {
        val control = FileTransferControl()
        val connection =
            object : HttpURLConnection(URL("https://localhost")) {
                var closed = false

                override fun connect() = error("The obsolete route must never open")

                override fun disconnect() {
                    closed = true
                }

                override fun usingProxy() = false
            }
        control.routeCurrent = { false }
        assertThrows(SocketException::class.java) { control.attach(connection) }
        assertTrue(connection.closed)
        assertFalse(control.cancelled)
    }

    @Test
    fun `route cancellation stops byte loop without an explicit user cancel`() =
        runTest {
            val control = FileTransferControl()
            var stopped = false
            var continued = false
            val job =
                launch {
                    currentCoroutineContext().cancel()
                    try {
                        control.awaitReady()
                        continued = true
                    } catch (_: CancellationException) {
                        stopped = true
                    }
                }
            job.join()
            assertTrue(stopped)
            assertFalse(continued)
            assertFalse(control.cancelled)
        }
}
