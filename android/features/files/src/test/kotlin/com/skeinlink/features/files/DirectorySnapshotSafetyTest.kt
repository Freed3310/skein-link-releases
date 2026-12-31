package com.skeinlink.features.files

import com.skeinlink.core.protocol.Message
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.nio.file.Files

class DirectorySnapshotSafetyTest {
    @get:Rule
    val temporaryFolder = TemporaryFolder()

    @Test
    fun `cached page uses current type and refreshed snapshot uses new sort keys`() {
        val root = temporaryFolder.newFolder("root")
        root.resolve("a.txt").writeText("a")
        val changed = root.resolve("b.txt").apply { writeText("b") }
        val (browser, volume) = browser(root)
        val firstPage = browser.list(request(volume))
        assertEquals("a.txt", firstPage.entries.single().name)
        assertTrue(changed.delete())
        assertTrue(changed.mkdir())
        val second = browser.list(request(volume, offset = 1)).entries.single()
        assertEquals("b.txt", second.name)
        assertTrue(second.isDirectory)
        assertTrue(browser.resolveFile(second.entryId).isFailure)
        assertTrue(browser.resolveDownload(second.entryId).getOrThrow().isDirectory)
        val refreshed = browser.list(request(volume))
        assertEquals("b.txt", refreshed.entries.single().name)
    }

    @Test
    fun `symlink replacement outside root is rejected on cached page and remembered operations`() {
        val root = temporaryFolder.newFolder("root")
        val outside = temporaryFolder.newFolder("outside")
        val secret = outside.resolve("secret.txt").apply { writeText("secret") }
        val first = root.resolve("a.txt").apply { writeText("a") }
        val second = root.resolve("b.txt").apply { writeText("b") }
        val (browser, volume) = browser(root)
        val remembered = browser.list(request(volume)).entries.single()
        assertTrue(first.delete())
        assertTrue(second.delete())
        Files.createSymbolicLink(first.toPath(), secret.toPath())
        Files.createSymbolicLink(second.toPath(), secret.toPath())
        val cached = browser.list(request(volume, offset = 1))
        assertEquals(2, cached.totalCount)
        assertTrue(cached.entries.isEmpty())
        assertTrue(browser.resolveFile(remembered.entryId).isFailure)
        val result =
            browser.mutate(
                Message.StorageMutationRequest(
                    requestId = "delete",
                    action = "delete",
                    entryIds = listOf(remembered.entryId),
                ),
            )
        assertFalse(result.success)
        assertEquals("secret", secret.readText())
        assertEquals(0, browser.list(request(volume)).totalCount)
    }

    @Test
    fun `revoked access is checked before cached page and remembered open`() {
        val root = temporaryFolder.newFolder("root")
        root.resolve("a.txt").writeText("a")
        root.resolve("b.txt").writeText("b")
        var allowed = true
        val (browser, volume) = browser(root) { allowed }
        val entry = browser.list(request(volume)).entries.single()
        allowed = false
        assertEquals("permission_required", browser.list(request(volume, offset = 1)).error)
        assertTrue(browser.resolveFile(entry.entryId).isFailure)
    }

    private fun browser(
        root: File,
        allowed: () -> Boolean = { true },
    ): Pair<AndroidFileBrowser, String> {
        val browser =
            AndroidFileBrowser(
                rootsProvider = { listOf(StorageRoot("primary", "Storage", root)) },
                hasAllFilesAccess = allowed,
            )
        val roots = browser.list(request(""))
        val volume = roots.entries.first { it.entryId.startsWith("volume-") }.entryId
        return browser to volume
    }

    private fun request(
        id: String,
        offset: Int = 0,
    ) = Message.StorageListRequest(requestId = "point5", directoryId = id, offset = offset, limit = 1)
}
