package com.skeinlink.features.clipboard.history

import android.content.Context
import androidx.room.Room
import androidx.test.core.app.ApplicationProvider
import com.skeinlink.features.clipboard.MAX_CLIPBOARD_IMAGE_BYTES
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode
import java.io.File
import java.security.MessageDigest
import java.util.Base64
import java.util.concurrent.atomic.AtomicInteger

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class ClipboardHistoryRepositoryTest {
    private val context: Context = ApplicationProvider.getApplicationContext()

    private fun repositoryWithInMemoryDb(
        initialLimit: Int = DEFAULT_HISTORY_LIMIT,
        clock: () -> Long = fakeClock(),
        thumbnailGenerator: (ByteArray) -> ByteArray? = { byteArrayOf(9, 8, 7) },
        imageStorage: ClipboardHistoryImageStorage = newImageStorage(),
    ): ClipboardHistoryRepository {
        val db = Room.inMemoryDatabaseBuilder(context, ClipboardDatabase::class.java).build()
        val settings = ClipboardHistorySettings(context)
        return ClipboardHistoryRepository(
            dao = db.clipboardHistoryDao(),
            settings = settings,
            idGenerator = fakeIdGenerator(),
            clock = clock,
            thumbnailGenerator = thumbnailGenerator,
            imageStorage = imageStorage,
        ).also {
            runBlocking { it.setLimit(initialLimit) }
        }
    }

    private fun fakeIdGenerator(): () -> String {
        val counter = AtomicInteger(0)
        return { "id-${counter.incrementAndGet()}" }
    }

    private fun fakeClock(): () -> Long {
        val counter = AtomicInteger(0)
        return { counter.incrementAndGet().toLong() }
    }

    private fun newImageStorage(): ClipboardHistoryImageStorage =
        ClipboardHistoryImageStorage(File(context.cacheDir, "history-images-${System.nanoTime()}"))

    @Test
    fun `respects a limit of 10 and trims the oldest entries`() =
        runBlocking {
            val repo = repositoryWithInMemoryDb(initialLimit = 10)

            repeat(15) { i -> repo.addEntry("text-$i", ClipboardSource.LOCAL) }

            val entries = repo.history.first()
            assertEquals(10, entries.size)
            assertEquals("text-14", entries.first().text)
            assertEquals("text-5", entries.last().text)
        }

    @Test
    fun `respects a limit of 20`() =
        runBlocking {
            val repo = repositoryWithInMemoryDb(initialLimit = 20)

            repeat(25) { i -> repo.addEntry("text-$i", ClipboardSource.LOCAL) }

            assertEquals(20, repo.history.first().size)
        }

    @Test
    fun `respects a limit of 50`() =
        runBlocking {
            val repo = repositoryWithInMemoryDb(initialLimit = 50)

            repeat(55) { i -> repo.addEntry("text-$i", ClipboardSource.LOCAL) }

            assertEquals(50, repo.history.first().size)
        }

    @Test
    fun `lowering the limit immediately trims existing rows`() =
        runBlocking {
            val repo = repositoryWithInMemoryDb(initialLimit = 50)
            repeat(50) { i -> repo.addEntry("text-$i", ClipboardSource.LOCAL) }
            assertEquals(50, repo.history.first().size)

            repo.setLimit(20)
            assertEquals(20, repo.history.first().size)

            repo.setLimit(10)
            assertEquals(10, repo.history.first().size)
        }

    @Test
    fun `blank or empty text is not saved`() =
        runBlocking {
            val repo = repositoryWithInMemoryDb()

            repo.addEntry("", ClipboardSource.LOCAL)
            repo.addEntry("   ", ClipboardSource.LOCAL)
            repo.addEntry("\n\t", ClipboardSource.LOCAL)

            assertTrue(repo.history.first().isEmpty())
        }

    @Test
    fun `image is stored as a bounded preview with source metadata`() =
        runBlocking {
            val preview = byteArrayOf(4, 5, 6)
            val repo = repositoryWithInMemoryDb(thumbnailGenerator = { preview })
            val original = byteArrayOf(1, 2, 3)

            val accepted =
                repo.addImageEntry(
                    data = original,
                    mimeType = "image/png",
                    source = ClipboardSource.REMOTE,
                    originDeviceId = "mac-1",
                    eventId = "image-1",
                )

            assertTrue(accepted)
            val entry = repo.history.first().single()
            assertEquals(ClipboardHistoryContentType.IMAGE, entry.contentType)
            assertArrayEquals(preview, entry.imagePreview)
            assertEquals(ClipboardSource.REMOTE, entry.source)
            assertEquals("mac-1", entry.originDeviceId)
            assertEquals("image-1", entry.eventId)
            val restored = checkNotNull(repo.readImage(entry))
            assertArrayEquals(original, restored.data)
            assertEquals("image/png", restored.mimeType)
        }

    @Test
    fun `copying the same image bumps one row instead of duplicating it`() =
        runBlocking {
            val repo = repositoryWithInMemoryDb()
            val image = byteArrayOf(1, 2, 3)

            repo.addImageEntry(image, "image/png", ClipboardSource.LOCAL, eventId = "local-image")
            repo.addImageEntry(image, "image/png", ClipboardSource.REMOTE, eventId = "remote-image")

            val entry = repo.history.first().single()
            assertEquals(ClipboardSource.REMOTE, entry.source)
            assertEquals("remote-image", entry.eventId)
        }

    @Test
    @GraphicsMode(GraphicsMode.Mode.NATIVE)
    fun `legacy pixel duplicates merge and recopy updates the same pinned card`() =
        runBlocking {
            val first =
                Base64.getDecoder().decode(
                    "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAACXRFWHRlbmNvZGVyAGF9xS8qAAAAGUlEQVR4AQKMUa" +
                        "li338GBgYGJhBxZEMgAwAozgQgFWC5DgAAAABJRU5ErkJggg==",
                )
            val second =
                Base64.getDecoder().decode(
                    "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAACXRFWHRlbmNvZGVyAGLkzH6QAAAAGklEQVR42mNUqt" +
                        "j3n4GBgYGJgYGB4ciGQAYAKM4EIGCVqwAAAAAASUVORK5CYII=",
                )
            val different =
                Base64.getDecoder().decode(
                    "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEXRFWHRlbmNvZGVyAGRpZmZlcmVudLUQQlEAAAAaSU" +
                        "RBVHjaY1Sq2PefgYGBgYmBgYHh6IZABgAo0gQhgF9DIQAAAABJRU5ErkJggg==",
                )
            val db = Room.inMemoryDatabaseBuilder(context, ClipboardDatabase::class.java).build()
            val storage = newImageStorage()
            for ((index, bytes) in listOf(first, second).withIndex()) {
                val digest =
                    MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }
                storage.write("$digest.bin", bytes)
                db.clipboardHistoryDao().upsert(
                    ClipboardHistoryEntity(
                        id = "old-$index",
                        text = "\u0000image:$digest",
                        contentType = ClipboardHistoryContentType.IMAGE,
                        imagePreview = bytes,
                        imageFileName = "$digest.bin",
                        imageMimeType = "image/png",
                        source = if (index == 0) ClipboardSource.LOCAL else ClipboardSource.REMOTE,
                        createdAt = index.toLong(),
                        originDeviceId = null,
                        eventId = "event-$index",
                        pinnedAt = if (index == 0) 10L else null,
                    ),
                )
            }
            val repo =
                ClipboardHistoryRepository(
                    db.clipboardHistoryDao(),
                    ClipboardHistorySettings(context),
                    imageStorage = storage,
                    thumbnailGenerator = { byteArrayOf(9) },
                )
            val migrated = repo.history.first().single()
            assertEquals("old-0", migrated.id)
            assertEquals(ClipboardSource.REMOTE, migrated.source)
            assertEquals(10L, migrated.pinnedAt)
            assertArrayEquals(second, repo.readImage(migrated)!!.data)
            repo.addImageEntry(first, "image/png", ClipboardSource.LOCAL, eventId = "recopy", createdAt = 2)
            val copied = repo.history.first().single()
            assertEquals("old-0", copied.id)
            assertEquals(ClipboardSource.LOCAL, copied.source)
            assertEquals(10L, copied.pinnedAt)
            repo.addImageEntry(different, "image/png", ClipboardSource.REMOTE, eventId = "different", createdAt = 3)
            assertEquals(2, repo.history.first().size)
        }

    @Test
    @GraphicsMode(GraphicsMode.Mode.NATIVE)
    fun `reopening migrated history never reads originals and late legacy merges with ready key`() =
        runBlocking {
            val dbName = "migration-reopen-${System.nanoTime()}.db"
            var db = Room.databaseBuilder(context, ClipboardDatabase::class.java, dbName).build()
            var dao = db.clipboardHistoryDao()
            val storage = newImageStorage()
            val reads = AtomicInteger()

            fun reopen() =
                ClipboardHistoryRepository(
                    dao,
                    ClipboardHistorySettings(context),
                    imageStorage = storage,
                    imageReader = { name ->
                        reads.incrementAndGet()
                        storage.read(name)
                    },
                )
            try {
                val bytes = migrationPng()
                insertLegacyImage(dao, storage, bytes, "original", 1, pinnedAt = 10)
                val first = reopen().history.first().single()
                assertTrue(first.text.startsWith("\u0000image:pixels-v1:"))
                assertEquals(1, reads.get())
                db.close()
                db = Room.databaseBuilder(context, ClipboardDatabase::class.java, dbName).build()
                dao = db.clipboardHistoryDao()
                val orphan = "f".repeat(64) + ".bin"
                assertTrue(storage.write(orphan, byteArrayOf(99)))
                reads.set(0)
                val repo = reopen()
                repeat(3) {
                    assertEquals(
                        "original",
                        repo.history
                            .first()
                            .single()
                            .id,
                    )
                }
                assertEquals("Ready images must not read originals after restart", 0, reads.get())
                assertNull("Interrupted file cleanup must resume even without legacy rows", storage.read(orphan))
                insertLegacyImage(dao, storage, bytes, "late", 2)
                val merged = repo.history.first().single()
                assertEquals("original", merged.id)
                assertEquals(2L, merged.createdAt)
                assertEquals("event-late", merged.eventId)
                assertEquals(10L, merged.pinnedAt)
                assertEquals(1, reads.get())
            } finally {
                db.close()
                context.deleteDatabase(dbName)
                storage.clear()
            }
        }

    @Test
    @GraphicsMode(GraphicsMode.Mode.NATIVE)
    fun `interrupted migration resumes and concurrent recopy is deduplicated`() =
        runBlocking {
            val db = Room.inMemoryDatabaseBuilder(context, ClipboardDatabase::class.java).build()
            val dao = db.clipboardHistoryDao()
            val storage = newImageStorage()
            var committedId: String? = null
            val interruptedDao =
                object : ClipboardHistoryDao by dao {
                    override suspend fun mergeEquivalentImages(
                        entry: ClipboardHistoryEntity,
                        duplicateIds: List<String>,
                    ) {
                        dao.mergeEquivalentImages(entry, duplicateIds)
                        committedId = entry.id
                        throw CancellationException("Simulated process interruption after transaction")
                    }
                }
            try {
                insertLegacyImage(dao, storage, migrationPng(), "first", 1, pinnedAt = 10)
                insertLegacyImage(dao, storage, migrationPng(different = true), "second", 2)
                val interrupted =
                    ClipboardHistoryRepository(
                        interruptedDao,
                        ClipboardHistorySettings(context),
                        imageStorage = storage,
                    )
                val interruption = runCatching { interrupted.history.first() }.exceptionOrNull()
                assertTrue("Unexpected interruption: $interruption", interruption is CancellationException)
                val committed = dao.observeAll().first().single { it.id == committedId }
                assertTrue(committed.text.startsWith("\u0000image:pixels-v1:"))
                val reads = mutableListOf<String>()
                val resumed =
                    ClipboardHistoryRepository(
                        dao,
                        ClipboardHistorySettings(context),
                        imageStorage = storage,
                        imageReader = { name ->
                            reads.add(name)
                            storage.read(name)
                        },
                        thumbnailGenerator = { byteArrayOf(9) },
                    )
                coroutineScope {
                    launch { resumed.history.first() }
                    launch { resumed.addImageEntry(migrationPng(), "image/png", ClipboardSource.REMOTE, createdAt = 3) }
                }
                assertEquals(2, resumed.history.first().size)
                assertEquals(1, reads.size)
                assertFalse("Committed group must not be reread", committed.imageFileName in reads)
                val copied = resumed.history.first().single { it.id == "first" }
                assertEquals(ClipboardSource.REMOTE, copied.source)
                assertEquals(3L, copied.createdAt)
                assertEquals(10L, copied.pinnedAt)
            } finally {
                db.close()
                storage.clear()
            }
        }

    @Test
    @GraphicsMode(GraphicsMode.Mode.NATIVE)
    fun `missing legacy original is retried when restored`() =
        runBlocking {
            val db = Room.inMemoryDatabaseBuilder(context, ClipboardDatabase::class.java).build()
            val dao = db.clipboardHistoryDao()
            val storage = newImageStorage()
            try {
                val bytes = migrationPng()
                insertLegacyImage(dao, storage, bytes, "missing", 1)
                val old = dao.observeAll().first().single()
                storage.clear()
                val repo = ClipboardHistoryRepository(dao, ClipboardHistorySettings(context), imageStorage = storage)
                assertEquals(
                    old.text,
                    repo.history
                        .first()
                        .single()
                        .text,
                )
                storage.write(requireNotNull(old.imageFileName), bytes)
                assertTrue(
                    repo.history
                        .first()
                        .single()
                        .text
                        .startsWith("\u0000image:pixels-v1:"),
                )
            } finally {
                db.close()
                storage.clear()
            }
        }

    private suspend fun insertLegacyImage(
        dao: ClipboardHistoryDao,
        storage: ClipboardHistoryImageStorage,
        bytes: ByteArray,
        id: String,
        createdAt: Long,
        pinnedAt: Long? = null,
    ) {
        val digest = MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }
        assertTrue(storage.write("$digest.bin", bytes))
        dao.upsert(
            ClipboardHistoryEntity(
                id,
                "\u0000image:legacy-$id",
                ClipboardHistoryContentType.IMAGE,
                bytes,
                "$digest.bin",
                "image/png",
                ClipboardSource.LOCAL,
                createdAt,
                null,
                "event-$id",
                pinnedAt,
            ),
        )
    }

    private fun migrationPng(different: Boolean = false): ByteArray =
        Base64.getDecoder().decode(
            if (different) {
                "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEXRFWHRlbmNvZGVyAGRpZmZlcmVudLUQQlEAAAAaSU" +
                    "RBVHjaY1Sq2PefgYGBgYmBgYHh6IZABgAo0gQhgF9DIQAAAABJRU5ErkJggg=="
            } else {
                "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAACXRFWHRlbmNvZGVyAGF9xS8qAAAAGUlEQVR4AQKMUa" +
                    "li338GBgYGJhBxZEMgAwAozgQgFWC5DgAAAABJRU5ErkJggg=="
            },
        )

    @Test
    fun `invalid or oversized image is not saved`() =
        runBlocking {
            val repo = repositoryWithInMemoryDb()

            assertEquals(false, repo.addImageEntry(byteArrayOf(), "image/png", ClipboardSource.LOCAL))
            assertEquals(
                false,
                repo.addImageEntry(
                    ByteArray(MAX_CLIPBOARD_IMAGE_BYTES + 1),
                    "image/png",
                    ClipboardSource.LOCAL,
                ),
            )
            assertEquals(false, repo.addImageEntry(byteArrayOf(1), "text/plain", ClipboardSource.LOCAL))
            assertTrue(repo.history.first().isEmpty())
        }

    @Test
    fun `re-adding existing text bumps it instead of duplicating`() =
        runBlocking {
            val repo = repositoryWithInMemoryDb()

            repo.addEntry("hello", ClipboardSource.LOCAL)
            repo.addEntry("world", ClipboardSource.LOCAL)
            repo.addEntry("hello", ClipboardSource.LOCAL)

            val entries = repo.history.first()
            assertEquals("only one row per distinct text", 2, entries.size)
            assertEquals("hello", entries.first().text)
        }

    @Test
    fun `bumping an existing entry refreshes source, originDeviceId, eventId and createdAt`() =
        runBlocking {
            val repo = repositoryWithInMemoryDb()

            repo.addEntry("shared", ClipboardSource.LOCAL, originDeviceId = "android-1", eventId = null)
            repo.addEntry("shared", ClipboardSource.REMOTE, originDeviceId = "mac-1", eventId = "evt-99")

            val entries = repo.history.first()
            assertEquals("only one row for the bumped text", 1, entries.size)
            val entry = entries.first()
            assertEquals(ClipboardSource.REMOTE, entry.source)
            assertEquals("mac-1", entry.originDeviceId)
            assertEquals("evt-99", entry.eventId)
            assertEquals("the timestamp used by the second (bumping) write", 2L, entry.createdAt)
        }

    @Test
    fun `replayed eventId is rejected without bumping history`() =
        runBlocking {
            val repo = repositoryWithInMemoryDb()
            val firstAccepted =
                repo.addEntry("original", ClipboardSource.REMOTE, originDeviceId = "mac-1", eventId = "evt-1")

            val replayAccepted =
                repo.addEntry("tampered replay", ClipboardSource.REMOTE, originDeviceId = "mac-1", eventId = "evt-1")

            assertTrue(firstAccepted)
            assertEquals(false, replayAccepted)
            val entries = repo.history.first()
            assertEquals(1, entries.size)
            assertEquals("original", entries.single().text)
        }

    @Test
    fun `concurrent local and remote writes for the same text never duplicate`() =
        runBlocking {
            val repo = repositoryWithInMemoryDb()

            coroutineScope {
                launch(Dispatchers.Default) {
                    repo.addEntry(
                        "racy text",
                        ClipboardSource.LOCAL,
                        originDeviceId = "android-1",
                        createdAt = 100L,
                    )
                }
                launch(Dispatchers.Default) {
                    repo.addEntry(
                        "racy text",
                        ClipboardSource.REMOTE,
                        originDeviceId = "mac-1",
                        eventId = "evt-1",
                        createdAt = 200L,
                    )
                }
            }

            val entries = repo.history.first()
            assertEquals("a race between a local and a remote write must never duplicate", 1, entries.size)
            val entry = entries.single()
            assertEquals("racy text", entry.text)
            assertEquals(
                "the newer remote metadata must win regardless of completion order",
                ClipboardSource.REMOTE,
                entry.source,
            )
            assertEquals(200L, entry.createdAt)
        }

    @Test
    fun `older local write cannot replace newer remote origin metadata`() =
        runBlocking {
            val repo = repositoryWithInMemoryDb()
            repo.addEntry(
                "shared text",
                ClipboardSource.REMOTE,
                originDeviceId = "mac-1",
                eventId = "remote-1",
                createdAt = 200L,
            )

            val accepted =
                repo.addEntry(
                    "shared text",
                    ClipboardSource.LOCAL,
                    eventId = "local-older",
                    createdAt = 100L,
                )

            assertEquals(false, accepted)
            val entry = repo.history.first().single()
            assertEquals(ClipboardSource.REMOTE, entry.source)
            assertEquals("mac-1", entry.originDeviceId)
            assertEquals("remote-1", entry.eventId)
            assertEquals(200L, entry.createdAt)
        }

    @Test
    fun `remote origin wins an equal timestamp tie`() =
        runBlocking {
            val repo = repositoryWithInMemoryDb()
            repo.addEntry("shared text", ClipboardSource.LOCAL, eventId = "local-1", createdAt = 200L)
            repo.addEntry(
                "shared text",
                ClipboardSource.REMOTE,
                originDeviceId = "mac-1",
                eventId = "remote-1",
                createdAt = 200L,
            )
            repo.addEntry("shared text", ClipboardSource.LOCAL, eventId = "local-2", createdAt = 200L)

            val entry = repo.history.first().single()
            assertEquals(ClipboardSource.REMOTE, entry.source)
            assertEquals("remote-1", entry.eventId)
        }

    @Test
    fun `clearAll empties history (unpair)`() =
        runBlocking {
            val repo = repositoryWithInMemoryDb()
            repo.addEntry("secret-token", ClipboardSource.REMOTE)

            repo.clearAll()

            assertTrue(repo.history.first().isEmpty())
        }

    @Test
    fun `history survives reopening the database`() =
        runBlocking {
            val dbName = "reopen-test-${System.nanoTime()}.db"
            val settings = ClipboardHistorySettings(context)
            val imageStorage = newImageStorage()

            val firstDb = Room.databaseBuilder(context, ClipboardDatabase::class.java, dbName).build()
            val firstRepo =
                ClipboardHistoryRepository(
                    firstDb.clipboardHistoryDao(),
                    settings,
                    fakeIdGenerator(),
                    fakeClock(),
                    imageStorage = imageStorage,
                )
            firstRepo.addEntry("survives-restart", ClipboardSource.LOCAL)
            firstDb.close()

            val secondDb = Room.databaseBuilder(context, ClipboardDatabase::class.java, dbName).build()
            val secondRepo =
                ClipboardHistoryRepository(
                    secondDb.clipboardHistoryDao(),
                    settings,
                    fakeIdGenerator(),
                    fakeClock(),
                    imageStorage = imageStorage,
                )

            val entries = secondRepo.history.first()
            assertEquals(1, entries.size)
            assertEquals("survives-restart", entries.first().text)
            secondDb.close()
        }

    @Test
    fun `image original survives reopening the database`() =
        runBlocking {
            val dbName = "reopen-image-test-${System.nanoTime()}.db"
            val settings = ClipboardHistorySettings(context)
            val imageStorage = newImageStorage()
            val original = byteArrayOf(1, 2, 3, 4)

            val firstDb = Room.databaseBuilder(context, ClipboardDatabase::class.java, dbName).build()
            val firstRepo =
                ClipboardHistoryRepository(
                    firstDb.clipboardHistoryDao(),
                    settings,
                    fakeIdGenerator(),
                    fakeClock(),
                    thumbnailGenerator = { byteArrayOf(9) },
                    imageStorage = imageStorage,
                )
            firstRepo.addImageEntry(original, "image/png", ClipboardSource.LOCAL)
            firstDb.close()

            val secondDb = Room.databaseBuilder(context, ClipboardDatabase::class.java, dbName).build()
            val secondRepo =
                ClipboardHistoryRepository(
                    secondDb.clipboardHistoryDao(),
                    settings,
                    fakeIdGenerator(),
                    fakeClock(),
                    imageStorage = imageStorage,
                )
            val restored = checkNotNull(secondRepo.readImage(secondRepo.history.first().single()))

            assertArrayEquals(original, restored.data)
            assertEquals("image/png", restored.mimeType)
            secondDb.close()
        }

    @Test
    fun `legacy image without an original remains copyable from its preview`() =
        runBlocking {
            val repo = repositoryWithInMemoryDb()
            val preview = byteArrayOf(9, 8, 7)
            val legacyEntry =
                ClipboardHistoryEntity(
                    id = "legacy-image",
                    text = "\u0000image:legacy",
                    contentType = ClipboardHistoryContentType.IMAGE,
                    imagePreview = preview,
                    imageFileName = null,
                    imageMimeType = null,
                    source = ClipboardSource.REMOTE,
                    createdAt = 1L,
                    originDeviceId = "mac-1",
                    eventId = "legacy-event",
                )

            val restored = checkNotNull(repo.readImage(legacyEntry))

            assertArrayEquals(preview, restored.data)
            assertEquals("image/webp", restored.mimeType)
        }

    @Test
    fun `trimming history removes the original image file`() =
        runBlocking {
            val imageStorage = newImageStorage()
            val repo = repositoryWithInMemoryDb(initialLimit = 10, imageStorage = imageStorage)
            repo.addImageEntry(byteArrayOf(1), "image/png", ClipboardSource.LOCAL)
            val trimmedFileName =
                checkNotNull(
                    repo.history
                        .first()
                        .single()
                        .imageFileName,
                )

            repeat(10) { index -> repo.addEntry("newer-$index", ClipboardSource.LOCAL) }

            assertNull(imageStorage.read(trimmedFileName))
        }
}
