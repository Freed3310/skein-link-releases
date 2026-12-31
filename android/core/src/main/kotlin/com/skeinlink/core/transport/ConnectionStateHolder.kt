package com.skeinlink.core.transport

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow

object ConnectionStateHolder {
    private val _current = MutableStateFlow(ConnectionState.DISCONNECTED)
    val current: StateFlow<ConnectionState> = _current

    fun set(state: ConnectionState) {
        _current.value = state
    }
}
