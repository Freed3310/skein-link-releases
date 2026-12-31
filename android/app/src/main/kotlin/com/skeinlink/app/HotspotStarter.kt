package com.skeinlink.app

import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.platform.LocalContext

@Composable
internal fun rememberHotspotStarter(): () -> Unit {
    val context = LocalContext.current
    val manager = remember(context) { HotspotManager(context) }
    return remember(context, manager) {
        {
            HotspotStateHolder.set(HotspotStatus.Requesting)
            ConnectionService.reportHotspotSettingsResult(context, manager.openSettings())
        }
    }
}
