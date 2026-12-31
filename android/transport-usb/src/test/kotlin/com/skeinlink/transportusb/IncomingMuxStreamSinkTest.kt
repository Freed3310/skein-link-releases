package com.skeinlink.transportusb

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.IOException
import java.io.OutputStream
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

class IncomingMuxStreamSinkTest {
    @Test
    fun `a stalled consumer cannot block the mux caller and overflow is bounded`() {
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val output = BlockingOutputStream()
        val sink = IncomingMuxStreamSink(output, scope, maxPendingBytes = 8) { }
        try {
            assertTrue(sink.offer(ByteArray(4)))
            assertTrue(output.writeStarted.await(2, TimeUnit.SECONDS))
            assertTrue(sink.offer(ByteArray(4)))

            val started = System.nanoTime()
            assertFalse(sink.offer(byteArrayOf(1)))
            val elapsedMillis = TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - started)
            assertTrue("offer должен возвращаться сразу, заняло ${elapsedMillis}ms", elapsedMillis < 100)
        } finally {
            sink.abort()
            scope.cancel()
        }
    }

    @Test
    fun `writer failure is reported instead of disappearing`() {
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val failed = CountDownLatch(1)
        val sink =
            IncomingMuxStreamSink(
                sink =
                    object : OutputStream() {
                        override fun write(b: Int) = throw IOException("closed consumer")
                    },
                scope = scope,
                maxPendingBytes = 8,
                onWriteFailure = { failed.countDown() },
            )
        try {
            assertTrue(sink.offer(byteArrayOf(1)))
            assertTrue(failed.await(2, TimeUnit.SECONDS))
        } finally {
            sink.abort()
            scope.cancel()
        }
    }

    @Test
    fun `a remotely finished stalled sink remains abortable by session teardown`() {
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val output = BlockingOutputStream()
        val terminated = CountDownLatch(1)
        val sink =
            IncomingMuxStreamSink(
                sink = output,
                scope = scope,
                maxPendingBytes = 8,
                onTerminated = { terminated.countDown() },
                onWriteFailure = {},
            )
        try {
            assertTrue(sink.offer(ByteArray(4)))
            assertTrue(output.writeStarted.await(2, TimeUnit.SECONDS))

            sink.finish()
            sink.abort()

            assertTrue(terminated.await(2, TimeUnit.SECONDS))
        } finally {
            sink.abort()
            scope.cancel()
        }
    }

    private class BlockingOutputStream : OutputStream() {
        val writeStarted = CountDownLatch(1)
        private val closed = CountDownLatch(1)

        override fun write(b: Int) {
            writeStarted.countDown()
            closed.await()
        }

        override fun close() {
            closed.countDown()
        }
    }
}
