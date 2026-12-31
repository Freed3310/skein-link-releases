package com.skeinlink.app

import androidx.compose.runtime.Composable
import androidx.compose.ui.unit.Dp
import com.skeinlink.core.transport.ConnectionState
import com.skeinlink.core.transport.TransportKind
import com.skeinlink.features.clipboard.history.ClipboardHistoryEntity

@Composable
internal fun HomeDashboardTabContent(
    selectedTab: HomeTab,
    bottomInset: Dp,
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
    historyEntries: List<ClipboardHistoryEntity>,
    onHistoryEntryTapped: (ClipboardHistoryEntity) -> Unit,
    onClearHistory: () -> Unit,
    onPinHistoryEntry: (ClipboardHistoryEntity) -> Unit,
    onSettingsClick: () -> Unit,
    onPanel: (HomePanel) -> Unit,
    onTransfer: (com.skeinlink.features.files.FileTransferItem) -> Unit,
    onClearFiles: () -> Unit,
) {
    when (selectedTab) {
        HomeTab.HOME ->
            HomeMainContent(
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
                onPanel,
            )
        HomeTab.CLIPBOARD ->
            HomeHistory(
                historyEntries,
                onHistoryEntryTapped,
                onClearHistory,
                onPinHistoryEntry,
                bottomInset,
                deviceName,
            )
        HomeTab.MORE -> HomeMoreOverview(deviceName, onSettingsClick, onPanel)
        HomeTab.FILES ->
            HomeFilesOverview(deviceName, transfers, actions.chooseFiles, bottomInset, onTransfer, onClearFiles)
    }
}
