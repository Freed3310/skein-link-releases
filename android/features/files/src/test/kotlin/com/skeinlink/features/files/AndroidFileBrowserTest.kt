package com.skeinlink.features.files

import com.skeinlink.core.protocol.Message
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.nio.file.Files
import java.util.zip.ZipInputStream

class AndroidFileBrowserTest {
    @get:Rule
    val temporaryFolder = TemporaryFolder()

    @Test
    fun `lists opaque roots and pages directories in stable directory-first order`() {
        val root = temporaryFolder.newFolder("storage")
        root.resolve("z-file.txt").writeText("hello")
        root.resolve("A-folder").mkdir()
        root.resolve("b-file.txt").writeText("world")
        val browser = browser(root)

        val roots = browser.list(request())
        val volumes = roots.entries.filter { it.entryId.startsWith("volume-") }
        assertEquals(1, volumes.size)
        assertFalse(volumes.single().entryId.contains(root.path))

        val firstPage =
            browser.list(
                request(directoryId = roots.entries.first { it.entryId.startsWith("volume-") }.entryId, limit = 2),
            )
        assertEquals(3, firstPage.totalCount)
        assertEquals(listOf("A-folder", "b-file.txt"), firstPage.entries.map { it.name })
        assertTrue(firstPage.entries.first().isDirectory)

        val secondPage =
            browser.list(
                request(
                    directoryId = roots.entries.first { it.entryId.startsWith("volume-") }.entryId,
                    offset = 2,
                    limit = 2,
                ),
            )
        assertEquals(listOf("z-file.txt"), secondPage.entries.map { it.name })
    }

    @Test
    fun `reuses one stable directory snapshot for following pages and refreshes from offset zero`() {
        val root = temporaryFolder.newFolder("storage")
        root.resolve("a.txt").writeText("a")
        root.resolve("b.txt").writeText("b")
        val browser = browser(root)
        val volumeId =
            browser
                .list(request())
                .entries
                .first { it.entryId.startsWith("volume-") }
                .entryId

        val firstPage = browser.list(request(directoryId = volumeId, limit = 1))
        root.resolve("c.txt").writeText("c")
        val secondPage = browser.list(request(directoryId = volumeId, offset = 1, limit = 1))

        assertEquals(2, firstPage.totalCount)
        assertEquals(2, secondPage.totalCount)
        assertEquals("b.txt", secondPage.entries.single().name)
        assertEquals(3, browser.list(request(directoryId = volumeId, limit = 1)).totalCount)
    }

    @Test
    fun `resolves only previously listed readable files`() {
        val root = temporaryFolder.newFolder("storage")
        val source = root.resolve("report.pdf").apply { writeBytes(byteArrayOf(1, 2, 3)) }
        val browser = browser(root)
        val volumeId =
            browser
                .list(request())
                .entries
                .first { it.entryId.startsWith("volume-") }
                .entryId
        val entry = browser.list(request(directoryId = volumeId)).entries.single()

        val resolved = browser.resolveFile(entry.entryId).getOrThrow()
        assertEquals(source.canonicalFile, resolved.file)
        assertEquals("application/pdf", resolved.mimeType)
        assertEquals(3, resolved.sizeBytes)
        assertTrue(browser.resolveFile("guessed-id").isFailure)
    }

    @Test
    fun `resolves a remembered directory only for download`() {
        val root = temporaryFolder.newFolder("storage")
        root.resolve("album").mkdir()
        val browser = browser(root)
        val volumeId =
            browser
                .list(request())
                .entries
                .first { it.entryId.startsWith("volume-") }
                .entryId
        val directory = browser.list(request(directoryId = volumeId)).entries.single()

        assertTrue(browser.resolveFile(directory.entryId).isFailure)
        val resolved = browser.resolveDownload(directory.entryId).getOrThrow()
        assertTrue(resolved.isDirectory)
        assertEquals(root.resolve("album").canonicalFile, resolved.file)
    }

    @Test
    fun `folder archive keeps nested files and empty directories`() {
        val source = temporaryFolder.newFolder("album")
        source.resolve("cover.jpg").writeBytes(byteArrayOf(1, 2, 3))
        source.resolve("nested").mkdir()
        source.resolve("nested/video.mp4").writeBytes(byteArrayOf(4, 5))
        source.resolve("empty").mkdir()
        val archive = temporaryFolder.newFile("album.zip")

        writeFolderArchive(source, archive)

        val entries = mutableMapOf<String, ByteArray>()
        ZipInputStream(archive.inputStream()).use { input ->
            while (true) {
                val entry = input.nextEntry ?: break
                entries[entry.name] = if (entry.isDirectory) byteArrayOf() else input.readBytes()
                input.closeEntry()
            }
        }
        assertEquals(byteArrayOf(1, 2, 3).toList(), entries["cover.jpg"]?.toList())
        assertEquals(byteArrayOf(4, 5).toList(), entries["nested/video.mp4"]?.toList())
        assertTrue("empty/" in entries)
    }

    @Test
    fun `does not expose symlinks or protected Android data trees outside allowed storage`() {
        val root = temporaryFolder.newFolder("storage")
        val outside = temporaryFolder.newFolder("private")
        outside.resolve("secret.txt").writeText("secret")
        Files.createSymbolicLink(root.toPath().resolve("outside-link"), outside.toPath())
        root.resolve("Android/data").mkdirs()
        root.resolve("Android/data/private.txt").writeText("private")
        val browser = browser(root)

        val volumeId =
            browser
                .list(request())
                .entries
                .first { it.entryId.startsWith("volume-") }
                .entryId
        val rootEntries = browser.list(request(directoryId = volumeId)).entries
        assertFalse(rootEntries.any { it.name == "outside-link" })

        val androidId = rootEntries.single { it.name == "Android" }.entryId
        val androidEntries = browser.list(request(directoryId = androidId)).entries
        assertFalse(androidEntries.any { it.name == "data" })
    }

    @Test
    fun `reports missing all-files access without exposing roots`() {
        val root = temporaryFolder.newFolder("storage")
        val browser =
            AndroidFileBrowser(
                rootsProvider = { listOf(StorageRoot("primary", "Internal storage", root)) },
                hasAllFilesAccess = { false },
            )

        val response = browser.list(request())
        assertEquals("permission_required", response.error)
        assertTrue(response.entries.isEmpty())
    }

    @Test
    fun `renames duplicates copies and deletes only remembered entries`() {
        val root = temporaryFolder.newFolder("storage")
        root.resolve("source.txt").writeText("hello")
        root.resolve("target").mkdir()
        val browser = browser(root)
        val volumeId =
            browser
                .list(request())
                .entries
                .first { it.entryId.startsWith("volume-") }
                .entryId
        var entries = browser.list(request(directoryId = volumeId)).entries
        val source = entries.single { it.name == "source.txt" }
        val target = entries.single { it.name == "target" }

        assertTrue(
            browser
                .mutate(
                    mutation(action = "rename", entryIds = listOf(source.entryId), newName = "renamed.txt"),
                ).success,
        )
        assertTrue(root.resolve("renamed.txt").exists())

        entries = browser.list(request(directoryId = volumeId)).entries
        val renamed = entries.single { it.name == "renamed.txt" }
        assertTrue(
            browser
                .mutate(mutation(action = "duplicate", entryIds = listOf(renamed.entryId)))
                .success,
        )
        assertEquals("hello", root.resolve("renamed copy.txt").readText())

        assertTrue(
            browser
                .mutate(
                    mutation(
                        action = "copy",
                        entryIds = listOf(renamed.entryId),
                        destinationDirectoryId = target.entryId,
                    ),
                ).success,
        )
        assertEquals("hello", root.resolve("target/renamed copy.txt").readText())

        assertTrue(
            browser
                .mutate(mutation(action = "delete", entryIds = listOf(renamed.entryId)))
                .success,
        )
        assertFalse(root.resolve("renamed.txt").exists())
        assertFalse(
            browser
                .mutate(mutation(action = "delete", entryIds = listOf("guessed-id")))
                .success,
        )
    }

    @Test
    fun `rejects protected roots and unsafe rename names`() {
        val root = temporaryFolder.newFolder("storage")
        root.resolve("source.txt").writeText("hello")
        val browser = browser(root)
        val volumeId =
            browser
                .list(request())
                .entries
                .first { it.entryId.startsWith("volume-") }
                .entryId
        val source = browser.list(request(directoryId = volumeId)).entries.single()

        val protectedResult = browser.mutate(mutation(action = "delete", entryIds = listOf(volumeId)))
        val unsafeName =
            browser.mutate(
                mutation(action = "rename", entryIds = listOf(source.entryId), newName = "../escape.txt"),
            )

        assertFalse(protectedResult.success)
        assertEquals("protected_entry", protectedResult.error)
        assertFalse(unsafeName.success)
        assertEquals("invalid_name", unsafeName.error)
        assertTrue(root.resolve("source.txt").exists())
    }

    @Test
    fun `creates directories inside volumes and rejects traversal and collisions`() {
        val root = temporaryFolder.newFolder("mkdir")
        val browser = browser(root)
        val volume =
            browser
                .list(request())
                .entries
                .first()
                .entryId

        fun create(
            parent: String,
            name: String,
        ) = browser.mutate(mutation("mkdir", listOf(parent), newName = name)).success
        assertTrue(create(volume, "Folder"))
        assertFalse(create(volume, "Folder"))
        assertFalse(create(volume, "../outside"))
        assertFalse(create(volume, ".."))
        val folder = browser.list(request(volume)).entries.single()
        assertTrue(create(folder.entryId, "Child"))
        assertTrue(root.resolve("Folder/Child").isDirectory)
        assertFalse(browser.mutate(mutation("delete", listOf(volume))).success)
    }

    @Test
    fun `replacement requires the unchanged target and a sibling staging file`() {
        val root = temporaryFolder.newFolder("replace")
        val target = root.resolve("old.txt").apply { writeText("old") }
        val staged = root.resolve("skein-12345678901234567890123456789012.tmp").apply { writeText("new version") }
        val browser = browser(root)
        val volume =
            browser
                .list(request())
                .entries
                .first()
                .entryId
        val entries = browser.list(request(volume)).entries.associateBy { it.name }
        val ids = listOf(entries.getValue(target.name).entryId, entries.getValue(staged.name).entryId)

        fun replace(version: String) = browser.mutate(mutation("replace", ids, newName = version)).success
        assertFalse(replace("4:${target.lastModified()}"))
        assertEquals("old", target.readText())
        assertTrue(replace("3:${target.lastModified()}"))
        assertEquals("new version", target.readText())
        assertFalse(staged.exists())
        assertFalse(replace("3:0"))
    }

    @Test
    fun `move preserves nested content and rejects collisions descendants and protected roots`() {
        val root = temporaryFolder.newFolder("move")
        val album = root.resolve("Album").apply { mkdir() }
        album.resolve("note.txt").writeText("original")
        val target = root.resolve("Target").apply { mkdir() }
        target.resolve("note.txt").writeText("existing")
        val browser = browser(root)
        val volume =
            browser
                .list(request())
                .entries
                .first()
                .entryId
        val entries = browser.list(request(volume)).entries.associateBy { it.name }
        val source = entries.getValue("Album").entryId
        val destination = entries.getValue("Target").entryId
        val note =
            browser
                .list(request(source))
                .entries
                .single()
                .entryId

        fun move(
            id: String,
            parent: String,
            name: String,
        ) = browser.mutate(mutation("move", listOf(id), parent, name)).success
        assertFalse(move(volume, destination, "root"))
        assertFalse(move(source, source, "loop"))
        assertFalse(move(note, destination, "../escape"))
        assertFalse(move(note, destination, "note.txt"))
        assertEquals("existing", target.resolve("note.txt").readText())
        assertTrue(move(note, volume, "moved.txt"))
        assertFalse(album.resolve("note.txt").exists())
        assertEquals("original", root.resolve("moved.txt").readText())
        assertTrue(move(destination, source, "Moved"))
        assertFalse(target.exists())
        assertEquals("existing", album.resolve("Moved/note.txt").readText())
    }

    private fun browser(root: java.io.File): AndroidFileBrowser =
        AndroidFileBrowser(
            rootsProvider = { listOf(StorageRoot("primary", "Internal storage", root)) },
            hasAllFilesAccess = { true },
        )

    private fun request(
        directoryId: String = "",
        offset: Int = 0,
        limit: Int = 250,
    ) = Message.StorageListRequest(
        requestId = "request-1",
        directoryId = directoryId,
        offset = offset,
        limit = limit,
    )

    private fun mutation(
        action: String,
        entryIds: List<String>,
        destinationDirectoryId: String = "",
        newName: String = "",
    ) = Message.StorageMutationRequest(
        requestId = "mutation-1",
        action = action,
        entryIds = entryIds,
        destinationDirectoryId = destinationDirectoryId,
        newName = newName,
    )
}
