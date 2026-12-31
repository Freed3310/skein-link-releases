package com.skeinlink.features.files

import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test

class SyncFolderDocumentsTest {
    @Test
    fun `accepts a nested relative path`() {
        requireValidSyncPath("Documents/notes/today.txt")
    }

    @Test
    fun `rejects traversal and absolute paths`() {
        listOf("../secret", "folder/../secret", "/absolute", "folder//file").forEach { path ->
            assertThrows(IllegalStateException::class.java) { requireValidSyncPath(path) }
        }
    }

    @Test
    fun `conflict copy keeps extension`() {
        assertEquals(
            "report (конфликт MacBook Pro version-).pdf",
            conflictName("report.pdf", "MacBook Pro!", "version-1234"),
        )
    }
}
