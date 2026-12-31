package com.skeinlink.app

import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.features.notifications.OneTimeCodeOutbox

@Composable
internal fun HomeSyncPanelContents(
    sections: HomeSections,
    connected: Boolean,
    actions: HomeNavigationActions,
    onPanel: (HomePanel) -> Unit,
) {
    HomeNote(stringResource(R.string.home_sync_description))
    if (!connected) HomeNote(stringResource(R.string.home_sync_offline))
    CalendarHomeSyncRows {
        val clipboard = sections.syncItems[0]
        HomeToggleRow(
            HomeIcons.Clipboard,
            stringResource(R.string.home_clipboard_title),
            stringResource(R.string.home_clipboard_detail),
            clipboard.isOn,
            onToggle = clipboard.onClick,
        )
        HomeSeparator()
        OneTimeCodeToggleRow()
        HomeSeparator()
        val notifications = sections.syncItems[1]
        HomeToggleRow(
            HomeIcons.Bell,
            notifications.label,
            if (notifications.requiresSetup) {
                notifications.status
            } else {
                stringResource(
                    R.string.home_notifications_detail,
                    activePeerLabel(),
                )
            },
            notifications.isOn,
            onToggle = {
                if (notifications.requiresSetup) {
                    onPanel(HomePanel.NOTIFICATIONS)
                } else {
                    actions.toggleNotifications()
                }
            },
        )
    }
    HomePrimaryButton(
        label = stringResource(R.string.home_all_sync_settings),
        onClick = { onPanel(HomePanel.SYNC_SETTINGS) },
        modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
    )
    TextButton(
        onClick = { onPanel(HomePanel.NOTIFICATIONS) },
        modifier = Modifier.fillMaxWidth().heightIn(min = 48.dp),
    ) { Text(stringResource(R.string.home_choose_notification_apps)) }
    HomeInfoBox(stringResource(R.string.home_sync_history_note))
}

@Composable
private fun OneTimeCodeToggleRow() {
    val context = LocalContext.current
    val codes = remember(context) { OneTimeCodeOutbox.getInstance(context) }
    val enabled by codes.enabled.collectAsStateWithLifecycle()
    HomeToggleRow(
        HomeIcons.OneTimeCode,
        stringResource(R.string.home_one_time_code_title),
        stringResource(R.string.home_one_time_code_detail, activePeerLabel()),
        enabled,
        onToggle = { codes.setEnabled(!codes.enabled.value) },
    )
}
