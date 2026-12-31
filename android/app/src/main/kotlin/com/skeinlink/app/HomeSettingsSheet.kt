package com.skeinlink.app

import androidx.activity.compose.BackHandler
import androidx.compose.animation.Crossfade
import androidx.compose.animation.animateContentSize
import androidx.compose.animation.core.tween
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.transport.ConnectionStateHolder

private data class HomeSettingsCategory(
    val page: SettingsPage,
    val icon: ImageVector,
    val title: Int,
    val detail: Int,
)

private val homeSettingsCategories =
    listOf(
        HomeSettingsCategory(
            SettingsPage.CONNECTION,
            HomeIcons.Wifi,
            R.string.home_settings_connection_title,
            R.string.home_settings_connection_detail,
        ),
        HomeSettingsCategory(
            SettingsPage.SYNCHRONIZATION,
            HomeIcons.Sync,
            R.string.settings_category_sync,
            R.string.home_settings_sync_detail,
        ),
        HomeSettingsCategory(
            SettingsPage.FILES_AND_MEDIA,
            HomeIcons.Folder,
            R.string.settings_category_files,
            R.string.home_settings_files_detail,
        ),
        HomeSettingsCategory(
            SettingsPage.CALLS_AND_MESSAGES,
            HomeIcons.Call,
            R.string.settings_category_calls,
            R.string.home_settings_calls_detail,
        ),
        HomeSettingsCategory(
            SettingsPage.PERMISSIONS,
            HomeIcons.Settings,
            R.string.settings_category_permissions,
            R.string.home_settings_permissions_detail,
        ),
        HomeSettingsCategory(
            SettingsPage.APPEARANCE,
            HomeIcons.Sun,
            R.string.home_settings_appearance,
            R.string.home_settings_appearance_detail,
        ),
        HomeSettingsCategory(
            SettingsPage.ABOUT,
            HomeIcons.Info,
            R.string.settings_category_about,
            R.string.home_settings_about_detail,
        ),
    )

@Composable
internal fun HomeSettingsSheet(
    device: DeviceInfo,
    page: SettingsPage,
    onPage: (SettingsPage) -> Unit,
    onDismiss: () -> Unit,
    onUnpair: () -> Unit,
    initialNotificationsOpen: Boolean = false,
    initialTarget: SettingsSectionTarget? = null,
) {
    val permissions = page == SettingsPage.PERMISSIONS
    var notificationsOpen by rememberSaveable(permissions) { mutableStateOf(initialNotificationsOpen && !permissions) }
    val title =
        if (notificationsOpen) {
            R.string.home_settings_notifications_title
        } else {
            homeSettingsCategories
                .firstOrNull {
                    it.page ==
                        page
                }?.title
                ?: R.string.settings_title
        }
    val height = LocalConfiguration.current.screenHeightDp.dp * 0.73f
    HomeBottomSheet(stringResource(title), onDismiss) {
        BackHandler(enabled = notificationsOpen || page != SettingsPage.OVERVIEW) {
            if (notificationsOpen) {
                notificationsOpen = false
            } else if (initialTarget.returnsToHomeOnBack()) {
                onDismiss()
            } else {
                onPage(SettingsPage.OVERVIEW)
            }
        }
        Crossfade(
            targetState = page to notificationsOpen,
            animationSpec = tween(240, easing = HomeEasing),
            modifier =
                Modifier
                    .fillMaxWidth()
                    .then(settingsSheetViewport(page, notificationsOpen, height))
                    .padding(start = 20.dp, end = 20.dp, top = 8.dp),
            label = "home-settings-category",
        ) { (current, notifications) ->
            if (notifications) {
                HomeNotificationSettings {
                    HomeSheetBack(
                        stringResource(R.string.settings_category_sync),
                        { notificationsOpen = false },
                        Modifier.padding(bottom = 12.dp),
                    )
                }
            } else if (current == SettingsPage.OVERVIEW) {
                HomeSettingsOverview(onPage)
            } else {
                HomeSettingsDetail(device, current, onPage, onUnpair, initialTarget, onDismiss) {
                    notificationsOpen =
                        true
                }
            }
        }
    }
}

@Composable
private fun settingsSheetViewport(
    page: SettingsPage,
    notificationsOpen: Boolean,
    height: Dp,
): Modifier =
    if (page == SettingsPage.CONNECTION && !notificationsOpen) {
        Modifier.homePanelViewportHeight(height, followsKeyboard = true)
    } else {
        Modifier
            .animateContentSize(animationSpec = tween(240, easing = HomeEasing))
            .then(
                if (page == SettingsPage.ABOUT && !notificationsOpen) {
                    Modifier.heightIn(max = height)
                } else {
                    Modifier.height(height)
                },
            )
    }

@Composable
private fun HomeSettingsOverview(onPage: (SettingsPage) -> Unit) {
    var query by rememberSaveable { mutableStateOf("") }
    val focus = LocalFocusManager.current
    val keyboard = LocalSoftwareKeyboardController.current
    Column(
        Modifier.pointerInput(focus, keyboard) {
            detectTapGestures {
                focus.clearFocus()
                keyboard?.hide()
            }
        },
        verticalArrangement = Arrangement.spacedBy(15.dp),
    ) {
        HomeNote(stringResource(R.string.home_settings_description))
        HomePanelSearch(query, stringResource(R.string.home_find_settings)) { query = it }
        Column(Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(bottom = 26.dp)) {
            HomeSettingsResults(query) {
                focus.clearFocus()
                keyboard?.hide()
                onPage(it)
            }
        }
    }
}

@Composable
private fun HomeSettingsResults(
    query: String,
    onPage: (SettingsPage) -> Unit,
) {
    val filtered =
        homeSettingsCategories.filter {
            (stringResource(it.title) + " " + peerAwareString(it.detail)).contains(query.trim(), ignoreCase = true)
        }
    if (filtered.isEmpty()) {
        HomeNote(stringResource(R.string.home_no_settings))
    } else {
        HomeList {
            filtered.forEachIndexed { index, category ->
                if (index > 0) HomeSeparator()
                HomeActionRow(
                    category.icon,
                    stringResource(category.title),
                    peerAwareString(category.detail),
                ) { onPage(category.page) }
            }
        }
    }
}

@Composable
private fun HomeSettingsDetail(
    device: DeviceInfo,
    page: SettingsPage,
    onPage: (SettingsPage) -> Unit,
    onUnpair: () -> Unit,
    initialTarget: SettingsSectionTarget?,
    onDismiss: () -> Unit,
    onNotifications: () -> Unit,
) {
    val connection by ConnectionStateHolder.current.collectAsStateWithLifecycle()
    Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
        val direct = initialTarget.returnsToHomeOnBack()
        HomeSheetBack(
            stringResource(if (direct) R.string.home_nav_home else R.string.home_all_settings),
            { if (direct) onDismiss() else onPage(SettingsPage.OVERVIEW) },
        )
        if (page == SettingsPage.ABOUT) {
            HomeAboutSettings(Modifier.weight(1f, fill = false).verticalScroll(rememberScrollState()))
        } else {
            HomeSettingsPageBody(
                page = page,
                onNotifications = onNotifications,
                modifier = Modifier.weight(1f),
                connectionHeader = { DeviceCard(device, connection, onUnpair) },
                initialTarget = initialTarget,
            )
        }
    }
}
