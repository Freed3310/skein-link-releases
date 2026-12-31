package com.skeinlink.features.clipboard.ui

import com.skeinlink.features.clipboard.history.ClipboardHistoryContentType
import com.skeinlink.features.clipboard.history.ClipboardHistoryEntity

internal fun filterClipboardHistoryEntries(
    entries: List<ClipboardHistoryEntity>,
    query: String,
    imageLabel: String,
): List<ClipboardHistoryEntity> {
    val normalized = query.trim()
    if (normalized.isEmpty()) return entries
    return entries.filter { entry ->
        entry.text.contains(normalized, ignoreCase = true) ||
            (
                entry.contentType == ClipboardHistoryContentType.IMAGE &&
                    imageLabel.contains(normalized, ignoreCase = true)
            )
    }
}
