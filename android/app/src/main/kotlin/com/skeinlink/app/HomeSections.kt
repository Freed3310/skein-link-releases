package com.skeinlink.app

import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.outlined.List
import androidx.compose.material.icons.automirrored.outlined.Send
import androidx.compose.material.icons.outlined.DateRange
import androidx.compose.material.icons.outlined.Mic
import androidx.compose.material.icons.outlined.Notifications
import androidx.compose.material.icons.outlined.PlayArrow
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.res.stringResource

data class HomeQuickAction(
    val icon: ImageVector,
    val label: String,
    val active: Boolean = false,
    val enabled: Boolean = true,
    val onClick: () -> Unit,
)

enum class HomeSyncControl {
    TOGGLE,
    NAVIGATION,
    STATUS,
}

data class HomeSyncItem(
    val icon: ImageVector,
    val label: String,
    val status: String,
    val control: HomeSyncControl,
    val isOn: Boolean = false,
    val requiresSetup: Boolean = false,
    val onClick: () -> Unit,
)

data class HomeSections(
    val quickActions: List<HomeQuickAction>,
    val syncItems: List<HomeSyncItem>,
    val mediaItems: List<HomeSyncItem>,
)

@Composable
fun rememberHomeSections(
    onSendFilesClick: () -> Unit,
    onMirrorScreenClick: () -> Unit,
    mirrorActive: Boolean,
    clipboardSyncEnabled: Boolean,
    onClipboardSyncToggle: () -> Unit,
    notificationsEnabled: Boolean,
    notificationAccessGranted: Boolean,
    onNotificationsClick: () -> Unit,
    calendarSyncEnabled: Boolean,
    onCalendarClick: () -> Unit,
    microphoneEnabled: Boolean,
    microphoneStatus: String,
    onMicrophoneToggle: () -> Unit,
): HomeSections =
    HomeSections(
        quickActions = homeQuickActions(onSendFilesClick, onMirrorScreenClick, mirrorActive),
        syncItems =
            homeSyncItems(
                clipboardSyncEnabled,
                onClipboardSyncToggle,
                notificationsEnabled,
                notificationAccessGranted,
                onNotificationsClick,
                calendarSyncEnabled,
                onCalendarClick,
            ),
        mediaItems =
            homeMediaItems(
                microphoneEnabled,
                microphoneStatus,
                onMicrophoneToggle,
            ),
    )

@Composable
private fun homeQuickActions(
    onSendFilesClick: () -> Unit,
    onMirrorScreenClick: () -> Unit,
    mirrorActive: Boolean,
): List<HomeQuickAction> =
    listOf(
        HomeQuickAction(
            icon = Icons.AutoMirrored.Outlined.Send,
            label = stringResource(R.string.home_tile_send_file),
            onClick = onSendFilesClick,
        ),
        HomeQuickAction(
            icon = Icons.Outlined.PlayArrow,
            label =
                stringResource(
                    if (mirrorActive) R.string.home_mirror_stop_action else R.string.home_mirror_action,
                ),
            active = mirrorActive,
            onClick = onMirrorScreenClick,
        ),
    )

@Composable
private fun homeSyncItems(
    clipboardSyncEnabled: Boolean,
    onClipboardSyncToggle: () -> Unit,
    notificationsEnabled: Boolean,
    notificationAccessGranted: Boolean,
    onNotificationsClick: () -> Unit,
    calendarSyncEnabled: Boolean,
    onCalendarClick: () -> Unit,
): List<HomeSyncItem> =
    listOfNotNull(
        HomeSyncItem(
            icon = Icons.AutoMirrored.Outlined.List,
            label = stringResource(R.string.home_sync_clipboard),
            status = stringResource(R.string.home_clipboard_automatic),
            control = HomeSyncControl.TOGGLE,
            isOn = clipboardSyncEnabled,
            onClick = onClipboardSyncToggle,
        ),
        HomeSyncItem(
            icon = Icons.Outlined.Notifications,
            label = stringResource(R.string.home_tile_notifications),
            status =
                stringResource(
                    when {
                        !notificationAccessGranted -> R.string.home_requires_setup
                        notificationsEnabled -> R.string.status_on
                        else -> R.string.status_off
                    },
                ),
            control = HomeSyncControl.NAVIGATION,
            isOn = notificationsEnabled,
            requiresSetup = !notificationAccessGranted,
            onClick = onNotificationsClick,
        ),
        if (supportsCalendarSync()) {
            HomeSyncItem(
                icon = Icons.Outlined.DateRange,
                label = stringResource(R.string.settings_permission_calendar),
                status =
                    stringResource(
                        if (calendarSyncEnabled) R.string.home_calendar_on else R.string.home_calendar_off,
                    ),
                control = HomeSyncControl.NAVIGATION,
                isOn = calendarSyncEnabled,
                onClick = onCalendarClick,
            )
        } else {
            null
        },
    )

@Composable
private fun homeMediaItems(
    microphoneEnabled: Boolean,
    microphoneStatus: String,
    onMicrophoneToggle: () -> Unit,
): List<HomeSyncItem> =
    listOf(
        HomeSyncItem(
            icon = Icons.Outlined.Mic,
            label = stringResource(R.string.home_android_microphone_as_mac_microphone, activePeerLabel()),
            status = microphoneStatus,
            control = HomeSyncControl.TOGGLE,
            isOn = microphoneEnabled,
            onClick = onMicrophoneToggle,
        ),
    )
