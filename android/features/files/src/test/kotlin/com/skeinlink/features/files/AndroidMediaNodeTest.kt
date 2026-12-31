package com.skeinlink.features.files

import com.skeinlink.core.protocol.Message
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File

class AndroidMediaNodeTest {
    @get:Rule
    val temporaryFolder = TemporaryFolder()

    @Test
    fun `root listing hands out media nodes so the peer never builds an id`() {
        val root = temporaryFolder.newFolder("storage")
        val response = browser(root, media = emptyList()).list(request())

        val mediaEntries = response.entries.filter { it.entryId.startsWith("media:") }
        assertEquals(listOf("media:all"), mediaEntries.map { it.entryId })
        assertEquals(listOf("Photos & Videos"), mediaEntries.map { it.name })
        assertTrue(response.entries.all { it.isDirectory })
    }

    @Test
    fun `media listing works without all-files access`() {
        val root = temporaryFolder.newFolder("storage")
        val photo =
            root.resolve("DCIM/IMG_1.jpg").apply {
                parentFile?.mkdirs()
                writeText("x")
            }
        val browser =
            AndroidFileBrowser(
                rootsProvider = { listOf(StorageRoot("primary", "Internal storage", root)) },
                hasAllFilesAccess = { false },
                mediaProvider = { _, _, offset, limit -> pageOf(listOf(item(photo, takenAt = 40)), offset, limit) },
            )

        val response = browser.list(request(directoryId = "media:all"))
        assertNull(response.error)
        val media = response.entries.filter { !it.isDirectory }
        assertEquals(1, media.size)
        assertEquals(40, media.single().takenAt)
        assertEquals("media:albums", response.entries.first().entryId)
    }

    @Test
    fun `revoking all-files access closes folder entries but leaves media open`() {
        val root = temporaryFolder.newFolder("storage")
        val document = root.resolve("notes.txt").apply { writeText("n") }
        val photo =
            root.resolve("DCIM/IMG_1.jpg").apply {
                parentFile?.mkdirs()
                writeText("x")
            }
        var allFiles = true
        val browser =
            AndroidFileBrowser(
                rootsProvider = { listOf(StorageRoot("primary", "Internal storage", root)) },
                hasAllFilesAccess = { allFiles },
                mediaProvider = { _, _, offset, limit -> pageOf(listOf(item(photo, takenAt = 10)), offset, limit) },
            )
        val volumeId =
            browser
                .list(request())
                .entries
                .first { !it.entryId.startsWith("media:") }
                .entryId
        val documentId =
            browser
                .list(request(directoryId = volumeId))
                .entries
                .single { it.name == document.name }
                .entryId
        val photoId =
            browser
                .list(request(directoryId = "media:all"))
                .entries
                .single { !it.isDirectory }
                .entryId

        allFiles = false

        assertNotNull(browser.resolveFile(photoId).getOrNull())
        assertEquals("permission_required", browser.resolveFile(documentId).exceptionOrNull()?.message)
    }

    @Test
    fun `an unknown id is refused before permissions are even considered`() {
        val root = temporaryFolder.newFolder("storage")
        val browser =
            AndroidFileBrowser(
                rootsProvider = { listOf(StorageRoot("primary", "Internal storage", root)) },
                hasAllFilesAccess = { false },
            )

        assertEquals("entry_not_found", browser.resolveFile("made-up").exceptionOrNull()?.message)
    }

    @Test
    fun `media outside every known root is dropped rather than addressed some other way`() {
        val root = temporaryFolder.newFolder("storage")
        val stray = temporaryFolder.newFile("elsewhere.jpg")
        val browser =
            AndroidFileBrowser(
                rootsProvider = { listOf(StorageRoot("primary", "Internal storage", root)) },
                hasAllFilesAccess = { true },
                mediaProvider = { _, _, offset, limit -> pageOf(listOf(item(stray, takenAt = 5)), offset, limit) },
            )

        assertTrue(browser.list(request(directoryId = "media:all")).entries.none { !it.isDirectory })
    }

    @Test
    fun `newest media comes first`() {
        val root = temporaryFolder.newFolder("storage")
        val older = root.resolve("a.jpg").apply { writeText("a") }
        val newer = root.resolve("b.jpg").apply { writeText("b") }
        val browser =
            AndroidFileBrowser(
                rootsProvider = { listOf(StorageRoot("primary", "Internal storage", root)) },
                hasAllFilesAccess = { true },
                mediaProvider = { _, _, offset, limit ->
                    pageOf(listOf(item(newer, takenAt = 900), item(older, takenAt = 100)), offset, limit)
                },
            )

        val names =
            browser
                .list(request(directoryId = "media:all"))
                .entries
                .filter { !it.isDirectory }
                .map { it.name }
        assertEquals(listOf("b.jpg", "a.jpg"), names)
    }

    @Test
    fun `media provider receives page bounds before entries are canonicalized`() {
        val root = temporaryFolder.newFolder("storage")
        val media =
            (0..3).map { index ->
                item(root.resolve("$index.jpg").apply { writeText(index.toString()) }, takenAt = (10 - index).toLong())
            }
        val calls = mutableListOf<Pair<Int, Int>>()
        val browser =
            AndroidFileBrowser(
                rootsProvider = { listOf(StorageRoot("primary", "Internal storage", root)) },
                hasAllFilesAccess = { true },
                mediaProvider = { _, _, offset, limit ->
                    calls += offset to limit
                    pageOf(media, offset, limit)
                },
            )

        val first = browser.list(request(directoryId = "media:all", offset = 0, limit = 2))
        val second = browser.list(request(directoryId = "media:all", offset = 2, limit = 2))

        assertEquals(listOf(0 to 1, 1 to 2), calls)
        assertEquals(
            listOf("media:albums", "0.jpg"),
            first.entries.map { entry ->
                entry.entryId.takeIf { id -> id == "media:albums" } ?: entry.name
            },
        )
        assertEquals(listOf("1.jpg", "2.jpg"), second.entries.map { it.name })
        assertTrue(second.totalCount > 4)
    }

    @Test
    fun `media import uses its own dated listing without album entry`() {
        val root = temporaryFolder.newFolder("storage")
        val photo = root.resolve("new.jpg").apply { writeText("photo") }
        val calls = mutableListOf<Triple<Long, Int, Int>>()
        val browser =
            AndroidFileBrowser(
                rootsProvider = { listOf(StorageRoot("primary", "Internal storage", root)) },
                hasAllFilesAccess = { false },
                mediaImportProvider = { since, offset, limit ->
                    calls += Triple(since, offset, limit)
                    pageOf(listOf(item(photo, takenAt = 50).copy(addedAt = 70)), offset, limit)
                },
            )

        val response = browser.list(request(directoryId = "media:all", limit = 2, mediaSyncSince = 60))

        assertEquals(listOf(Triple(60L, 0, 2)), calls)
        assertEquals(listOf("new.jpg"), response.entries.map { it.name })
        assertEquals(70, response.entries.single().addedAt)
    }

    @Test
    fun `albums are nodes that list their own media`() {
        val root = temporaryFolder.newFolder("storage")
        val photo = root.resolve("camera.jpg").apply { writeText("c") }
        val browser =
            AndroidFileBrowser(
                rootsProvider = { listOf(StorageRoot("primary", "Internal storage", root)) },
                hasAllFilesAccess = { true },
                mediaProvider = { _, bucketId, offset, limit ->
                    if (bucketId ==
                        "42"
                    ) {
                        pageOf(listOf(item(photo, takenAt = 7)), offset, limit)
                    } else {
                        MediaPage(emptyList(), hasMore = false)
                    }
                },
                albumProvider = { listOf(MediaAlbum(bucketId = "42", name = "Camera", itemCount = 1, modifiedAt = 7)) },
            )

        val album = browser.list(request(directoryId = "media:albums")).entries.single()
        assertEquals("media:album:42", album.entryId)
        assertTrue(album.isDirectory)

        val contents = browser.list(request(directoryId = album.entryId))
        assertEquals("media:albums", contents.parentDirectoryId)
        assertEquals(listOf("camera.jpg"), contents.entries.filter { !it.isDirectory }.map { it.name })
    }

    @Test
    fun `an unknown media node is refused`() {
        val root = temporaryFolder.newFolder("storage")
        assertEquals("entry_not_found", browser(root, emptyList()).list(request(directoryId = "media:nope")).error)
    }

    private fun browser(
        root: File,
        media: List<MediaItem>,
    ): AndroidFileBrowser =
        AndroidFileBrowser(
            rootsProvider = { listOf(StorageRoot("primary", "Internal storage", root)) },
            hasAllFilesAccess = { true },
            mediaProvider = { _, _, offset, limit -> pageOf(media, offset, limit) },
        )

    private fun pageOf(
        items: List<MediaItem>,
        offset: Int,
        limit: Int,
    ): MediaPage =
        MediaPage(
            items = items.drop(offset).take(limit),
            hasMore = offset + limit < items.size,
        )

    private fun item(
        file: File,
        takenAt: Long,
    ): MediaItem =
        MediaItem(
            file = file,
            name = file.name,
            mimeType = "image/jpeg",
            sizeBytes = file.length(),
            modifiedAt = takenAt,
            takenAt = takenAt,
            bucketId = "42",
            bucketName = "Camera",
        )

    private fun request(
        directoryId: String = "",
        offset: Int = 0,
        limit: Int = 250,
        mediaSyncSince: Long? = null,
    ): Message.StorageListRequest =
        Message.StorageListRequest(
            requestId = "req-1",
            directoryId = directoryId,
            offset = offset,
            limit = limit,
            mediaSyncSince = mediaSyncSince,
        )
}
