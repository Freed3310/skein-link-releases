package com.skeinlink.features.notifications

import android.annotation.SuppressLint
import android.content.Context
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.transport.ConnectionState
import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.receiveAsFlow
import java.util.UUID

const val ONE_TIME_CODE_TTL_MS = 3 * 60 * 1_000L
private const val DEFAULT_ONE_TIME_CODE_QUEUE_CAPACITY = 8

class OneTimeCodeOutbox internal constructor(
    capacity: Int = DEFAULT_ONE_TIME_CODE_QUEUE_CAPACITY,
    private val clock: () -> Long = System::currentTimeMillis,
    private val requestId: () -> String = { UUID.randomUUID().toString() },
    initiallyEnabled: Boolean = false,
    private val persistEnabled: (Boolean) -> Unit = {},
) {
    init {
        require(capacity > 0)
    }

    private val lock = Any()
    private val channel =
        Channel<Message.OneTimeCode>(
            capacity = capacity,
            onBufferOverflow = BufferOverflow.DROP_OLDEST,
        )
    private val recentCodes = LinkedHashMap<String, Message.OneTimeCode>()
    private var connected = false
    private val enabledState = MutableStateFlow(initiallyEnabled)
    val enabled = enabledState.asStateFlow()

    fun setEnabled(enabled: Boolean) {
        synchronized(lock) {
            if (enabledState.value == enabled) return
            persistEnabled(enabled)
            enabledState.value = enabled
            if (!enabled) clearPending()
        }
    }

    fun canSend(event: Message.OneTimeCode): Boolean =
        synchronized(lock) {
            enabledState.value && connected && event.expiresAt > clock() && recentCodes[event.code] == event
        }

    val events: Flow<Message.OneTimeCode> = channel.receiveAsFlow()

    fun onConnectionState(state: ConnectionState) {
        synchronized(lock) {
            connected = state == ConnectionState.CONNECTED
            if (!connected) clearPending()
        }
    }

    private fun clearPending() {
        recentCodes.clear()
        while (channel.tryReceive().isSuccess) {
        }
    }

    fun offer(code: String): Boolean =
        synchronized(lock) {
            if (!enabledState.value || !connected || !OneTimeCodeExtractor.isValidCode(code)) return@synchronized false
            val now = clock()
            recentCodes.entries.removeAll { it.value.expiresAt <= now }
            if (code in recentCodes) return@synchronized false

            val event = Message.OneTimeCode(code, requestId(), now, now + ONE_TIME_CODE_TTL_MS)
            val accepted = channel.trySend(event).isSuccess
            if (accepted) recentCodes[code] = event
            accepted
        }

    companion object {
        @SuppressLint("StaticFieldLeak")
        @Volatile
        private var instance: OneTimeCodeOutbox? = null

        fun getInstance(context: Context): OneTimeCodeOutbox =
            instance ?: synchronized(this) {
                instance ?: create(context.applicationContext).also { instance = it }
            }

        private fun create(context: Context): OneTimeCodeOutbox {
            val preferences = context.getSharedPreferences("one_time_code", Context.MODE_PRIVATE)
            return OneTimeCodeOutbox(
                initiallyEnabled = preferences.getBoolean("enabled", false),
                persistEnabled = { preferences.edit().putBoolean("enabled", it).apply() },
            )
        }

        internal fun resetForTesting() {
            instance = null
        }
    }
}
