package com.skeinlink.features.files

import android.provider.DocumentsContract
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.io.IOException
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class SyncFolderPublicationTest {
    @Test
    fun `failed final rename restores original`() {
        val provider = provider()
        provider.beforeRename = { id, name ->
            if (id.endsWith(".part") && name == "note.txt") throw IOException("publication rejected")
        }
        assertThrows(Exception::class.java) { apply(provider) }
        assertEquals("old", provider.directory.resolve("note.txt").readText())
        assertFalse(recovery(provider).resolve("pending.json").exists())
        assertEquals(listOf("note.txt"), provider.directory.list()!!.toList())
    }

    @Test
    fun `rollback failure keeps verified original and blocks scan until restart recovery`() {
        val provider = provider()
        provider.beforeRename = { _, _ -> throw IOException("provider refuses rename") }
        assertThrows(Exception::class.java) { apply(provider) }
        assertEquals("old", recovery(provider).resolve("original.bin").readText())
        assertTrue(recovery(provider).resolve("pending.json").exists())
        assertThrows(Exception::class.java) { documents(provider).scan() }
        provider.beforeRename = null
        assertEquals(listOf("note.txt"), documents(provider).scan().map { it.relativePath })
        assertEquals("old", provider.directory.resolve("note.txt").readText())
        assertFalse(recovery(provider).resolve("pending.json").exists())
        assertTrue(apply(provider))
        assertEquals("new", provider.directory.resolve("note.txt").readText())
    }

    @Test
    fun `process stop after deletion is recovered before scanning and does not produce tombstone`() {
        val provider = provider()
        provider.afterDelete = { throw SimulatedProcessStop() }
        assertThrows(SimulatedProcessStop::class.java) { apply(provider) }
        assertFalse(provider.directory.resolve("note.txt").exists())
        provider.afterDelete = null
        assertEquals("old".byteInputStream().use(::sha256Hex), documents(provider).scan().single().sha256)
        assertEquals(listOf("note.txt"), provider.directory.list()!!.toList())
    }

    @Test
    fun `process stop after publication keeps new bytes on restart and duplicate apply`() {
        val provider = provider()
        provider.afterRename = { throw SimulatedProcessStop() }
        assertThrows(SimulatedProcessStop::class.java) { apply(provider) }
        provider.afterRename = null
        assertEquals("new".byteInputStream().use(::sha256Hex), documents(provider).scan().single().sha256)
        assertTrue(apply(provider))
        assertEquals(listOf("note.txt"), provider.directory.list()!!.toList())
        assertFalse(recovery(provider).resolve("original.bin").exists())
    }

    @Test
    fun `provider error after successful rename preserves new target`() {
        val provider = provider()
        provider.stableDocumentIds = true
        provider.afterRename = { throw IOException("reply lost after rename") }
        assertThrows(Exception::class.java) { apply(provider) }
        assertEquals("new", provider.directory.resolve("note.txt").readText())
        assertEquals(listOf("note.txt"), provider.directory.list()!!.toList())
    }

    @Test
    fun `restore write failure retains original until provider is writable again`() {
        val provider = provider()
        provider.beforeRename = { id, _ -> if (id.endsWith(".part")) throw IOException("publication rejected") }
        provider.beforeOpen = { id, mode -> if (mode != "r" && id.endsWith(".restore")) throw IOException("ENOSPC") }
        assertThrows(Exception::class.java) { apply(provider) }
        assertEquals("old", recovery(provider).resolve("original.bin").readText())
        assertThrows(Exception::class.java) { documents(provider).scan() }
        provider.beforeOpen = null
        assertEquals(listOf("note.txt"), documents(provider).scan().map { it.relativePath })
        assertEquals("old", provider.directory.resolve("note.txt").readText())
    }

    @Test
    fun `restore create failure and selecting another tree do not discard recovery`() {
        val provider = provider()
        provider.beforeRename = { id, _ -> if (id.endsWith(".part")) throw IOException("publication rejected") }
        provider.beforeCreate = { name -> if (name.endsWith(".restore")) throw IOException("no restore access") }
        assertThrows(Exception::class.java) { apply(provider) }
        assertThrows(Exception::class.java) { documents(provider).scan() }
        provider.write("other/safe.txt", "other folder")
        val other = DocumentsContract.buildTreeDocumentUri(provider.tree.authority, "root/other")
        assertEquals(listOf("safe.txt"), SyncFolderDocuments(provider.app, other).scan().map { it.relativePath })
        assertEquals("old", recovery(provider).resolve("original.bin").readText())
        provider.beforeCreate = null
        documents(provider).scan()
        assertEquals("old", provider.directory.resolve("note.txt").readText())
    }

    @Test
    fun `recovery does not overwrite an external version and retains original`() {
        val provider = provider()
        provider.beforeRename = { _, name ->
            if (name == "note.txt") {
                provider.write("note.txt", "external")
                throw IOException("external change during publication")
            }
        }
        assertThrows(Exception::class.java) { apply(provider) }
        assertThrows(Exception::class.java) { documents(provider).scan() }
        assertEquals("external", provider.directory.resolve("note.txt").readText())
        assertEquals("old", recovery(provider).resolve("original.bin").readText())
    }

    @Test
    fun `staging write and private backup failures leave original intact`() {
        val provider = provider()
        provider.beforeOpen = { _, mode -> if (mode != "r") throw IOException("ENOSPC") }
        assertThrows(Exception::class.java) { apply(provider) }
        assertEquals("old", provider.directory.resolve("note.txt").readText())
        provider.beforeOpen = null
        recovery(provider).resolve("original.tmp").mkdirs()
        assertThrows(Exception::class.java) { apply(provider) }
        assertEquals("old", provider.directory.resolve("note.txt").readText())
        assertFalse(recovery(provider).resolve("pending.json").exists())
    }

    @Test
    fun `journal commit failure never permits removal of original`() {
        val provider = provider()
        var reads = 0
        var originalWasDeleted = false
        provider.beforeOpen = { id, mode ->
            if (id == "root/note.txt" && mode == "r" && ++reads == 2) {
                recovery(provider).resolve("pending.json/occupied").apply {
                    parentFile!!.mkdirs()
                    writeText("prevent journal rename")
                }
            }
        }
        provider.afterDelete = { if (!provider.directory.resolve("note.txt").exists()) originalWasDeleted = true }
        assertThrows(Exception::class.java) { apply(provider) }
        assertEquals("old", provider.directory.resolve("note.txt").readText())
        assertFalse(originalWasDeleted)
    }

    @Test
    fun `conflict keeps both versions and reuses the losing copy across retries`() {
        val provider = provider()
        provider.stableDocumentIds = true
        provider.write("note.txt", "local edit")
        assertFalse(apply(provider))
        assertFalse(apply(provider))
        assertEquals("local edit", provider.directory.resolve("note.txt").readText())
        val conflicts = provider.directory.listFiles()!!.filter { it.name.contains("конфликт") }
        assertEquals(1, conflicts.size)
        assertEquals("new", conflicts.single().readText())
    }

    @Test
    fun `failed package leaves baseline and batch unconfirmed and can be retried after restart`() {
        val provider = provider()
        SyncFolderSettingsStore.getInstance(provider.app).selectDirectory(provider.tree)
        val file = provider.app.cacheDir.resolve("incoming.skeinsync")
        ZipOutputStream(file.outputStream()).use { zip ->
            zip.putNextEntry(ZipEntry("manifest.cbor"))
            zip.write(MessageCodec.encode(Message.SyncFolderBatch("batch-1", "mac", 1000, listOf(entry()))))
            zip.closeEntry()
            zip.putNextEntry(ZipEntry("payload/0"))
            zip.write("new".toByteArray())
            zip.closeEntry()
        }
        provider.beforeRename = { _, _ -> throw IOException("provider refuses rename") }
        val baseline = provider.app.filesDir.resolve("sync-folder/baseline.cbor")
        assertThrows(
            Exception::class.java,
        ) { runBlocking { SyncFolderManager(provider.app).applyPackage(file, "Mac") } }
        assertFalse(baseline.exists())
        assertTrue(
            provider.app
                .getSharedPreferences("sync_folder_ledger", 0)
                .all
                .isEmpty(),
        )
        provider.beforeRename = null
        runBlocking {
            assertTrue(SyncFolderManager(provider.app).applyPackage(file, "Mac"))
            assertTrue(SyncFolderManager(provider.app).applyPackage(file, "Mac"))
        }
        assertTrue(baseline.exists())
        assertEquals("new", provider.directory.resolve("note.txt").readText())
        assertEquals(
            setOf("batch-1"),
            provider.app.getSharedPreferences("sync_folder_ledger", 0).getStringSet("applied_batches", null),
        )
    }

    private fun provider() =
        SyncFolderProviderFixture().apply {
            install()
            notifying = false
            write("note.txt", "old")
        }

    private fun documents(provider: SyncFolderProviderFixture) = SyncFolderDocuments(provider.app, provider.tree)

    private fun recovery(provider: SyncFolderProviderFixture) =
        provider.app.filesDir.resolve(
            "sync-folder-recovery/${provider.tree.toString().byteInputStream().use(::sha256Hex)}",
        )

    private fun entry() =
        Message.SyncFolderEntry(
            "note.txt",
            3,
            1000,
            "new".byteInputStream().use(::sha256Hex),
            "old".byteInputStream().use(::sha256Hex),
            "version-1",
        )

    private fun apply(provider: SyncFolderProviderFixture) =
        documents(provider).apply(
            entry(),
            "new".byteInputStream(),
            "Mac",
        )

    private class SimulatedProcessStop : Error("Simulated process stop without exception cleanup")
}
