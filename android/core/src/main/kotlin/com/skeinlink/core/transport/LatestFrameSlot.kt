package com.skeinlink.core.transport

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.filterNotNull

class LatestFrameSlot {
    private val slot = MutableStateFlow<ByteArray?>(null)

    fun offer(frame: ByteArray) {
        slot.value = frame
    }

    suspend fun consumeEach(action: suspend (ByteArray) -> Unit) {
        slot.filterNotNull().collect { frame ->
            action(frame)
            slot.compareAndSet(frame, null)
        }
    }
}
