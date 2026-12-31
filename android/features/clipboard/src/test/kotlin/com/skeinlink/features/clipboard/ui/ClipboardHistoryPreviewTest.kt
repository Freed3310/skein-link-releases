package com.skeinlink.features.clipboard.ui

import org.junit.Assert.assertEquals
import org.junit.Test

class ClipboardHistoryPreviewTest {
    @Test
    fun `omits a copied numbered-list marker from the preview`() {
        assertEquals("Блок истории", clipboardHistoryPreview("1. Блок истории"))
        assertEquals("Another item", clipboardHistoryPreview("12) Another item"))
    }

    @Test
    fun `does not alter text that merely begins with a number`() {
        assertEquals("1.5 is a decimal", clipboardHistoryPreview("1.5 is a decimal"))
        assertEquals("2026 roadmap", clipboardHistoryPreview("2026 roadmap"))
    }
}
