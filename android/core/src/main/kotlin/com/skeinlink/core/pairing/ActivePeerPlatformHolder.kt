package com.skeinlink.core.pairing

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

object ActivePeerPlatformHolder {
    private val mutableActiveType = MutableStateFlow<DeviceType?>(null)
    val activeType: StateFlow<DeviceType?> = mutableActiveType.asStateFlow()

    val currentType: DeviceType?
        get() = mutableActiveType.value

    val currentLabel: String
        get() = (mutableActiveType.value ?: DeviceType.MAC).desktopShortLabel()

    fun set(device: DeviceInfo?) {
        mutableActiveType.value = device?.resolvedDesktopType()
    }

    fun setType(type: DeviceType?) {
        mutableActiveType.value =
            when (type) {
                DeviceType.WINDOWS -> DeviceType.WINDOWS
                DeviceType.MAC -> DeviceType.MAC
                DeviceType.ANDROID, null -> null
            }
    }
}
