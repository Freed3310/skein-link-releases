package com.skeinlink.features.files

import android.content.Context
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config
import java.io.File

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class FileTransferHistoryClearTest {
    @Test
    fun `clear persists live transfers and removes only owned terminal copies`() {
        val context: Context = RuntimeEnvironment.getApplication()
        val history = FileTransferHistoryStore(context)
        val original = context.cacheDir.resolve("original.txt").apply { writeText("original") }
        val sources = mutableMapOf<String, File>()
        val previews = mutableMapOf<String, File>()
        FileTransferState.entries.forEach { state ->
            val id = state.name
            val source =
                context.filesDir.resolve("file-transfer-sources/$id/source").apply {
                    parentFile!!.mkdirs()
                    writeText(id)
                }
            val preview =
                context.filesDir.resolve("file-transfer-previews/$id.jpg").apply {
                    parentFile!!.mkdirs()
                    writeText(id)
                }
            sources[id] = source
            previews[id] = preview
            history.start(item(id, state, original, source, preview))
        }
        history.clearFinished()
        val live =
            FileTransferState.entries
                .filter { it.isUnfinished }
                .map { it.name }
                .toSet()
        assertEquals(
            live,
            history.items.value
                .map { it.id }
                .toSet(),
        )
        assertEquals(
            live,
            FileTransferHistoryStore(context)
                .items.value
                .map { it.id }
                .toSet(),
        )
        for ((id, file) in sources) assertEquals(id, id in live, file.exists())
        for ((id, file) in previews) assertEquals(id, id in live, file.exists())
        assertEquals("original", original.readText())
        history.complete("COMPLETED")
        history.fail("FAILED", "late")
        assertEquals(
            live,
            history.items.value
                .map { it.id }
                .toSet(),
        )
        history.complete("WAITING")
        assertTrue(history.items.value.any { it.id == "WAITING" && it.state == FileTransferState.COMPLETED })
    }

    @Test
    fun `received downloads and paths outside owned directories are never deleted`() {
        val context: Context = RuntimeEnvironment.getApplication()
        val history = FileTransferHistoryStore(context)
        val saved = context.cacheDir.resolve("saved-photo.jpg").apply { writeText("saved") }
        history.start(
            FileTransferItem(
                "received",
                saved.name,
                "image/jpeg",
                5,
                FileTransferDirection.RECEIVED,
                "Mac",
                1f,
                FileTransferState.COMPLETED,
                1L,
                localUri = saved.toURI().toString(),
                sourcePath = saved.path,
                previewPath = saved.path,
            ),
        )
        history.clearFinished()
        assertTrue(history.items.value.isEmpty())
        assertTrue(FileTransferHistoryStore(context).items.value.isEmpty())
        assertTrue(saved.exists())
        assertFalse(saved.parentFile == context.filesDir.resolve("file-transfer-sources"))
    }

    private fun item(
        id: String,
        state: FileTransferState,
        original: File,
        source: File,
        preview: File,
    ) = FileTransferItem(
        id,
        "original.txt",
        "text/plain",
        8,
        FileTransferDirection.SENT,
        "Mac",
        0f,
        state,
        1L,
        localUri = original.toURI().toString(),
        sourcePath = source.path,
        previewPath = preview.path,
        peerId = "mac",
    )
}
