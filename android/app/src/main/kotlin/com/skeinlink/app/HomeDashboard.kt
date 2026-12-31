package com.skeinlink.app

import androidx.activity.compose.BackHandler
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Bolt
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.skeinlink.core.transport.ConnectionState
import com.skeinlink.core.transport.TransportKind
import com.skeinlink.core.transport.carriesBulkPayload
import com.skeinlink.features.clipboard.history.ClipboardHistoryEntity
import com.skeinlink.features.clipboard.ui.ClipboardDeviceNames
import com.skeinlink.features.clipboard.ui.ClipboardHistorySection
import kotlinx.coroutines.delay

private const val DISPLAY_CONNECTING_GRACE_MS = 8_000L

@Composable
internal fun HomeDashboard(
    deviceName: String,
    connectionState: ConnectionState,
    activeTransport: TransportKind?,
    batteryLevel: Int?,
    batteryCharging: Boolean?,
    sections: HomeSections,
    accessibilityGate: AccessibilityGateState,
    historyEntries: List<ClipboardHistoryEntity>,
    onSettingsClick: () -> Unit,
    settingsOpen: Boolean,
    settingsContent: @Composable () -> Unit,
    onHistoryEntryTapped: (ClipboardHistoryEntity) -> Unit,
    onClearHistory: () -> Unit,
    onPinHistoryEntry: (ClipboardHistoryEntity) -> Unit,
    showHotspotHint: Boolean,
    onTurnOnHotspot: () -> Unit,
    onDismissHotspotHint: () -> Unit,
    actions: HomeNavigationActions,
    transfers: List<com.skeinlink.features.files.FileTransferItem>,
    onCancelTransfer: (String) -> Unit,
    fileActions: HomeFileActions,
    tab: HomeTab,
    onTabSelected: (HomeTab) -> Unit,
    macListRequest: Int = 0,
) {
    val displayState = rememberConnectionDisplayState(connectionState)
    var panelStack by rememberHomePanelStack(macListRequest)
    val panel = panelStack.lastOrNull()
    BackHandler(tab != HomeTab.HOME && panel == null && !settingsOpen) { onTabSelected(HomeTab.HOME) }
    var transferId by rememberSaveable { mutableStateOf<String?>(null) }
    val selectedTransfer = transfers.firstOrNull { it.id == transferId }
    HomeDesignTheme {
        HomeDashboardFrame(
            selected = tab,
            blurred = panel != null || selectedTransfer != null || settingsOpen,
            onSelect = onTabSelected,
            onSettings = onSettingsClick,
        ) { selectedTab, bottomInset ->
            HomeDashboardTabContent(
                selectedTab,
                bottomInset,
                deviceName,
                displayState,
                activeTransport,
                batteryLevel,
                batteryCharging,
                connectionState,
                sections,
                actions,
                transfers,
                onCancelTransfer,
                showHotspotHint,
                onTurnOnHotspot,
                onDismissHotspotHint,
                accessibilityGate,
                historyEntries,
                onHistoryEntryTapped,
                onClearHistory,
                onPinHistoryEntry,
                onSettingsClick,
                onPanel = { panelStack = arrayListOf(it) },
                onTransfer = { transferId = it.id },
                onClearFiles = fileActions.clear,
            )
        }
        if (settingsOpen) settingsContent()
        HomeSelectedTransferSheet(selectedTransfer, fileActions) { transferId = null }
        HomeDashboardPanel(
            panelStack,
            deviceName,
            displayState.details(activeTransport) +
                (batteryLevel?.let { " • " + stringResource(R.string.home_battery_level, it) } ?: ""),
            connectionState,
            activeTransport,
            sections,
            actions,
            onPanel = { panelStack = homeChildStack(panelStack, it) },
            onBack = { panelStack = ArrayList(panelStack.dropLast(1)) },
            onDismiss = { panelStack = arrayListOf() },
            onHotspot = onTurnOnHotspot,
        )
    }
}

@Composable
private fun HomeDashboardPanel(
    panelStack: List<HomePanel>,
    deviceName: String,
    status: String,
    connectionState: ConnectionState,
    activeTransport: TransportKind?,
    sections: HomeSections,
    actions: HomeNavigationActions,
    onPanel: (HomePanel) -> Unit,
    onBack: () -> Unit,
    onDismiss: () -> Unit,
    onHotspot: () -> Unit,
) {
    panelStack.lastOrNull()?.let { current ->
        HomeBottomSheet(
            title = homePanelTitle(current, deviceName),
            onDismiss = onDismiss,
        ) {
            androidx.activity.compose.BackHandler(enabled = panelStack.size > 1, onBack = onBack)
            val maxHeight = LocalConfiguration.current.screenHeightDp.dp * 0.73f
            AnimatedContent(
                targetState = panelStack,
                transitionSpec = {
                    (
                        fadeIn(tween(180, easing = HomeEasing)) togetherWith
                            fadeOut(tween(120, easing = HomeEasing))
                    ).using(
                        homePanelSizeTransform(initialState, targetState),
                    )
                },
                label = "home-panel-route",
            ) { routeStack ->
                val route = routeStack.last()
                val parent = routeStack.dropLast(1).lastOrNull()
                Column(
                    modifier = Modifier.homePanelViewportHeight(maxHeight, route == HomePanel.CONTROL),
                    verticalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    if (parent != null && route != HomePanel.NOTIFICATIONS && !homeControlKeyboardLandscape(route)) {
                        HomeSheetBack(
                            title = homeParentTitle(parent),
                            onBack = onBack,
                            modifier = Modifier.padding(start = 20.dp, end = 20.dp, top = 8.dp),
                        )
                    }
                    BoxWithConstraints(Modifier.weight(1f, fill = false)) {
                        HomePanelContents(
                            panel = route,
                            deviceName = deviceName,
                            status = status,
                            channel = activeTransport?.displayName ?: "",
                            connected = connectionState == ConnectionState.CONNECTED,
                            bulkAvailable =
                                connectionState == ConnectionState.CONNECTED &&
                                    activeTransport?.carriesBulkPayload == true,
                            sections = sections,
                            actions = actions,
                            maxHeight = this.maxHeight,
                            onBack = onBack,
                            onPanel = onPanel,
                            onDismiss = onDismiss,
                            onHotspot = onHotspot,
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun homeParentTitle(parent: HomePanel): String =
    when (parent) {
        HomePanel.TOOLS -> stringResource(R.string.home_all_tools)
        HomePanel.DEVICE -> stringResource(R.string.home_your_mac, activePeerLabel())
        else -> stringResource(R.string.home_section_sync)
    }

@Composable
private fun homePanelTitle(
    panel: HomePanel,
    deviceName: String,
): String =
    if (panel == HomePanel.DEVICE) {
        deviceName
    } else {
        when (panel) {
            HomePanel.CONTROL -> stringResource(R.string.home_control_panel_title, activePeerLabel())
            HomePanel.DEVICE -> stringResource(R.string.home_control_mac, activePeerLabel())
            HomePanel.TOOLS -> stringResource(R.string.home_tools_title)
            HomePanel.SYNC -> stringResource(R.string.home_section_sync)
            HomePanel.SYNC_SETTINGS -> stringResource(R.string.home_section_sync)
            HomePanel.NOTIFICATIONS -> stringResource(R.string.home_settings_notifications_title)
            HomePanel.SEND -> stringResource(R.string.home_send_file)
            HomePanel.MIC -> stringResource(R.string.home_phone_microphone)
            HomePanel.CONNECTION -> stringResource(R.string.home_connection_title)
            HomePanel.CONNECTED_MACS -> stringResource(R.string.home_connected_macs)
        }
    }

@Composable
private fun rememberConnectionDisplayState(connectionState: ConnectionState): ConnectionState {
    val connected = connectionState == ConnectionState.CONNECTED
    var displayState by remember {
        mutableStateOf(if (connected) ConnectionState.CONNECTED else ConnectionState.CONNECTING)
    }
    LaunchedEffect(connected) {
        if (connected) {
            displayState = ConnectionState.CONNECTED
        } else {
            displayState = ConnectionState.CONNECTING
            delay(DISPLAY_CONNECTING_GRACE_MS)
            displayState = ConnectionState.DISCONNECTED
        }
    }
    return displayState
}

@Composable
internal fun HomeDeviceSymbol() {
    Box(
        modifier =
            Modifier
                .size(62.dp)
                .background(
                    MaterialTheme.colorScheme.surfaceContainer,
                    androidx.compose.foundation.shape
                        .RoundedCornerShape(21.dp),
                ).border(
                    1.dp,
                    MaterialTheme.colorScheme.outlineVariant,
                    androidx.compose.foundation.shape
                        .RoundedCornerShape(21.dp),
                ),
        contentAlignment = Alignment.Center,
    ) {
        Icon(HomeIcons.Laptop, null, modifier = Modifier.size(36.dp))
    }
}

@Composable
internal fun PeerBatteryIcon(
    level: Int,
    charging: Boolean,
) {
    val description =
        if (charging) {
            stringResource(R.string.home_battery_charging, level)
        } else {
            stringResource(R.string.home_battery_level, level)
        }
    val color = MaterialTheme.colorScheme.onSurfaceVariant
    val darkTheme = MaterialTheme.colorScheme.surface.luminance() < 0.5f
    val fillColor = if (charging && darkTheme) color.copy(alpha = 0.55f) else color
    Row(
        modifier = Modifier.semantics { contentDescription = description },
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(4.dp),
    ) {
        Box(modifier = Modifier.size(width = 22.dp, height = 13.dp), contentAlignment = Alignment.Center) {
            Canvas(modifier = Modifier.fillMaxSize()) {
                val scaleX = size.width / 480f
                val scaleY = size.height / 256f
                val stroke = 32f * minOf(scaleX, scaleY)
                drawRoundRect(
                    color = color,
                    topLeft = Offset(16f * scaleX, 16f * scaleY),
                    size = Size(400f * scaleX, 224f * scaleY),
                    cornerRadius = CornerRadius(45.7f * scaleX, 45.7f * scaleY),
                    style = Stroke(width = stroke),
                )
                val displayedLevel = if (charging) 100 else level.coerceIn(0, 100)
                val fillWidth = 324.63f * scaleX * (displayedLevel / 100f)
                if (fillWidth > 0f) {
                    drawRoundRect(
                        color = fillColor,
                        topLeft = Offset(53.69f * scaleX, 54.93f * scaleY),
                        size = Size(fillWidth, 146.14f * scaleY),
                        cornerRadius = CornerRadius(20f * scaleX, 20f * scaleY),
                    )
                }
                drawLine(
                    color = color,
                    start = Offset(464f * scaleX, 90.67f * scaleY),
                    end = Offset(464f * scaleX, 165.33f * scaleY),
                    strokeWidth = stroke,
                    cap = StrokeCap.Round,
                )
            }
            if (charging) {
                Icon(
                    imageVector = Icons.Filled.Bolt,
                    contentDescription = null,
                    modifier = Modifier.size(10.dp),
                    tint = if (darkTheme) MaterialTheme.colorScheme.onSurface else MaterialTheme.colorScheme.surface,
                )
            }
        }
        Text("$level%", fontSize = 10.sp, lineHeight = 15.sp, color = color)
    }
}

@Composable
internal fun ConnectionState.details(activeTransport: TransportKind?): String {
    val state =
        stringResource(
            when (this) {
                ConnectionState.CONNECTED -> R.string.settings_status_connected
                ConnectionState.CONNECTING -> R.string.settings_status_connecting
                ConnectionState.DISCONNECTED -> R.string.settings_status_disconnected
            },
        )
    if (this != ConnectionState.CONNECTED) return state
    return buildString {
        append(state)
        activeTransport?.let {
            val transport = it.displayName
            append(" • $transport")
        }
    }
}

internal val TransportKind.displayName: String
    get() =
        when (this) {
            TransportKind.LAN -> "INTERNET"
            TransportKind.BLE -> "BLE"
            TransportKind.USB -> "USB"
            TransportKind.CLOUD -> "INTERNET"
        }

internal fun TransportKind?.transportLabel(): String = this?.displayName ?: "–"

@Composable
internal fun HomeHistory(
    entries: List<ClipboardHistoryEntity>,
    onCopy: (ClipboardHistoryEntity) -> Unit,
    onClear: () -> Unit,
    onPin: (ClipboardHistoryEntity) -> Unit,
    bottomInset: Dp,
    remoteDeviceName: String,
) {
    val context = LocalContext.current
    val localDeviceName = remember(context) { androidDeviceName(context) }
    ClipboardHistorySection(
        entries,
        onCopy,
        onClear,
        onPin,
        modifier = Modifier.fillMaxSize(),
        bottomInset = bottomInset,
        deviceNames = ClipboardDeviceNames(localDeviceName, remoteDeviceName),
    )
}
