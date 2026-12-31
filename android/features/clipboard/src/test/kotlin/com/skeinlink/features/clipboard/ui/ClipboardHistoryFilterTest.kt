package com.skeinlink.features.clipboard.ui

import com.skeinlink.features.clipboard.history.ClipboardHistoryContentType
import com.skeinlink.features.clipboard.history.ClipboardHistoryEntity
import com.skeinlink.features.clipboard.history.ClipboardSource
import org.junit.Assert.assertEquals
import org.junit.Test

class ClipboardHistoryFilterTest {
    private val textEntry = entry(id = "text", text = "Deployment notes")
    private val imageEntry = entry(id = "image", type = ClipboardHistoryContentType.IMAGE)

    @Test
    fun `text search ignores case and surrounding whitespace`() {
        assertEquals(
            listOf(textEntry),
            filterClipboardHistoryEntries(listOf(textEntry, imageEntry), "  NOTES ", "Image"),
        )
    }

    @Test
    fun `localized image label makes image entries searchable`() {
        assertEquals(
            listOf(imageEntry),
            filterClipboardHistoryEntries(listOf(textEntry, imageEntry), "изобр", "Изображение"),
        )
    }

    private fun entry(
        id: String,
        text: String = "",
        type: ClipboardHistoryContentType = ClipboardHistoryContentType.TEXT,
    ) = ClipboardHistoryEntity(
        id = id,
        text = text,
        contentType = type,
        imagePreview = null,
        imageFileName = null,
        imageMimeType = null,
        source = ClipboardSource.LOCAL,
        createdAt = 1L,
        originDeviceId = null,
        eventId = id,
    )
}
