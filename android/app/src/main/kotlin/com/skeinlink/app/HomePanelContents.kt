package com.skeinlink.app

import android.content.res.Configuration
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.skeinlink.core.pairing.ActivePeerPlatformHolder
import com.skeinlink.core.pairing.DeviceType
import com.skeinlink.features.control.MacRemoteControlEvents
import com.skeinlink.features.control.MacRemoteControlPanel

@Composable
internal fun HomePanelContents(
    panel: HomePanel,
    deviceName: String,
    status: String,
    channel: String,
    connected: Boolean,
    bulkAvailable: Boolean,
    sections: HomeSections,
    actions: HomeNavigationActions,
    maxHeight: Dp,
    onBack: () -> Unit,
    onPanel: (HomePanel) -> Unit,
    onDismiss: () -> Unit,
    onHotspot: () -> Unit,
) {
    if (panel == HomePanel.CONTROL) {
        val verticalPadding =
            if (LocalConfiguration.current.orientation ==
                Configuration.ORIENTATION_LANDSCAPE
            ) {
                4.dp
            } else {
                20.dp
            }
        HomeMacControls(
            connected,
            Modifier.fillMaxWidth().height(maxHeight).padding(horizontal = 20.dp, vertical = verticalPadding),
        )
    } else if (panel == HomePanel.TOOLS) {
        HomeToolsPanel(
            sections,
            onPanel,
            onHotspot,
            onMirror = {
                onDismiss()
                actions.openMirror()
            },
            modifier = Modifier.fillMaxWidth().height(maxHeight).padding(start = 20.dp, end = 20.dp, top = 8.dp),
        )
    } else if (panel == HomePanel.SYNC_SETTINGS) {
        HomeSettingsPageBody(
            page = SettingsPage.SYNCHRONIZATION,
            onNotifications = { onPanel(HomePanel.NOTIFICATIONS) },
            modifier = Modifier.fillMaxWidth().height(maxHeight).padding(horizontal = 20.dp),
        )
    } else if (panel == HomePanel.NOTIFICATIONS) {
        Column(Modifier.fillMaxWidth().height(maxHeight).padding(start = 20.dp, end = 20.dp, bottom = 26.dp)) {
            HomeNotificationSettings {
                HomeSheetBack(
                    stringResource(R.string.home_section_sync),
                    onBack,
                    Modifier.padding(bottom = 12.dp),
                )
            }
        }
    } else if (panel == HomePanel.CONNECTION && !connected) {
        ConnectionInfoBody(Modifier.fillMaxWidth().heightIn(max = maxHeight).padding(20.dp))
    } else {
        HomeScrollingPanelContents(
            panel,
            deviceName,
            channel,
            status,
            connected,
            bulkAvailable,
            sections,
            actions,
            onPanel,
            onDismiss,
            Modifier.fillMaxWidth().heightIn(max = maxHeight),
        )
    }
}

@Composable
private fun HomeScrollingPanelContents(
    panel: HomePanel,
    deviceName: String,
    channel: String,
    status: String,
    connected: Boolean,
    bulkAvailable: Boolean,
    sections: HomeSections,
    actions: HomeNavigationActions,
    onPanel: (HomePanel) -> Unit,
    onDismiss: () -> Unit,
    modifier: Modifier,
) {
    key(panel) {
        val viewport = rememberHomeDropdownViewport()
        CompositionLocalProvider(LocalHomeDropdownExpanded provides viewport.onExpanded) {
            Column(
                modifier
                    .then(viewport.modifier)
                    .verticalScroll(rememberScrollState())
                    .padding(start = 20.dp, end = 20.dp, top = 8.dp, bottom = 26.dp),
                verticalArrangement = Arrangement.spacedBy(15.dp),
            ) {
                when (panel) {
                    HomePanel.DEVICE -> HomeDevicePanel(status, onPanel)
                    HomePanel.TOOLS, HomePanel.SYNC_SETTINGS, HomePanel.NOTIFICATIONS -> Unit
                    HomePanel.SYNC -> HomeSyncPanelContents(sections, connected, actions, onPanel)
                    HomePanel.SEND ->
                        HomeSendPanel(deviceName, bulkAvailable) {
                            onDismiss()
                            actions.chooseFiles()
                        }
                    HomePanel.MIC -> HomeMicrophonePanel(sections.mediaItems.first(), bulkAvailable)
                    HomePanel.CONNECTION -> HomeConnectionPanel(deviceName, channel, bulkAvailable)
                    HomePanel.CONNECTED_MACS ->
                        HomeConnectedMacsPanel(
                            stringResource(
                                if (connected) {
                                    R.string.settings_status_connected
                                } else {
                                    R.string.home_connected_mac_waiting
                                },
                            ),
                        )
                    HomePanel.CONTROL -> Unit
                }
            }
        }
    }
}

@Composable
private fun HomeSendPanel(
    deviceName: String,
    available: Boolean,
    onChoose: () -> Unit,
) {
    HomeNote(stringResource(R.string.home_send_to_device, deviceName))
    HomeFileZone(available = true, onChoose = onChoose)
    HomeNote(
        stringResource(if (available) R.string.home_send_after_choice else R.string.home_send_when_connected),
        fontSize = 12,
    )
}

@Composable
private fun HomeMicrophonePanel(
    item: HomeSyncItem,
    available: Boolean,
) {
    val peer by ActivePeerPlatformHolder.activeType.collectAsStateWithLifecycle()
    val windows = peer == DeviceType.WINDOWS
    HomeNote(
        if (windows) {
            stringResource(R.string.home_mic_windows_test)
        } else {
            stringResource(R.string.home_mic_description, activePeerLabel())
        },
    )
    HomeList {
        HomeToggleRow(
            HomeIcons.Mic,
            stringResource(R.string.home_phone_microphone),
            item.status,
            item.isOn,
            enabled = item.isOn || available,
            onToggle = item.onClick,
        )
    }
    HomeInfoBox(
        if (item.isOn && windows) {
            stringResource(R.string.home_mic_windows_level)
        } else if (item.isOn) {
            stringResource(
                R.string.home_mic_select_on_mac,
                activePeerLabel(),
            )
        } else {
            stringResource(R.string.home_mic_permission_note)
        },
    )
}

@Composable
private fun HomeMacControls(
    connected: Boolean,
    modifier: Modifier,
) {
    val granted by MacRemoteControlEvents.accessGranted.collectAsStateWithLifecycle()
    val error by MacRemoteControlEvents.accessError.collectAsStateWithLifecycle()
    MacRemoteControlPanel(
        modifier = modifier,
        available = connected,
        accessGranted = granted,
        accessError = error,
        showTitle = false,
        embedded = true,
        onProbe = MacRemoteControlEvents::probe,
        onCommand = { command ->
            MacRemoteControlEvents.send(
                action = command.action,
                modifierMask = command.modifierMask,
                deltaX = command.deltaX,
                deltaY = command.deltaY,
                text = command.text,
            )
        },
    )
}

@Composable
private fun HomeDevicePanel(
    status: String,
    onPanel: (HomePanel) -> Unit,
) {
    HomeNote(status)
    HomeList {
        HomeActionRow(
            HomeIcons.Control,
            stringResource(R.string.home_control_mac, activePeerLabel()),
            stringResource(R.string.home_control_detail),
        ) {
            onPanel(HomePanel.CONTROL)
        }
        HomeSeparator()
        HomeActionRow(
            HomeIcons.Info,
            R.string.home_connection_title,
            R.string.home_connection_detail,
        ) {
            onPanel(HomePanel.CONNECTION)
        }
        HomeSeparator()
        HomeActionRow(
            HomeIcons.Laptop,
            R.string.home_connected_macs,
            R.string.home_connected_macs_detail,
        ) {
            onPanel(HomePanel.CONNECTED_MACS)
        }
    }
}
