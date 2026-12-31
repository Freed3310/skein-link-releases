package com.skeinlink.core.transport

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow

object PeerBatteryHolder {
    private val _current = MutableStateFlow<Int?>(null)
    val current: StateFlow<Int?> = _current
    private val _charging = MutableStateFlow<Boolean?>(null)
    val charging: StateFlow<Boolean?> = _charging

    fun set(
        level: Int?,
        isCharging: Boolean? = null,
    ) {
        _current.value = level?.takeIf { it in 0..100 }
        _charging.value = isCharging.takeIf { _current.value != null }
    }
}
