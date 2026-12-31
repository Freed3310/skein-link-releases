package com.skeinlink.app

import android.text.format.DateUtils
import android.text.format.Formatter
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.skeinlink.design.SkeinLinkPageDescription
import com.skeinlink.design.SkeinLinkPageHeader
import com.skeinlink.features.files.FileTransferItem
import com.skeinlink.features.files.FileTransferState
import com.skeinlink.features.files.fileTransferStatus
import com.skeinlink.features.files.isUnfinished
import com.skeinlink.features.files.R as FilesR

@Composable
internal fun HomeFilesOverview(
    deviceName: String,
    transfers: List<FileTransferItem>,
    onSend: () -> Unit,
    bottomInset: Dp,
    onTransfer: (FileTransferItem) -> Unit,
    onClear: () -> Unit,
) {
    LazyColumn(
        Modifier.fillMaxSize(),
        contentPadding = PaddingValues(bottom = bottomInset),
    ) {
        item(key = "files_heading") {
            HomeFilesHeader(transfers.any { !it.state.isUnfinished }, onClear)
            SkeinLinkPageDescription(stringResource(R.string.home_files_intro, activePeerLabel()))
        }
        item(key = "files_picker") {
            HomeFileZone(
                available = true,
                onChoose = onSend,
                compactButton = true,
                title = stringResource(R.string.home_files_to_device, deviceName),
                help = stringResource(R.string.home_files_types),
            )
        }
        item(key = "files_recent_title") {
            HomeFilesQueueStorage(transfers)
            HomeNote(
                stringResource(R.string.home_files_recent),
                modifier = Modifier.padding(top = 23.dp, bottom = 13.dp),
                fontSize = 12,
            )
        }
        if (transfers.isEmpty()) {
            item(key = "files_empty") { HomeFilesEmpty() }
        }
        itemsIndexed(transfers, key = { _, transfer -> transfer.id }) { index, transfer ->
            HomeFileTransferRow(
                transfer,
                first = index == 0,
                last = index == transfers.lastIndex,
                modifier =
                    Modifier.animateItem(
                        fadeInSpec = null,
                        fadeOutSpec = null,
                        placementSpec = tween(300, easing = HomeEasing),
                    ),
            ) { onTransfer(transfer) }
        }
    }
}

@Composable
private fun HomeFilesHeader(
    canClear: Boolean,
    onClear: () -> Unit,
) {
    SkeinLinkPageHeader(stringResource(R.string.home_nav_files)) {
        HomeSurface(
            modifier = Modifier.heightIn(min = 48.dp).alpha(if (canClear) 1f else 0.4f),
            radius = 12,
            bordered = false,
            transparent = true,
            onClick = if (canClear) onClear else null,
            contentAlignment = Alignment.Center,
        ) {
            Text(
                stringResource(R.string.home_files_clear),
                Modifier.padding(horizontal = 10.dp, vertical = 15.dp),
                fontSize = 11.sp,
                lineHeight = 18.sp,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}

@Composable
private fun HomeFilesQueueStorage(transfers: List<FileTransferItem>) {
    val queuedBytes = transfers.filter { it.sourcePath != null }.sumOf { it.sizeBytes }
    if (queuedBytes > 0) {
        HomeNote(
            stringResource(
                FilesR.string.files_queue_storage,
                Formatter.formatShortFileSize(LocalContext.current, queuedBytes),
            ),
            modifier = Modifier.padding(top = 16.dp),
            fontSize = 12,
        )
    }
}

@Composable
private fun HomeFilesEmpty() {
    HomeSurface(Modifier.fillMaxWidth()) {
        Column(
            Modifier.fillMaxWidth().padding(24.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            Icon(HomeIcons.Folder, null, Modifier.size(32.dp))
            Text(stringResource(FilesR.string.files_empty_recent), fontSize = 16.sp, lineHeight = 22.sp)
            HomeNote(stringResource(FilesR.string.files_empty_recent_detail), fontSize = 12, inset = false)
        }
    }
}

@Composable
private fun HomeFileTransferRow(
    transfer: FileTransferItem,
    first: Boolean,
    last: Boolean,
    modifier: Modifier,
    onClick: () -> Unit,
) {
    val shape =
        RoundedCornerShape(
            topStart = if (first) 18.dp else 0.dp,
            topEnd = if (first) 18.dp else 0.dp,
            bottomStart = if (last) 18.dp else 0.dp,
            bottomEnd = if (last) 18.dp else 0.dp,
        )
    val colors = MaterialTheme.colorScheme
    HomeSurface(
        modifier =
            modifier
                .fillMaxWidth()
                .clip(shape)
                .background(colors.surfaceContainer)
                .border(0.5.dp, colors.outlineVariant, shape),
        radius = 0,
        transparent = true,
        bordered = false,
        onClick = onClick,
    ) {
        Row(
            Modifier.fillMaxWidth().heightIn(min = 74.dp).padding(horizontal = 16.dp, vertical = 14.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(13.dp),
        ) {
            HomeFilePreview(transfer, Modifier.size(44.dp))
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text(
                    transfer.fileName,
                    fontSize = 14.sp,
                    lineHeight = 20.sp,
                    fontWeight = FontWeight.SemiBold,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                val time =
                    DateUtils.getRelativeTimeSpanString(
                        transfer.timestamp,
                        System.currentTimeMillis(),
                        DateUtils.MINUTE_IN_MILLIS,
                    )
                Text(
                    "${fileTransferStatus(transfer)} · $time",
                    fontSize = 12.sp,
                    lineHeight = 18.sp,
                    color = colors.onSurfaceVariant,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                if (transfer.state == FileTransferState.IN_PROGRESS || transfer.state == FileTransferState.PAUSED) {
                    HomeFileProgress(transfer.progress)
                }
            }
            HomeChevron()
        }
    }
}

internal fun homeFileIcon(transfer: FileTransferItem) =
    if (transfer.mimeType.startsWith("image/")) HomeIcons.Photo else HomeIcons.File
