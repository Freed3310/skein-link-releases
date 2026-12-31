package com.skeinlink.app

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.features.clipboard.ClipboardSyncSettingsStore
import kotlinx.coroutines.launch

private const val CALENDAR_ITEM_INDEX = 3

@Composable
internal fun SettingsDetailScreen(
    page: SettingsPage,
    initialTarget: SettingsSectionTarget?,
    onNotificationsClick: () -> Unit,
    modifier: Modifier = Modifier,
    connectionHeader: @Composable () -> Unit = {},
) {
    val listState = rememberLazyListState()
    val showCalendar = supportsCalendarSync()
    LaunchedEffect(page, initialTarget, showCalendar) {
        if (showCalendar && page == SettingsPage.SYNCHRONIZATION && initialTarget == SettingsSectionTarget.CALENDAR) {
            listState.scrollToItem(CALENDAR_ITEM_INDEX)
        }
    }

    LazyColumn(
        state = listState,
        modifier = modifier.fillMaxSize(),
        contentPadding = PaddingValues(top = 4.dp, bottom = 26.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        if (page == SettingsPage.CONNECTION) item(key = "device") { connectionHeader() }
        when (page) {
            SettingsPage.CONNECTION -> item(key = "transport") { TransportPrioritySection() }
            SettingsPage.SYNCHRONIZATION -> {
                item(key = "clipboard-sync") { ClipboardSyncSection() }
                item(key = "clipboard-history") { ClipboardHistoryLimitSection() }
                item(key = "notifications") { NotificationsSettingsLink(onNotificationsClick) }
                if (showCalendar) item(key = "calendar-sync") { CalendarSyncSettingsSection() }
                item(key = "media-import") { MediaImportSettingsSection() }
            }
            SettingsPage.FILES_AND_MEDIA -> {
                item(key = "file-storage") { FileStorageSection() }
                item(key = "mirror-screenshots") { MirrorScreenshotSettingsSection() }
            }
            SettingsPage.CALLS_AND_MESSAGES ->
                item(key = "personal-data") { PersonalDataSettingsSection() }
            SettingsPage.PERMISSIONS -> {
                item(key = "battery") { BatteryRestrictionWarning() }
                item(key = "permissions") { PermissionsSection() }
            }
            SettingsPage.APPEARANCE -> {
                item(key = "appearance") { AppearanceSection() }
                item(key = "language") { LanguageSection() }
            }
            SettingsPage.ABOUT -> item(key = "about") { HomeAboutSettings() }
            SettingsPage.OVERVIEW -> Unit
        }
    }
}

@Composable
private fun ClipboardSyncSection() {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val store = remember { ClipboardSyncSettingsStore.getInstance(context) }
    val enabled by store.enabled.collectAsStateWithLifecycle(initialValue = true)

    SettingsSection(stringResource(R.string.settings_clipboard_sync_section)) {
        SettingsToggleRow(
            stringResource(R.string.settings_clipboard_sync),
            enabled,
            hint = stringResource(R.string.settings_clipboard_sync_hint, activePeerLabel()),
            onCheckedChange = { checked -> scope.launch { store.setEnabled(checked) } },
        )
    }
}

@Composable
private fun NotificationsSettingsLink(onClick: () -> Unit) {
    SettingsSection(stringResource(R.string.settings_notifications_section)) {
        SettingsActionRow(
            stringResource(R.string.settings_notifications_apps),
            stringResource(R.string.settings_notifications_apps_hint, activePeerLabel()),
            onClick,
        )
    }
}
