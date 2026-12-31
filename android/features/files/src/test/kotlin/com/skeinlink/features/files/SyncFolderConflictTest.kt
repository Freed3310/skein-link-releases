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

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class SyncFolderConflictTest {
    @Test
    fun `simultaneous versions select the same primary and preserve one losing version across replay`() {
        val provider = provider()
        provider.write("left/note.txt", "offline Mac version")
        provider.write("right/note.txt", "offline Android version")
        val left = documents(provider, "left")
        val right = documents(provider, "right")
        val mac = entry("offline Mac version")
        val android = entry("offline Android version")
        assertFalse(right.apply(mac, "offline Mac version".byteInputStream(), "Mac"))
        assertTrue(left.apply(android, "offline Android version".byteInputStream(), "Android"))
        assertEquals(files(provider, "left"), files(provider, "right"))
        assertEquals(2, files(provider, "left").size)
        assertEquals("offline Android version", files(provider, "left")["note.txt"])
        assertEquals(setOf("offline Mac version", "offline Android version"), files(provider, "left").values.toSet())
        assertFalse(right.apply(mac.copy(versionId = "another"), "offline Mac version".byteInputStream(), "Mac"))
        assertTrue(left.apply(android, "offline Android version".byteInputStream(), "Android"))
        assertEquals(files(provider, "left"), files(provider, "right"))
        assertEquals(2, files(provider, "right").size)
    }

    @Test
    fun `occupied content name is retained and repeated conflict reuses the verified fallback`() {
        val provider = provider()
        provider.write("note.txt", "offline Android version")
        val entry = entry("offline Mac version")
        val occupied = contentConflictName("note.txt", requireNotNull(entry.sha256))
        provider.write(occupied, "user-owned content")
        val docs = SyncFolderDocuments(provider.app, provider.tree)
        repeat(2) {
            assertFalse(docs.apply(entry.copy(versionId = "retry-$it"), "offline Mac version".byteInputStream(), "Mac"))
        }
        assertEquals("user-owned content", provider.directory.resolve(occupied).readText())
        assertEquals(3, provider.directory.listFiles()!!.size)
        assertEquals(
            setOf("offline Android version", "offline Mac version", "user-owned content"),
            provider.directory
                .listFiles()!!
                .map { it.readText() }
                .toSet(),
        )
    }

    @Test
    fun `bad losing payload fails verification without overwriting the winner`() {
        val provider = provider()
        provider.write("note.txt", "offline Android version")
        val docs = SyncFolderDocuments(provider.app, provider.tree)
        assertThrows(Exception::class.java) {
            docs.apply(entry("offline Mac version"), "corrupt".byteInputStream(), "Mac")
        }
        assertEquals("offline Android version", provider.directory.resolve("note.txt").readText())
        assertEquals(listOf("note.txt"), provider.directory.list()!!.toList())
    }

    @Test
    fun `content names agree with Swift for extensions dotfiles and unicode`() {
        val hash = "0123456789abcdef".repeat(4)
        val suffix = " (конфликт 0123456789abcdef)"
        mapOf(
            "report.pdf" to "report$suffix.pdf",
            "README" to "README$suffix",
            ".env" to ".env$suffix",
            "name." to "name.$suffix",
            "a.b.c" to "a.b$suffix.c",
            "Отчёт.текст" to "Отчёт$suffix.текст",
        ).forEach { (name, expected) -> assertEquals(expected, contentConflictName(name, hash)) }
    }

    private fun provider() =
        SyncFolderProviderFixture().apply {
            install()
            notifying = false
        }

    private fun documents(
        provider: SyncFolderProviderFixture,
        path: String,
    ) = SyncFolderDocuments(provider.app, DocumentsContract.buildTreeDocumentUri(provider.tree.authority, "root/$path"))

    private fun files(
        provider: SyncFolderProviderFixture,
        path: String,
    ) = provider.directory
        .resolve(path)
        .listFiles()!!
        .associate { it.name to it.readText() }

    private fun entry(value: String) =
        Message.SyncFolderEntry(
            relativePath = "note.txt",
            sizeBytes = value.toByteArray().size.toLong(),
            modifiedAt = 1000,
            sha256 = value.byteInputStream().use(::sha256Hex),
            baseSha256 = "common".byteInputStream().use(::sha256Hex),
            versionId = "version-123",
        )
}
