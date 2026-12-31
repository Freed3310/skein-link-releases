package com.skeinlink.app

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.layout.Layout
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Constraints
import androidx.compose.ui.unit.constrainHeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.skeinlink.core.transport.ConnectionState
import com.skeinlink.core.transport.TransportKind
import com.skeinlink.design.skeinLinkHeadingInset

@Composable
internal fun HomeDeviceCard(
    deviceName: String,
    state: ConnectionState,
    transport: TransportKind?,
    batteryLevel: Int?,
    batteryCharging: Boolean?,
    disconnected: Boolean,
    onDevice: () -> Unit,
    onInfo: () -> Unit,
) {
    HomeSurface(
        radius = 20,
        bordered = false,
        transparent = true,
        onClick = onDevice,
        modifier = Modifier.fillMaxWidth(),
    ) {
        DeviceHeaderLayout {
            HomeDeviceSymbol()
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Text(
                    deviceName,
                    fontSize = 23.sp,
                    lineHeight = 29.sp,
                    fontWeight = FontWeight.SemiBold,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    HomeDot(state == ConnectionState.CONNECTED)
                    HomeNote(inset = false, text = state.details(transport), fontSize = 12)
                }
            }
            Box(Modifier.size(24.dp), contentAlignment = Alignment.Center) {
                if (disconnected) {
                    HomeIconButton(HomeIcons.Info, stringResource(R.string.connection_info_title), onInfo)
                } else {
                    HomeChevron()
                }
            }
            if (batteryLevel != null) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(4.dp),
                ) {
                    PeerBatteryIcon(batteryLevel, batteryCharging == true)
                    if (disconnected) {
                        HomeNote(
                            inset = false,
                            text = stringResource(R.string.home_last_value),
                            fontSize = 10,
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun DeviceHeaderLayout(content: @Composable () -> Unit) {
    Layout(
        modifier = Modifier.fillMaxWidth().heightIn(min = 110.dp).padding(horizontal = 14.dp, vertical = 12.dp),
        content = content,
    ) { children, constraints ->
        val loose = constraints.copy(minWidth = 0, minHeight = 0)
        val gap = 16.dp.roundToPx()
        val symbol = children[0].measure(loose)
        val details = children[1]
        val action = children[2].measure(loose)
        val start = symbol.width + gap
        val available = (constraints.maxWidth - start - gap - action.width).coerceAtLeast(0)
        val battery = children.getOrNull(3)?.measure(loose.copy(maxWidth = available))
        val inline =
            battery != null &&
                details.maxIntrinsicWidth(Constraints.Infinity) <= available - gap - battery.width
        val trailingWidth = if (inline) gap + battery.width else 0
        val actionX = constraints.maxWidth - action.width - trailingWidth
        val text = details.measure(loose.copy(maxWidth = available - trailingWidth))
        val below = if (battery != null && !inline) 6.dp.roundToPx() + battery.height else 0
        val columnHeight = text.height + below
        val contentHeight = maxOf(symbol.height, action.height, columnHeight, battery?.height ?: 0)
        val height = constraints.constrainHeight(contentHeight)
        layout(constraints.maxWidth, height) {
            val top = (height - columnHeight) / 2
            symbol.placeRelative(0, (height - symbol.height) / 2)
            text.placeRelative(start, top)
            action.placeRelative(actionX, (height - action.height) / 2)
            if (battery != null) {
                if (inline) {
                    battery.placeRelative(constraints.maxWidth - battery.width, (height - battery.height) / 2)
                } else {
                    battery.placeRelative(start, top + columnHeight - battery.height)
                }
            }
        }
    }
}

@Composable
internal fun HomeQuickActions(
    onPanel: (HomePanel) -> Unit,
    onMirror: () -> Unit,
) {
    Column(verticalArrangement = Arrangement.spacedBy(13.dp), modifier = Modifier.padding(top = 23.dp)) {
        Text(
            stringResource(R.string.home_what_next),
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            fontSize = 12.sp,
            lineHeight = 18.sp,
            fontWeight = FontWeight.SemiBold,
            modifier = Modifier.skeinLinkHeadingInset(),
        )
        Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            HomeQuickCard(
                HomeIcons.Send,
                stringResource(R.string.home_send_file),
                stringResource(R.string.home_to_mac, activePeerLabel()),
                Modifier.weight(1f),
            ) { onPanel(HomePanel.SEND) }
            HomeQuickCard(
                HomeIcons.Screen,
                stringResource(R.string.home_tile_mirror_screen),
                stringResource(R.string.home_both_directions),
                Modifier.weight(1f),
            ) { onMirror() }
        }
    }
}

@Composable
private fun HomeQuickCard(
    icon: ImageVector,
    label: String,
    detail: String,
    modifier: Modifier,
    onClick: () -> Unit,
) {
    HomeSurface(modifier.heightIn(min = 124.dp), radius = 22, onClick = onClick) {
        Column(Modifier.fillMaxWidth().padding(14.dp), verticalArrangement = Arrangement.spacedBy(5.dp)) {
            Row(Modifier.fillMaxWidth().padding(bottom = 9.dp), verticalAlignment = Alignment.CenterVertically) {
                Icon(icon, null, modifier = Modifier.size(27.dp))
                Spacer(Modifier.weight(1f))
                Icon(
                    HomeIcons.Arrow,
                    null,
                    tint = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.size(17.dp),
                )
            }
            Text(
                label,
                modifier = Modifier.heightIn(min = 34.dp),
                fontSize = 15.sp,
                fontWeight = FontWeight.SemiBold,
                lineHeight = 21.sp,
            )
            HomeNote(inset = false, text = detail, fontSize = 11)
        }
    }
}

@Composable
internal fun HomeToolsCard(
    microphoneActive: Boolean,
    onClick: () -> Unit,
) {
    HomeSurface(Modifier.fillMaxWidth().padding(top = 14.dp), radius = 20, onClick = onClick) {
        Row(
            Modifier.fillMaxWidth().heightIn(min = 67.dp).padding(horizontal = 16.dp, vertical = 12.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            Icon(HomeIcons.Tools, null, modifier = Modifier.size(20.dp))
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text(
                    stringResource(R.string.home_all_tools),
                    fontSize = 14.sp,
                    lineHeight = 18.sp,
                    fontWeight = FontWeight.SemiBold,
                )
                HomeNote(
                    inset = false,
                    text =
                        stringResource(
                            if (microphoneActive) R.string.home_mic_active else R.string.home_tools_detail,
                            activePeerLabel(),
                        ),
                    fontSize = 11,
                )
            }
            HomeChevron()
        }
    }
}

@Composable
internal fun HomeSyncCard(
    sections: HomeSections,
    connected: Boolean,
    onClick: () -> Unit,
) {
    HomeSurface(Modifier.fillMaxWidth().padding(top = 14.dp), radius = 20, onClick = onClick) {
        Row(
            Modifier.fillMaxWidth().heightIn(min = 90.dp).padding(16.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(11.dp),
        ) {
            Icon(HomeIcons.Sync, null, tint = MaterialTheme.colorScheme.onSurface, modifier = Modifier.size(22.dp))
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(5.dp)) {
                Text(
                    stringResource(R.string.home_section_sync),
                    fontSize = 14.sp,
                    lineHeight = 18.sp,
                    fontWeight = FontWeight.SemiBold,
                )
                HomeNote(
                    inset = false,
                    text =
                        if (connected) {
                            stringResource(
                                R.string.home_sync_count,
                                sections.syncItems.count { it.isOn && !it.requiresSetup },
                                sections.syncItems.size,
                            )
                        } else {
                            stringResource(R.string.home_sync_offline)
                        },
                    fontSize = 11,
                )
                Row(horizontalArrangement = Arrangement.spacedBy(7.dp)) {
                    val labels =
                        listOf(
                            R.string.home_nav_clipboard,
                            R.string.home_tile_notifications,
                            R.string.home_calendar_title,
                        )
                    sections.syncItems.forEachIndexed { index, item ->
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(4.dp),
                        ) {
                            HomeDot(item.isOn && !item.requiresSetup, 4)
                            HomeNote(inset = false, text = stringResource(labels[index]), fontSize = 10)
                        }
                    }
                }
            }
            HomeChevron()
        }
    }
}

@Composable
internal fun HomeDot(
    active: Boolean,
    size: Int = 6,
) {
    Box(
        Modifier.size(size.dp).background(
            if (active) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.outline,
            CircleShape,
        ),
    )
}

@Composable
internal fun HomeChevron() {
    Icon(
        HomeIcons.Chevron,
        null,
        tint = MaterialTheme.colorScheme.onSurfaceVariant,
        modifier = Modifier.size(16.dp),
    )
}

@Composable
internal fun HomeNote(
    text: String,
    modifier: Modifier = Modifier,
    fontSize: Int = 12,
    inset: Boolean = true,
    textAlign: TextAlign = TextAlign.Start,
) {
    Text(
        text,
        modifier = if (inset) modifier.skeinLinkHeadingInset() else modifier,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
        fontSize = fontSize.sp,
        lineHeight = (fontSize * 1.5f).sp,
        textAlign = textAlign,
    )
}

@Composable
internal fun HomeMainContent(
    deviceName: String,
    displayState: ConnectionState,
    activeTransport: TransportKind?,
    batteryLevel: Int?,
    batteryCharging: Boolean?,
    connectionState: ConnectionState,
    sections: HomeSections,
    actions: HomeNavigationActions,
    transfers: List<com.skeinlink.features.files.FileTransferItem>,
    onCancelTransfer: (String) -> Unit,
    showHotspotHint: Boolean,
    onTurnOnHotspot: () -> Unit,
    onDismissHotspotHint: () -> Unit,
    accessibilityGate: AccessibilityGateState,
    onPanel: (HomePanel) -> Unit,
) {
    HomeDeviceCard(
        deviceName,
        displayState,
        activeTransport,
        batteryLevel,
        batteryCharging,
        disconnected = connectionState != ConnectionState.CONNECTED,
        onDevice = { onPanel(HomePanel.DEVICE) },
        onInfo = { onPanel(HomePanel.CONNECTION) },
    )
    HomeQuickActions(onPanel, actions.openMirror)
    HomeToolsCard(sections.mediaItems.first().isOn) { onPanel(HomePanel.TOOLS) }
    HomeSyncCard(sections, connectionState == ConnectionState.CONNECTED) {
        onPanel(HomePanel.SYNC)
    }
    HomeActiveOperations(sections, actions, transfers, onCancelTransfer, onPanel)
    AnimatedHotspotHint(
        showHotspotHint,
        onTurnOnHotspot,
        onDismissHotspotHint,
        modifier = Modifier.padding(top = 13.dp),
    )
    if (!accessibilityGate.enabled) {
        AccessibilityAlertIfMissing(
            accessibilityGate,
            modifier = Modifier.fillMaxWidth().padding(top = 13.dp),
        )
    }
    AppUpdateBanner(Modifier.padding(top = 13.dp))
}
