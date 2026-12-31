package com.skeinlink.features.notifications

import android.annotation.SuppressLint
import android.content.Context
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.transport.ConnectionState
import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.receiveAsFlow

const val DEFAULT_NOTIFICATION_QUEUE_CAPACITY = 64

class NotificationOutbox internal constructor(
    capacity: Int = DEFAULT_NOTIFICATION_QUEUE_CAPACITY,
    private val clock: () -> Long = { System.currentTimeMillis() },
) {
    init {
        require(capacity > 0)
    }

    private val lock = Any()
    private val channel =
        Channel<Message.Notification>(
            capacity = capacity,
            onBufferOverflow = BufferOverflow.DROP_OLDEST,
        )
    private var connected = false
    private var connectedSince = Long.MAX_VALUE

    val events: Flow<Message.Notification> = channel.receiveAsFlow()

    fun onConnectionState(state: ConnectionState) {
        synchronized(lock) {
            if (state == ConnectionState.CONNECTED) {
                if (!connected) connectedSince = clock()
                connected = true
            } else {
                connected = false
                connectedSince = Long.MAX_VALUE
                drainLocked()
            }
        }
    }

    fun offer(message: Message.Notification): Boolean =
        synchronized(lock) {
            if (!connected || message.timestamp < connectedSince) return@synchronized false
            channel.trySend(message).isSuccess
        }

    private fun drainLocked() {
        while (channel.tryReceive().isSuccess) {
        }
    }

    companion object {
        @SuppressLint("StaticFieldLeak")
        @Volatile
        private var instance: NotificationOutbox? = null

        fun getInstance(
            @Suppress("UNUSED_PARAMETER") context: Context,
        ): NotificationOutbox =
            instance ?: synchronized(this) {
                instance ?: NotificationOutbox().also { instance = it }
            }

        internal fun resetForTesting() {
            instance = null
        }
    }
}
