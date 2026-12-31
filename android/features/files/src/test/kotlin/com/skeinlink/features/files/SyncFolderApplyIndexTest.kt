package com.skeinlink.features.files

import android.provider.DocumentsContract
import com.skeinlink.core.protocol.Message
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.io.IOException

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class SyncFolderApplyIndexTest {
    @Test
    fun `matching batch shares listings but independently verifies names and bytes before completion`() {
        val provider = provider()
        repeat(1000) { provider.write("group/file-$it.txt", "x".repeat(32)) }
        val docs = documents(provider)
        repeat(100) { apply(docs, "group/file-$it.txt", "x".repeat(32)) }
        assertEquals(200, provider.listings)
        assertEquals(100_100, provider.listedRows)
        assertEquals(3200L, provider.readBytes)
        provider.listings = 0
        provider.listedRows = 0
        provider.readBytes = 0
        docs.applyBatch { repeat(100) { apply(docs, "group/file-$it.txt", "x".repeat(32)) } }
        assertEquals(6, provider.listings)
        assertEquals(3003, provider.listedRows)
        assertEquals(6400L, provider.readBytes)
        println(
            "POINT4_APPLY files=100 directoryFiles=1000 freshListings=200 batchListings=6 " +
                "freshRows=100100 batchRows=3003 freshReadBytes=3200 batchReadBytes=6400",
        )
    }

    @Test
    fun `changed files retain the fresh mutation path with bounded index overhead`() {
        val provider = provider()
        listOf("fresh", "batch").forEach { folder ->
            repeat(20) { provider.write("$folder/group/file-$it.txt", "old") }
        }
        val fresh =
            SyncFolderDocuments(
                provider.app,
                DocumentsContract.buildTreeDocumentUri(provider.tree.authority, "root/fresh"),
            )
        repeat(20) { apply(fresh, "group/file-$it.txt", "new", hash("old")) }
        val freshListings = provider.listings
        val freshReadBytes = provider.readBytes
        provider.listings = 0
        provider.readBytes = 0
        val batch =
            SyncFolderDocuments(
                provider.app,
                DocumentsContract.buildTreeDocumentUri(provider.tree.authority, "root/batch"),
            )
        batch.applyBatch { repeat(20) { apply(batch, "group/file-$it.txt", "new", hash("old")) } }
        assertEquals(freshListings, provider.listings)
        assertEquals(freshReadBytes, provider.readBytes)
        repeat(20) { assertEquals("new", provider.directory.resolve("batch/group/file-$it.txt").readText()) }
        println(
            "POINT4_CHANGED files=20 freshListings=$freshListings batchListings=${provider.listings} " +
                "freshReadBytes=$freshReadBytes batchReadBytes=${provider.readBytes}",
        )
    }

    @Test
    fun `directory cache eviction keeps namespace checks for earlier paths`() {
        val provider = provider()
        provider.notifying = false
        repeat(70) { provider.write("group-$it/note.txt", "same") }
        val docs = documents(provider)
        var reads = 0
        provider.beforeOpen = { id, mode ->
            if (mode == "r" && id == "root/group-69/note.txt" && ++reads == 2) {
                provider.moveKeepingId("group-0/note.txt", "elsewhere/note.txt")
            }
        }
        assertThrows(IllegalStateException::class.java) {
            docs.applyBatch { repeat(70) { apply(docs, "group-$it/note.txt", "same") } }
        }
        assertEquals("same", provider.directory.resolve("elsewhere/note.txt").readText())
    }

    @Test
    fun `silent stable id move cannot acknowledge a file at its old name`() {
        val provider = provider()
        provider.notifying = false
        provider.write("group/note.txt", "same")
        val docs = documents(provider)
        assertThrows(IllegalStateException::class.java) {
            docs.applyBatch {
                apply(docs, "group/note.txt", "same")
                provider.moveKeepingId("group/note.txt", "elsewhere/note.txt")
                apply(docs, "group/note.txt", "same")
            }
        }
        assertEquals("same", provider.directory.resolve("elsewhere/note.txt").readText())
        assertFalse(provider.directory.resolve("group/note.txt").exists())
        docs.applyBatch { apply(docs, "group/fresh.txt", "same") }
        assertEquals("same", provider.directory.resolve("group/fresh.txt").readText())
    }

    @Test
    fun `stable id move during verification hashes cannot reuse the verification namespace`() {
        val provider = provider()
        provider.notifying = false
        provider.write("group/first.txt", "same")
        provider.write("group/second.txt", "same")
        val docs = documents(provider)
        var reads = 0
        provider.beforeOpen = { id, mode ->
            if (mode == "r" && id.endsWith("/first.txt") && ++reads == 2) {
                provider.moveKeepingId("group/second.txt", "elsewhere/second.txt")
            }
        }
        assertThrows(IllegalStateException::class.java) {
            docs.applyBatch {
                apply(docs, "group/first.txt", "same")
                apply(docs, "group/second.txt", "same")
            }
        }
        assertFalse(provider.directory.resolve("group/second.txt").exists())
        assertEquals("same", provider.directory.resolve("elsewhere/second.txt").readText())
    }

    @Test
    fun `silent external edit after match fails verification and retry preserves conflict`() {
        val provider = provider()
        provider.notifying = false
        provider.write("note.txt", "incoming")
        val docs = documents(provider)
        assertThrows(IllegalStateException::class.java) {
            docs.applyBatch {
                apply(docs, "note.txt", "incoming")
                provider.write("note.txt", "local edit")
            }
        }
        assertEquals("local edit", provider.directory.resolve("note.txt").readText())
        docs.applyBatch { apply(docs, "note.txt", "incoming", accepted = false) }
        assertEquals("local edit", provider.directory.resolve("note.txt").readText())
        val conflict =
            provider.directory
                .listFiles()!!
                .single { it.name.contains("конфликт") }
        assertEquals("incoming", conflict.readText())
    }

    @Test
    fun `new file on an indexed miss is resolved fresh before replacement`() {
        val provider = provider()
        provider.notifying = false
        provider.write("group/same.txt", "same")
        val docs = documents(provider)
        docs.applyBatch {
            apply(docs, "group/same.txt", "same")
            provider.write("group/new.txt", "external")
            apply(docs, "group/new.txt", "incoming", accepted = false)
        }
        assertEquals("external", provider.directory.resolve("group/new.txt").readText())
        val conflict =
            provider.directory
                .resolve("group")
                .listFiles()!!
                .single { it.name.contains("конфликт") }
        assertEquals("incoming", conflict.readText())
    }

    @Test
    fun `deletion keeps changed local bytes and trashes matching bytes after cached reads`() {
        val provider = provider()
        provider.write("group/same.txt", "same")
        provider.write("group/delete.txt", "old")
        val docs = documents(provider)
        val deletion =
            entry("group/delete.txt", "old").copy(
                deleted = true,
                sha256 = null,
                sizeBytes = 0,
                baseSha256 = hash("old"),
            )
        docs.applyBatch {
            apply(docs, "group/same.txt", "same")
            provider.write("group/delete.txt", "external")
            assertFalse(docs.apply(deletion, null, "Mac"))
            assertTrue(docs.apply(deletion.copy(baseSha256 = hash("external")), null, "Mac"))
        }
        assertFalse(provider.directory.resolve("group/delete.txt").exists())
        val trashed =
            provider.directory
                .resolve(".Skein Link Trash")
                .walk()
                .single { it.isFile }
        assertEquals("external", trashed.readText())
    }

    @Test
    fun `conflict name collisions use one listing and keep every occupied file`() {
        val provider = provider()
        provider.write("note.txt", "local")
        val stable = contentConflictName("note.txt", hash("local"))
        provider.write(stable, "occupied-stable")
        val requested = contentConflictName("note.txt", hash("local"), hashLength = 64)
        provider.write(requested, "occupied")
        val stem = requested.removeSuffix(".txt")
        (2..100).forEach { provider.write("$stem ($it).txt", "occupied-$it") }
        val docs = documents(provider)
        docs.applyBatch { apply(docs, "note.txt", "incoming") }
        assertTrue("listings=${provider.listings}", provider.listings < 12)
        assertEquals("local", provider.directory.resolve("$stem (101).txt").readText())
        assertEquals("occupied-stable", provider.directory.resolve(stable).readText())
        assertEquals("occupied", provider.directory.resolve(requested).readText())
        assertEquals("occupied-100", provider.directory.resolve("$stem (100).txt").readText())
    }

    @Test
    fun `null listing and lost access during final verification fail closed then release the index`() {
        val provider = provider()
        provider.write("note.txt", "same")
        val docs = documents(provider)
        assertThrows(Exception::class.java) {
            docs.applyBatch {
                apply(docs, "note.txt", "same")
                provider.nullListing = true
            }
        }
        provider.nullListing = false
        assertThrows(Exception::class.java) {
            docs.applyBatch {
                apply(docs, "note.txt", "same")
                provider.beforeList = { throw SecurityException("grant revoked") }
            }
        }
        provider.beforeList = null
        docs.applyBatch { apply(docs, "note.txt", "same") }
        assertEquals("same", provider.directory.resolve("note.txt").readText())
    }

    @Test
    fun `mutation exception releases index and recovery still restores original`() {
        val provider = provider()
        provider.write("note.txt", "old")
        val docs = documents(provider)
        provider.beforeRename = { id, _ -> if (id.endsWith(".part")) throw IOException("rename rejected") }
        assertThrows(Exception::class.java) { docs.applyBatch { apply(docs, "note.txt", "new", hash("old")) } }
        assertEquals("old", provider.directory.resolve("note.txt").readText())
        provider.beforeRename = null
        docs.applyBatch { apply(docs, "note.txt", "new", hash("old")) }
        assertEquals("new", provider.directory.resolve("note.txt").readText())
    }

    private fun provider() = SyncFolderProviderFixture().apply { install() }

    private fun documents(provider: SyncFolderProviderFixture) = SyncFolderDocuments(provider.app, provider.tree)

    private fun apply(
        docs: SyncFolderDocuments,
        path: String,
        text: String,
        base: String? = null,
        accepted: Boolean = true,
    ) {
        assertEquals(accepted, docs.apply(entry(path, text).copy(baseSha256 = base), text.byteInputStream(), "Mac"))
    }

    private fun entry(
        path: String,
        text: String,
    ) = Message.SyncFolderEntry(path, text.length.toLong(), 1000, hash(text), versionId = "version-123")

    private fun hash(text: String) = text.byteInputStream().use(::sha256Hex)
}
