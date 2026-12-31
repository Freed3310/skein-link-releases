package com.skeinlink.features.files

import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.io.File
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class SyncFolderBatchVerificationTest {
    @Test
    fun `external edit before verification keeps baseline and batch id uncommitted and allows retry`() =
        runBlocking {
            val provider = provider()
            val settings = SyncFolderSettingsStore.getInstance(provider.app)
            settings.selectDirectory(provider.tree)
            val manager = SyncFolderManager(provider.app)
            val file = incomingPackage(provider)
            var edited = false
            provider.beforeOpen = { id, mode ->
                if (!edited && mode == "r" && id.endsWith("/second.txt")) {
                    edited = true
                    provider.write("note.txt", "external")
                }
            }
            assertTrue(runCatching { manager.applyPackage(file, "Mac") }.exceptionOrNull() is IllegalStateException)
            assertUncommitted(provider)
            assertEquals("external", provider.directory.resolve("note.txt").readText())
            provider.beforeOpen = null
            assertTrue(manager.applyPackage(file, "Mac"))
            assertEquals("external", provider.directory.resolve("note.txt").readText())
            val conflict =
                provider.directory
                    .listFiles()!!
                    .single { it.name.contains("конфликт") }
            assertEquals("new", conflict.readText())
            val baseline = provider.app.filesDir.resolve("sync-folder/baseline.cbor")
            val ledger = provider.app.getSharedPreferences("sync_folder_ledger", 0).all
            assertTrue(baseline.exists())
            assertTrue(ledger.isNotEmpty())
        }

    @Test
    fun `disable during final verification stops the next hash and cannot acknowledge the batch`() =
        runBlocking {
            val provider = provider()
            val settings = SyncFolderSettingsStore.getInstance(provider.app)
            settings.selectDirectory(provider.tree)
            val manager = SyncFolderManager(provider.app)
            val file = incomingPackage(provider)
            var noteReads = 0
            var secondReads = 0
            var disabled: Job? = null
            provider.beforeOpen = { id, mode ->
                if (mode == "r") {
                    if (id.endsWith("/second.txt")) secondReads++
                    if (id.endsWith("/note.txt") && ++noteReads == 2) disabled = manager.disable()
                }
            }
            assertTrue(runCatching { manager.applyPackage(file, "Mac") }.exceptionOrNull() is CancellationException)
            checkNotNull(disabled).join()
            assertEquals(1, secondReads)
            assertUncommitted(provider)
            assertFalse(settings.settings.value.enabled)
            assertEquals("new", provider.directory.resolve("note.txt").readText())
        }

    private fun assertUncommitted(provider: SyncFolderProviderFixture) {
        val baseline = provider.app.filesDir.resolve("sync-folder/baseline.cbor")
        val ledger = provider.app.getSharedPreferences("sync_folder_ledger", 0).all
        assertFalse(baseline.exists())
        assertTrue(ledger.isEmpty())
    }

    private fun provider() =
        SyncFolderProviderFixture().apply {
            install()
            notifying = false
            write("note.txt", "new")
            write("second.txt", "new")
        }

    private fun incomingPackage(provider: SyncFolderProviderFixture): File {
        val entries =
            listOf("note.txt", "second.txt").map { path ->
                Message.SyncFolderEntry(path, 3, 1000, "new".byteInputStream().use(::sha256Hex), versionId = "version")
            }
        return provider.app.cacheDir.resolve("incoming.skeinsync").also { file ->
            ZipOutputStream(file.outputStream()).use { zip ->
                zip.putNextEntry(ZipEntry("manifest.cbor"))
                zip.write(MessageCodec.encode(Message.SyncFolderBatch("batch-verify", "mac", 1000, entries)))
                zip.closeEntry()
                entries.indices.forEach { index ->
                    zip.putNextEntry(ZipEntry("payload/$index"))
                    zip.write("new".toByteArray())
                    zip.closeEntry()
                }
            }
        }
    }
}
