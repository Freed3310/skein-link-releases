package com.skeinlink.features.clipboard.ui

import androidx.compose.animation.core.tween
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.skeinlink.features.clipboard.R
import com.skeinlink.features.clipboard.history.ClipboardHistoryEntity
import com.skeinlink.features.clipboard.history.ClipboardSource

@Composable
fun ClipboardHistorySection(
    entries: List<ClipboardHistoryEntity>,
    onEntryTapped: (ClipboardHistoryEntity) -> Unit,
    onClearHistory: () -> Unit,
    onPinEntry: (ClipboardHistoryEntity) -> Unit,
    modifier: Modifier = Modifier,
    bottomInset: Dp = 88.dp,
    deviceNames: ClipboardDeviceNames =
        ClipboardDeviceNames("Android", com.skeinlink.core.pairing.ActivePeerPlatformHolder.currentLabel),
) {
    var query by rememberSaveable { mutableStateOf("") }
    var expandedIds by rememberSaveable { mutableStateOf(emptyList<String>()) }
    var animatingIds by remember { mutableStateOf(emptySet<String>()) }
    val toggleExpansion: (String) -> Unit = { id ->
        animatingIds = animatingIds + id
        expandedIds = if (id in expandedIds) expandedIds - id else expandedIds + id
    }
    val expansionRunning: (String, Boolean) -> Unit = { id, running ->
        animatingIds = if (running) animatingIds + id else animatingIds - id
    }
    val imageLabel = stringResource(R.string.clipboard_history_image)
    val filtered = remember(entries, query, imageLabel) { filterClipboardHistoryEntries(entries, query, imageLabel) }
    val pinned = filtered.filter { it.isPinned }
    val recent = filtered.filterNot { it.isPinned }
    val listState = rememberLazyListState()
    val thumbnails = rememberClipboardThumbnails()
    val groups = remember(pinned.size, recent.size) { clipboardRecordRanges(pinned.size, recent.size) }
    LazyColumn(
        state = listState,
        modifier = modifier.fillMaxSize().clipToBounds().clipboardGroupSurfaces(listState, groups),
        contentPadding = PaddingValues(bottom = bottomInset),
        verticalArrangement = Arrangement.spacedBy(0.dp),
    ) {
        item("header", contentType = "header") { ClipboardPageHeader(entries.any { !it.isPinned }, onClearHistory) }
        item("description", contentType = "description") { ClipboardPageDescription() }
        if (entries.isNotEmpty()) {
            item("search", contentType = "search") { ClipboardHistorySearch(query) { query = it } }
        }
        if (filtered.isEmpty()) {
            item("empty", contentType = "empty") { ClipboardEmptyState(entries.isEmpty()) { query = "" } }
        }
        clipboardRows(
            pinned,
            R.string.clipboard_history_pinned,
            deviceNames,
            expandedIds,
            animatingIds.isEmpty(),
            onEntryTapped,
            onPinEntry,
            toggleExpansion,
            expansionRunning,
            thumbnails,
        )
        clipboardRows(
            recent,
            R.string.clipboard_history_recent,
            deviceNames,
            expandedIds,
            animatingIds.isEmpty(),
            onEntryTapped,
            onPinEntry,
            toggleExpansion,
            expansionRunning,
            thumbnails,
        )
    }
}

private fun LazyListScope.clipboardRows(
    entries: List<ClipboardHistoryEntity>,
    title: Int,
    deviceNames: ClipboardDeviceNames,
    expandedIds: List<String>,
    animatePlacement: Boolean,
    onCopy: (ClipboardHistoryEntity) -> Unit,
    onPin: (ClipboardHistoryEntity) -> Unit,
    onExpand: (String) -> Unit,
    onExpansionRunning: (String, Boolean) -> Unit,
    thumbnails: ClipboardThumbnailLoader,
) {
    if (entries.isEmpty()) return
    item("group-$title", contentType = "group-heading") { ClipboardGroupHeading(title, entries.size) }
    itemsIndexed(entries, key = { _, entry -> entry.id }, contentType = { _, _ -> "record" }) { index, entry ->
        ClipboardHistoryRow(
            entry = entry,
            sourceDeviceName =
                if (entry.source == ClipboardSource.LOCAL) {
                    deviceNames.local
                } else {
                    deviceNames.remote
                },
            expanded = entry.id in expandedIds,
            first = index == 0,
            last = index == entries.lastIndex,
            onCopy = { onCopy(entry) },
            onPin = { onPin(entry) },
            onExpand = { onExpand(entry.id) },
            onExpansionRunning = { onExpansionRunning(entry.id, it) },
            thumbnails = thumbnails,
            modifier =
                Modifier.animateItem(
                    fadeInSpec = null,
                    placementSpec = if (animatePlacement) tween(300, easing = ClipboardEasing) else null,
                    fadeOutSpec = null,
                ),
        )
    }
}
