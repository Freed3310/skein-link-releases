package com.skeinlink.features.clipboard.history

import android.content.Context
import androidx.room.Room
import androidx.test.core.app.ApplicationProvider
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.io.File
import java.util.concurrent.atomic.AtomicInteger

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class ClipboardReplayLedgerTest {
    private val context: Context = ApplicationProvider.getApplicationContext()

    @Test
    fun `history bump and trim do not forget a processed event`() =
        runBlocking {
            val db = Room.inMemoryDatabaseBuilder(context, ClipboardDatabase::class.java).build()
            val counter = AtomicInteger()
            val history =
                ClipboardHistoryRepository(
                    dao = db.clipboardHistoryDao(),
                    settings = ClipboardHistorySettings(context),
                    idGenerator = { "id-${counter.incrementAndGet()}" },
                    clock = { counter.incrementAndGet().toLong() },
                    imageStorage =
                        ClipboardHistoryImageStorage(
                            File(context.cacheDir, "replay-history-images-${System.nanoTime()}"),
                        ),
                )
            val ledger = ClipboardReplayLedger(db.clipboardReplayDao(), clock = { 1L })
            history.setLimit(10)

            assertTrue(ledger.markIfNew("mac-1", "remote-1"))
            history.addEntry("same text", ClipboardSource.REMOTE, "mac-1", "remote-1")
            history.addEntry("same text", ClipboardSource.LOCAL, eventId = "local-2")
            repeat(20) { history.addEntry("later-$it", ClipboardSource.LOCAL, eventId = "local-$it") }

            assertFalse(ledger.markIfNew("mac-1", "remote-1"))
            db.close()
        }

    @Test
    fun `clearing pairing scope allows the same id for a newly paired peer`() =
        runBlocking {
            val db = Room.inMemoryDatabaseBuilder(context, ClipboardDatabase::class.java).build()
            val ledger = ClipboardReplayLedger(db.clipboardReplayDao(), clock = { 1L })
            assertTrue(ledger.markIfNew("mac-1", "event-1"))

            ledger.clear()

            assertTrue(ledger.markIfNew("mac-1", "event-1"))
            db.close()
        }
}
