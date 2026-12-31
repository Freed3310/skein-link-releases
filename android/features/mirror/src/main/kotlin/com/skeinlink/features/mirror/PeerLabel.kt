package com.skeinlink.features.mirror

import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import com.skeinlink.core.pairing.ActivePeerPlatformHolder
import com.skeinlink.core.pairing.DeviceType
import com.skeinlink.core.pairing.desktopShortLabel

@Composable
internal fun activePeerLabel(): String {
    val type by ActivePeerPlatformHolder.activeType.collectAsState()
    return (type ?: DeviceType.MAC).desktopShortLabel()
}
