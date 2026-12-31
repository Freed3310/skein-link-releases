package com.skeinlink.app

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import com.skeinlink.features.files.FileTransferItem
import com.skeinlink.features.files.FileTransferState

@Composable
internal fun HomeActiveOperations(
    sections: HomeSections,
    actions: HomeNavigationActions,
    transfers: List<FileTransferItem>,
    onCancelTransfer: (String) -> Unit,
    onPanel: (HomePanel) -> Unit,
) {
    val microphone = sections.mediaItems.first()
    if (microphone.isOn) {
        HomeSurface(Modifier.fillMaxWidth().padding(top = 13.dp)) {
            Column {
                HomeActionRow(
                    HomeIcons.Mic,
                    R.string.home_phone_microphone,
                    stringResource(R.string.home_mic_active, activePeerLabel()),
                ) { onPanel(HomePanel.MIC) }
                TextButton(microphone.onClick, modifier = Modifier.fillMaxWidth()) {
                    Text(stringResource(R.string.home_stop_microphone))
                }
            }
        }
    }
    if (sections.quickActions.any { it.active }) {
        HomeSurface(Modifier.fillMaxWidth().padding(top = 13.dp)) {
            Column {
                HomeActionRow(
                    HomeIcons.Screen,
                    R.string.home_tile_mirror_screen,
                    R.string.home_mirror_active,
                ) {
                    actions.openMirror()
                }
                TextButton(actions.stopMirror, modifier = Modifier.fillMaxWidth()) {
                    Text(stringResource(R.string.home_stop_mirror))
                }
            }
        }
    }
    val activeTransfers =
        transfers.filter {
            it.state == FileTransferState.IN_PROGRESS || it.state == FileTransferState.PREPARING
        }
    activeTransfers.forEach { transfer ->
        HomeSurface(Modifier.fillMaxWidth().padding(top = 13.dp)) {
            Column(Modifier.padding(15.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text(stringResource(R.string.home_transfer_progress, (transfer.progress * 100).toInt()))
                HomeNote(transfer.fileName, fontSize = 12, inset = false)
                LinearProgressIndicator(
                    progress = { transfer.progress.coerceIn(0f, 1f) },
                    modifier = Modifier.fillMaxWidth(),
                )
                TextButton({ onCancelTransfer(transfer.id) }, modifier = Modifier.fillMaxWidth()) {
                    Text(stringResource(R.string.home_cancel_operation))
                }
            }
        }
    }
}
