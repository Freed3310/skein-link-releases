package com.skeinlink.features.files

import org.junit.Assert.assertEquals
import org.junit.Test
import java.util.Locale

class SendFileScreenTest {
    @Test
    fun `file sizes use compact binary units`() {
        val previousLocale = Locale.getDefault()
        try {
            Locale.setDefault(Locale.US)
            assertEquals("42 B", formatFileSize(42))
            assertEquals("1.0 KB", formatFileSize(1_024))
            assertEquals("4.2 MB", formatFileSize(4_404_019))
        } finally {
            Locale.setDefault(previousLocale)
        }
    }

    @Test
    fun `effective storage path follows selected directory and folder toggle`() {
        assertEquals(
            "Downloads/Skein Link",
            effectiveStoragePath(
                FileStorageSettings(treeUri = null, displayPath = null, createSkeinLinkFolder = true),
                defaultDirectoryName = "Downloads",
                subfolderName = "Skein Link",
            ),
        )
        assertEquals(
            "Transfer",
            effectiveStoragePath(
                FileStorageSettings(
                    treeUri = "content://tree",
                    displayPath = "Transfer",
                    createSkeinLinkFolder = false,
                ),
                defaultDirectoryName = "Downloads",
                subfolderName = "Skein Link",
            ),
        )
    }
}
