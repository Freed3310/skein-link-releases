package com.skeinlink.app

import androidx.compose.foundation.Image
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.core.graphics.drawable.toBitmap
import com.skeinlink.design.skeinLinkHeadingInset
import com.skeinlink.features.notifications.InstalledApp
import com.skeinlink.features.notifications.NotificationSettingsContent
import com.skeinlink.features.notifications.NotificationSettingsPresentation
import com.skeinlink.features.notifications.R as NotificationsR

@Composable
internal fun HomeNotificationSettings(leadingContent: @Composable () -> Unit = {}) {
    Column {
        leadingContent()
        NotificationSettingsContent { state -> HomeNotificationSettingsBody(state, Modifier.weight(1f)) }
    }
}

@Composable
private fun HomeNotificationSettingsBody(
    state: NotificationSettingsPresentation,
    modifier: Modifier,
) {
    var query by rememberSaveable { mutableStateOf("") }
    val focus = LocalFocusManager.current
    val keyboard = LocalSoftwareKeyboardController.current
    val filtered = state.apps.filter { it.label.contains(query.trim(), ignoreCase = true) }
    LazyColumn(
        modifier.pointerInput(focus, keyboard) {
            detectTapGestures {
                focus.clearFocus()
                keyboard?.hide()
            }
        },
        contentPadding = PaddingValues(bottom = 26.dp),
    ) {
        item {
            HomeNote(
                stringResource(NotificationsR.string.notifications_live_only_explanation, activePeerLabel()),
                Modifier.padding(bottom = 15.dp),
            )
        }
        item {
            HomeNotificationToggle(state)
            Spacer(Modifier.size(15.dp))
        }
        item {
            HomePanelSearch(query, stringResource(R.string.home_find_notification_app)) { query = it }
            Spacer(Modifier.size(15.dp))
        }
        item {
            Text(
                stringResource(NotificationsR.string.notifications_apps_title),
                modifier = Modifier.skeinLinkHeadingInset().padding(bottom = 15.dp),
                style = MaterialTheme.typography.labelMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        if (filtered.isEmpty()) {
            item { HomeNote(stringResource(R.string.home_no_notification_apps)) }
        } else {
            itemsIndexed(filtered, key = { _, app -> app.packageName }) { index, app ->
                HomeNotificationAppRow(app, index, filtered.lastIndex, state)
            }
        }
    }
}

@Composable
private fun HomeNotificationToggle(state: NotificationSettingsPresentation) {
    SettingsSection(stringResource(NotificationsR.string.notifications_title)) {
        if (!state.accessGranted) {
            SettingsTextAction(
                stringResource(NotificationsR.string.notifications_open_access_settings),
                state.onOpenSettings,
            )
            HomeSeparator()
        }
        SettingsToggleRow(
            stringResource(NotificationsR.string.notifications_mirroring_enabled, activePeerLabel()),
            state.mirroringEnabled,
            state.onMirroringChanged,
            enabled = state.accessGranted,
        )
        if (state.apps.isNotEmpty()) {
            HomeSeparator()
            SettingsToggleRow(
                stringResource(R.string.notifications_all_apps),
                state.apps.all { it.packageName !in state.disabledPackages },
                state.onAllAppsChanged,
            )
        }
    }
}

@Composable
private fun HomeNotificationAppRow(
    app: InstalledApp,
    index: Int,
    lastIndex: Int,
    state: NotificationSettingsPresentation,
) {
    val shape =
        RoundedCornerShape(
            topStart = if (index == 0) 18.dp else 0.dp,
            topEnd = if (index == 0) 18.dp else 0.dp,
            bottomStart = if (index == lastIndex) 18.dp else 0.dp,
            bottomEnd = if (index == lastIndex) 18.dp else 0.dp,
        )
    HomeSurface(Modifier.fillMaxWidth().clip(shape), radius = 0, bordered = false) {
        androidx.compose.foundation.layout.Column {
            if (index > 0) HomeSeparator()
            SettingsToggleRow(
                app.label,
                app.packageName !in state.disabledPackages,
                onCheckedChange = { allowed -> state.onPackageAllowed(app.packageName, allowed) },
                leading = { HomeNotificationAppIcon(app) },
            )
        }
    }
}

@Composable
private fun HomeNotificationAppIcon(app: InstalledApp) {
    val bitmap = remember(app.icon) { app.icon?.toBitmap(width = 72, height = 72)?.asImageBitmap() }
    if (bitmap != null) {
        Image(
            bitmap,
            null,
            Modifier.size(32.dp).clip(
                androidx.compose.foundation.shape
                    .RoundedCornerShape(8.dp),
            ),
        )
    } else {
        Text(app.label.take(1).uppercase(), modifier = Modifier.size(32.dp).padding(6.dp))
    }
}
