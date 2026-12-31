package com.skeinlink.core.transport

import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.channels.Channel

class BoundedFrameQueue(
    capacity: Int,
) {
    private val channel = Channel<ByteArray>(capacity = capacity, onBufferOverflow = BufferOverflow.DROP_OLDEST)

    suspend fun send(frame: ByteArray) = channel.send(frame)

    suspend fun consumeEach(action: suspend (ByteArray) -> Unit) {
        for (frame in channel) {
            action(frame)
        }
    }

    fun clear() {
        while (channel.tryReceive().isSuccess) {
        }
    }

    fun close() {
        channel.close()
    }
}
