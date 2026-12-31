package com.skeinlink.core.transport

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.withTimeoutOrNull

class ReconnectSignal {
    private val revision = MutableStateFlow(0L)
    val requests: StateFlow<Long> = revision.asStateFlow()

    fun request() {
        revision.update { it + 1 }
    }

    suspend fun awaitChange(
        since: Long,
        timeoutMillis: Long,
    ): Boolean {
        if (revision.value != since) return true
        return withTimeoutOrNull(timeoutMillis) { revision.first { it != since } } != null
    }
}
