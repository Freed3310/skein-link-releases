package com.skeinlink.features.clipboard.history

import android.content.Context
import androidx.room.Room
import androidx.test.core.app.ApplicationProvider
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.io.File
import java.util.UUID

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class ClipboardHistoryPinTest {
    private val context: Context = ApplicationProvider.getApplicationContext()

    private suspend fun withRepository(
        block: suspend (ClipboardHistoryRepository, ClipboardDatabase, ClipboardHistoryImageStorage) -> Unit,
    ) {
        val database = Room.inMemoryDatabaseBuilder(context, ClipboardDatabase::class.java).build()
        val directory = File(context.cacheDir, "history-pins-${UUID.randomUUID()}")
        val storage = ClipboardHistoryImageStorage(directory)
        var timestamp = 100L
        val repository =
            ClipboardHistoryRepository(
                database.clipboardHistoryDao(),
                ClipboardHistorySettings(context),
                clock = { timestamp++ },
                thumbnailGenerator = { byteArrayOf(9) },
                imageStorage = storage,
            )
        try {
            repository.setLimit(10)
            block(repository, database, storage)
        } finally {
            database.close()
            directory.deleteRecursively()
        }
    }

    @Test
    fun `pins sort before new copies and survive trimming and limit changes`() =
        runBlocking {
            withRepository { repo, _, _ ->
                repo.addEntry("first pin", ClipboardSource.LOCAL)
                val first = repo.history.first().single()
                repo.setPinned(first.id, true)
                repo.addEntry("latest pin", ClipboardSource.LOCAL)
                val latest = repo.history.first().first { !it.isPinned }
                repo.setPinned(latest.id, true)
                repo.setLimit(20)
                repeat(25) { repo.addEntry("ordinary-$it", ClipboardSource.LOCAL) }
                repo.setLimit(10)
                val entries = repo.history.first()
                assertEquals(listOf("latest pin", "first pin"), entries.take(2).map { it.text })
                assertEquals(10, entries.count { !it.isPinned })
            }
        }

    @Test
    fun `recopy bumps metadata without losing pin or adding duplicate`() =
        runBlocking {
            withRepository { repo, _, _ ->
                repo.addEntry("pinned", ClipboardSource.LOCAL)
                repo.setPinned(
                    repo.history
                        .first()
                        .single()
                        .id,
                    true,
                )
                val pinnedAt =
                    repo.history
                        .first()
                        .single()
                        .pinnedAt
                repeat(20) {
                    repo.addEntry("pinned", ClipboardSource.REMOTE, eventId = "copy-$it")
                }
                val entry = repo.history.first().single()
                assertEquals(pinnedAt, entry.pinnedAt)
                assertEquals("copy-19", entry.eventId)
            }
        }

    @Test
    fun `clear keeps pinned text and exact image original copyable`() =
        runBlocking {
            withRepository { repo, _, storage ->
                repo.addEntry("keep", ClipboardSource.LOCAL)
                repo.setPinned(
                    repo.history
                        .first()
                        .single()
                        .id,
                    true,
                )
                val original = byteArrayOf(1, 2, 3, 4)
                repo.addImageEntry(original, "image/png", ClipboardSource.REMOTE)
                val image = repo.history.first().first { !it.isPinned }
                repo.setPinned(image.id, true)
                repeat(15) { repo.addEntry("ordinary-$it", ClipboardSource.LOCAL) }
                repo.clearUnpinned()
                assertEquals(2, repo.history.first().size)
                repeat(10) {
                    assertArrayEquals(original, checkNotNull(repo.readImage(image)).data)
                }
                assertArrayEquals(original, storage.read(checkNotNull(image.imageFileName)))
                repo.clearAll()
                assertTrue(repo.history.first().isEmpty())
                assertTrue(storage.read(checkNotNull(image.imageFileName)) == null)
            }
        }

    @Test
    fun `unpin makes the old entry eligible for ordinary history limit`() =
        runBlocking {
            withRepository { repo, _, _ ->
                repo.addEntry("old", ClipboardSource.LOCAL)
                val entry = repo.history.first().single()
                repo.setPinned(entry.id, true)
                repeat(10) { repo.addEntry("new-$it", ClipboardSource.LOCAL) }
                repo.setPinned(entry.id, false)
                assertEquals(10, repo.history.first().size)
                assertFalse(repo.history.first().any { it.id == entry.id })
            }
        }

    private fun createLegacyDatabase(name: String) {
        context.openOrCreateDatabase(name, Context.MODE_PRIVATE, null).use { legacy ->
            legacy.execSQL(
                """
                CREATE TABLE clipboard_history (
                  id TEXT NOT NULL PRIMARY KEY, text TEXT NOT NULL,
                  contentType TEXT NOT NULL DEFAULT 'TEXT', imagePreview BLOB,
                  imageFileName TEXT, imageMimeType TEXT, source TEXT NOT NULL,
                  createdAt INTEGER NOT NULL, originDeviceId TEXT, eventId TEXT
                )
                """.trimIndent(),
            )
            legacy.execSQL("CREATE UNIQUE INDEX index_clipboard_history_text ON clipboard_history(text)")
            legacy.execSQL("CREATE UNIQUE INDEX index_clipboard_history_eventId ON clipboard_history(eventId)")
            legacy.execSQL(
                """
                CREATE TABLE clipboard_replay_events (
                  originDeviceId TEXT NOT NULL, eventId TEXT NOT NULL, recordedAt INTEGER NOT NULL,
                  PRIMARY KEY(originDeviceId, eventId)
                )
                """.trimIndent(),
            )
            legacy.execSQL(
                "INSERT INTO clipboard_history (id,text,source,createdAt) VALUES ('text','legacy','LOCAL',1)",
            )
            legacy.execSQL(
                """
                INSERT INTO clipboard_history
                  (id,text,contentType,imagePreview,imageFileName,imageMimeType,source,createdAt)
                VALUES ('image','image-key','IMAGE',X'0102','original.bin','image/png','REMOTE',2)
                """.trimIndent(),
            )
            legacy.version = 4
        }
    }

    @Test
    fun `migration from v4 preserves text and image references and pins persist after reopen`() =
        runBlocking {
            val name = "history-pin-migration-${UUID.randomUUID()}.db"
            try {
                createLegacyDatabase(name)
                val migrated =
                    Room
                        .databaseBuilder(context, ClipboardDatabase::class.java, name)
                        .addMigrations(ClipboardDatabase.MIGRATION_4_5)
                        .build()
                try {
                    val entries = migrated.clipboardHistoryDao().observeAll().first()
                    assertEquals(2, entries.size)
                    assertTrue(entries.none { it.isPinned })
                    assertEquals("original.bin", entries.first().imageFileName)
                    migrated.clipboardHistoryDao().setPinned("text", true, 3L)
                } finally {
                    migrated.close()
                }
                val reopened = Room.databaseBuilder(context, ClipboardDatabase::class.java, name).build()
                try {
                    val entries = reopened.clipboardHistoryDao().observeAll().first()
                    assertEquals("text", entries.first().id)
                    assertTrue(entries.first().isPinned)
                } finally {
                    reopened.close()
                }
            } finally {
                context.deleteDatabase(name)
            }
        }
}
