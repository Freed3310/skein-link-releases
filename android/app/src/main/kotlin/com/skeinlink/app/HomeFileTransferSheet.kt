package com.skeinlink.app

import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.skeinlink.features.files.FileTransferDirection
import com.skeinlink.features.files.FileTransferItem
import com.skeinlink.features.files.FileTransferState
import com.skeinlink.features.files.fileTransferFailure
import com.skeinlink.features.files.fileTransferSize
import com.skeinlink.features.files.fileTransferStatus
import com.skeinlink.features.files.R as FilesR

@Composable
internal fun HomeFileTransferSheet(
    transfer: FileTransferItem,
    actions: HomeFileActions,
) {
    val available by rememberHomeFileAvailability(transfer)
    Column(
        Modifier.fillMaxWidth().padding(start = 20.dp, end = 20.dp, top = 8.dp, bottom = 18.dp),
        verticalArrangement = Arrangement.spacedBy(15.dp),
    ) {
        Column(
            Modifier.weight(1f, fill = false).fillMaxWidth().verticalScroll(rememberScrollState()),
            verticalArrangement = Arrangement.spacedBy(15.dp),
        ) {
            HomeNote(
                stringResource(R.string.home_files_peer, transfer.peerName) + " • " + fileTransferSize(transfer),
            )
            HomeFileSummary(transfer, available)
            if (transfer.state != FileTransferState.COMPLETED && transfer.state != FileTransferState.CANCELLED) {
                HomeFileTransferState(transfer, actions)
            }
        }
        if (available == true) {
            HomeFileOpenButton { actions.open(transfer) }
        }
    }
}

@Composable
private fun HomeFileSummary(
    transfer: FileTransferItem,
    available: Boolean?,
) {
    val completed = transfer.state == FileTransferState.COMPLETED
    val sent = transfer.direction == FileTransferDirection.SENT
    Column(
        Modifier.fillMaxWidth(),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        HomeFilePreview(transfer, Modifier.fillMaxWidth().height(164.dp), detail = true)
        Text(
            when {
                completed && sent -> stringResource(R.string.home_files_sent_to_mac, activePeerLabel())
                completed && available == false -> stringResource(R.string.home_files_unavailable)
                completed -> stringResource(R.string.home_files_finished)
                else -> fileTransferStatus(transfer)
            },
            fontSize = 18.sp,
            lineHeight = 25.sp,
            fontWeight = FontWeight.SemiBold,
            textAlign = TextAlign.Center,
        )
        if (completed && (sent || available != null)) {
            HomeNote(
                peerAwareString(
                    when {
                        sent -> R.string.home_files_sent_help
                        available == true -> R.string.home_files_open_help
                        else -> R.string.home_files_unavailable_help
                    },
                ),
                inset = false,
                fontSize = 12,
                modifier = Modifier.fillMaxWidth(),
                textAlign = TextAlign.Center,
            )
        }
    }
}

@Composable
private fun HomeFileOpenButton(onOpen: () -> Unit) {
    HomeSurface(Modifier.fillMaxWidth().heightIn(min = 48.dp), radius = 14, onClick = onOpen) {
        Text(
            stringResource(R.string.home_files_open),
            modifier = Modifier.fillMaxWidth().padding(14.dp),
            fontSize = 13.sp,
            lineHeight = 20.sp,
            fontWeight = FontWeight.Medium,
            textAlign = TextAlign.Center,
        )
    }
}

@Composable
private fun HomeFileTransferState(
    transfer: FileTransferItem,
    actions: HomeFileActions,
) {
    when (transfer.state) {
        FileTransferState.FAILED -> {
            Text(
                fileTransferFailure(transfer),
                color = MaterialTheme.colorScheme.error,
                fontSize = 13.sp,
                lineHeight = 20.sp,
            )
            if (transfer.sourcePath != null) {
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    HomePrimaryButton(
                        stringResource(R.string.home_files_retry),
                        { actions.resume(transfer.id) },
                        Modifier.weight(1f),
                    )
                    HomeIconButton(
                        HomeIcons.Close,
                        stringResource(FilesR.string.files_cancel),
                        { actions.cancel(transfer.id) },
                    )
                }
            }
        }
        FileTransferState.COMPLETED, FileTransferState.CANCELLED -> Unit
        else -> {
            HomeFileProgress(transfer.progress)
            HomeNote(
                stringResource(
                    FilesR.string.files_notification_progress,
                    (transfer.progress.coerceIn(0f, 1f) * 100).toInt(),
                ),
                fontSize = 12,
            )
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.Center) {
                if (transfer.state != FileTransferState.PREPARING) {
                    val paused = transfer.state == FileTransferState.PAUSED
                    HomeIconButton(
                        if (paused) HomeIcons.Play else HomeIcons.Pause,
                        stringResource(if (paused) FilesR.string.files_resume else FilesR.string.files_pause),
                        { if (paused) actions.resume(transfer.id) else actions.pause(transfer.id) },
                    )
                }
                HomeIconButton(
                    HomeIcons.Close,
                    stringResource(FilesR.string.files_cancel),
                    { actions.cancel(transfer.id) },
                )
            }
        }
    }
}

@Composable
internal fun HomeFileProgress(progress: Float) {
    val displayed by animateFloatAsState(
        progress.coerceIn(0f, 1f),
        tween(220, easing = HomeEasing),
        label = "file-progress",
    )
    LinearProgressIndicator(
        progress = { displayed },
        modifier = Modifier.fillMaxWidth().height(4.dp),
        color = MaterialTheme.colorScheme.primary,
        trackColor = MaterialTheme.colorScheme.surfaceContainerHighest,
        drawStopIndicator = {},
    )
}

@Composable
internal fun HomeSelectedTransferSheet(
    transfer: com.skeinlink.features.files.FileTransferItem?,
    actions: HomeFileActions,
    onDismiss: () -> Unit,
) {
    transfer?.let {
        HomeBottomSheet(it.fileName, onDismiss, titleMaxLines = 2) { HomeFileTransferSheet(it, actions) }
    }
}
