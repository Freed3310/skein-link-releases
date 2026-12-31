package com.skeinlink.transportusb

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.launch
import java.io.OutputStream
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger

internal class IncomingMuxStreamSink(
    private val sink: OutputStream,
    scope: CoroutineScope,
    private val maxPendingBytes: Int,
    private val onTerminated: () -> Unit = {},
    private val onWriteFailure: (Throwable) -> Unit,
) {
    private val pendingBytes = AtomicInteger(0)
    private val aborted = AtomicBoolean(false)
    private val queue = Channel<ByteArray>(Channel.UNLIMITED)
    private val writer: Job =
        scope.launch(Dispatchers.IO) {
            try {
                for (payload in queue) {
                    try {
                        sink.write(payload)
                        sink.flush()
                    } finally {
                        pendingBytes.addAndGet(-payload.size)
                    }
                }
            } catch (e: CancellationException) {
                throw e
            } catch (
                @Suppress("TooGenericExceptionCaught") e: Exception,
            ) {
                if (!aborted.get()) onWriteFailure(e)
            } finally {
                runCatching { sink.close() }
                runCatching { onTerminated() }
            }
        }

    fun offer(payload: ByteArray): Boolean {
        var reserved = false
        if (payload.size <= maxPendingBytes && !aborted.get()) {
            while (!reserved) {
                val current = pendingBytes.get()
                if (current > maxPendingBytes - payload.size) break
                reserved = pendingBytes.compareAndSet(current, current + payload.size)
            }
        }
        if (!reserved) return false
        val accepted = queue.trySend(payload).isSuccess
        if (!accepted) pendingBytes.addAndGet(-payload.size)
        return accepted
    }

    fun finish() {
        queue.close()
    }

    fun abort() {
        if (!aborted.compareAndSet(false, true)) return
        queue.cancel()
        runCatching { sink.close() }
        writer.cancel()
    }
}
