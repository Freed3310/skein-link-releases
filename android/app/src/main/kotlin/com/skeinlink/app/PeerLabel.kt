package com.skeinlink.app

import androidx.annotation.StringRes
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.ui.res.stringResource
import com.skeinlink.core.pairing.ActivePeerPlatformHolder
import com.skeinlink.core.pairing.DeviceType
import com.skeinlink.core.pairing.desktopShortLabel

private val peerFormattedStringResIds =
    setOf(
        R.string.connection_info_bluetooth_off_solution,
        R.string.connection_info_wifi_permission_detail,
        R.string.home_files_sent_help,
        R.string.home_settings_connection_detail,
        R.string.home_control_panel_title,
        R.string.home_tool_mirror_detail,
        R.string.home_to_use_on_mac,
        R.string.home_tool_send_detail,
        R.string.home_tool_hotspot_detail,
        R.string.settings_permission_all_files,
        R.string.settings_transport_usb_hint,
        R.string.home_media_streaming,
    )

@Composable
internal fun activePeerLabel(): String {
    val type by ActivePeerPlatformHolder.activeType.collectAsState()
    return (type ?: DeviceType.MAC).desktopShortLabel()
}

@Composable
internal fun supportsCalendarSync(): Boolean {
    val type by ActivePeerPlatformHolder.activeType.collectAsState()
    return type != DeviceType.WINDOWS
}

@Composable
internal fun peerAwareString(
    @StringRes resId: Int,
): String {
    val showCalendar = supportsCalendarSync()
    return when {
        !showCalendar && resId == R.string.home_tool_sync_detail -> stringResource(R.string.home_tool_sync_detail_pc)
        !showCalendar && resId == R.string.home_settings_sync_detail ->
            stringResource(R.string.home_settings_sync_detail_pc)
        resId in peerFormattedStringResIds -> stringResource(resId, activePeerLabel())
        else -> stringResource(resId)
    }
}
