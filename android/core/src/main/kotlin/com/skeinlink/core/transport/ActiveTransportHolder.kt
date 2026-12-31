package com.skeinlink.core.transport

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow

object ActiveTransportHolder {
    private val _current = MutableStateFlow<Transport?>(null)
    val current: StateFlow<Transport?> = _current

    fun set(transport: Transport?) {
        _current.value = transport
    }
}
