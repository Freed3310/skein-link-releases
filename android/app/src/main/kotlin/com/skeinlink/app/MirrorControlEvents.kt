package com.skeinlink.app

import com.skeinlink.core.protocol.Message
import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.asSharedFlow
import java.util.UUID

internal object MirrorControlEvents {
    private val mutableOutgoing =
        MutableSharedFlow<Message>(
            extraBufferCapacity = 8,
            onBufferOverflow = BufferOverflow.DROP_OLDEST,
        )
    val outgoing = mutableOutgoing.asSharedFlow()

    fun requestMacScreen() {
        mutableOutgoing.tryEmit(
            Message.MirrorRequest(
                requestId = UUID.randomUUID().toString(),
                direction = "mac_to_android",
            ),
        )
    }

    fun requestStop(direction: String) {
        mutableOutgoing.tryEmit(
            Message.MirrorState(
                direction = direction,
                state = "stop_requested",
            ),
        )
    }
}
