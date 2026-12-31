package com.skeinlink.features.files

import android.provider.DocumentsContract
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.DeviceType
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import com.skeinlink.core.transport.TransportKind
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.selects.select
import kotlinx.coroutines.withTimeout
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.zip.ZipEntry
import java.util.zip.ZipFile
import java.util.zip.ZipOutputStream

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class SyncFolderLifecycleTest {
    @Test
    fun `selection returns while old scan is blocked and old package cannot upload`() =
        runBlocking {
            val provider =
                SyncFolderProviderFixture().apply {
                    install()
                    notifying = false
                }
            provider.write("old.txt", "old")
            provider.write("new/new.txt", "new")
            val settings = SyncFolderSettingsStore.getInstance(provider.app)
            settings.selectDirectory(provider.tree)
            val entered = CompletableDeferred<Unit>()
            val release = CountDownLatch(1)
            val first = AtomicBoolean(true)
            provider.beforeList = {
                if (first.compareAndSet(true, false)) {
                    entered.complete(Unit)
                    check(release.await(5, TimeUnit.SECONDS))
                }
            }
            val sent = CompletableDeferred<Unit>()
            val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
            val manager = SyncFolderManager(provider.app, { _, _, _ -> sent.complete(Unit) })
            scope.launch { manager.run(device(), "phone", MutableStateFlow(TransportKind.LAN)) }
            try {
                withTimeout(3000) { entered.await() }
                val next = DocumentsContract.buildTreeDocumentUri(provider.tree.authority, "root/new")
                val selection = manager.selectDirectory(next)
                assertFalse(selection.isCompleted)
                assertEquals(provider.tree.toString(), settings.settings.value.treeUri)
                val disabled = manager.disable()
                release.countDown()
                withTimeout(3000) {
                    selection.join()
                    disabled.join()
                }
                assertFalse(settings.settings.value.enabled)
                assertFalse(sent.isCompleted)
                assertFalse(
                    provider.app.filesDir
                        .resolve("sync-folder/baseline.cbor")
                        .exists(),
                )
            } finally {
                release.countDown()
                scope.cancel()
            }
        }

    @Test
    fun `late upload result cannot recreate baseline after disable`() =
        runBlocking {
            val provider =
                SyncFolderProviderFixture().apply {
                    install()
                    notifying = false
                }
            provider.write("old.txt", "old")
            val settings = SyncFolderSettingsStore.getInstance(provider.app)
            settings.selectDirectory(provider.tree)
            val entered = CompletableDeferred<Unit>()
            val finish = CountDownLatch(1)
            val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
            val manager =
                SyncFolderManager(provider.app, { _, _, _ ->
                    entered.complete(Unit)
                    check(finish.await(5, TimeUnit.SECONDS))
                })
            val run = scope.launch { manager.run(device(), "phone", MutableStateFlow(TransportKind.LAN)) }
            try {
                withTimeout(3000) { entered.await() }
                withTimeout(3000) { manager.disable().join() }
                finish.countDown()
                run.cancel()
                withTimeout(3000) { run.join() }
                assertFalse(
                    provider.app.filesDir
                        .resolve("sync-folder/baseline.cbor")
                        .exists(),
                )
                assertFalse(manager.status.value.enabled)
                assertEquals(null, manager.status.value.lastSyncedAt)
                assertTrue(provider.directory.resolve("old.txt").exists())
            } finally {
                finish.countDown()
                scope.cancel()
            }
        }

    @Test
    fun `new folder uploads only its own files after old scan finishes`() =
        runBlocking {
            val provider =
                SyncFolderProviderFixture().apply {
                    install()
                    notifying = false
                }
            provider.write("old.txt", "old")
            provider.write("new/new.txt", "new")
            val settings = SyncFolderSettingsStore.getInstance(provider.app)
            settings.selectDirectory(provider.tree)
            val entered = CompletableDeferred<Unit>()
            val release = CountDownLatch(1)
            val first = AtomicBoolean(true)
            provider.beforeList = {
                if (first.compareAndSet(true, false)) {
                    entered.complete(Unit)
                    check(release.await(5, TimeUnit.SECONDS))
                }
            }
            val uploaded = CompletableDeferred<List<String>>()
            val manager =
                SyncFolderManager(provider.app, { _, file, _ ->
                    ZipFile(file).use { archive ->
                        val bytes = archive.getInputStream(archive.getEntry("manifest.cbor")).use { it.readBytes() }
                        val manifest = MessageCodec.decode(bytes) as Message.SyncFolderBatch
                        uploaded.complete(manifest.entries.map { it.relativePath })
                    }
                })
            val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
            val run = scope.launch { manager.run(device(), "phone", MutableStateFlow(TransportKind.LAN)) }
            try {
                withTimeout(3000) { entered.await() }
                val next = DocumentsContract.buildTreeDocumentUri(provider.tree.authority, "root/new")
                val selection = manager.selectDirectory(next)
                assertFalse(selection.isCompleted)
                release.countDown()
                withTimeout(3000) { selection.join() }
                assertEquals(next.toString(), settings.settings.value.treeUri)
                assertEquals(listOf("new.txt"), withTimeout(3000) { uploaded.await() })
            } finally {
                release.countDown()
                scope.cancel()
                withTimeout(3000) { run.join() }
            }
        }

    @Test
    fun `disable during publication finishes current file but does not apply next or confirm batch`() =
        runBlocking {
            val provider =
                SyncFolderProviderFixture().apply {
                    install()
                    notifying = false
                    write("note.txt", "old")
                }
            val settings = SyncFolderSettingsStore.getInstance(provider.app)
            settings.selectDirectory(provider.tree)
            val file = incomingPackage(provider)
            val entered = CompletableDeferred<Unit>()
            val release = CountDownLatch(1)
            provider.afterRename = {
                entered.complete(Unit)
                check(release.await(5, TimeUnit.SECONDS))
            }
            val manager = SyncFolderManager(provider.app)
            val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
            val applying = scope.async { manager.applyPackage(file, "Mac") }
            try {
                withTimeout(3000) {
                    select {
                        entered.onAwait { }
                        applying.onAwait { error("Publication completed before the barrier") }
                    }
                }
                val disabled = manager.disable()
                assertFalse(disabled.isCompleted)
                assertTrue(settings.settings.value.enabled)
                release.countDown()
                withTimeout(3000) {
                    applying.join()
                    disabled.join()
                }
                assertTrue(runCatching { applying.await() }.exceptionOrNull() is CancellationException)
                assertEquals("new", provider.directory.resolve("note.txt").readText())
                assertFalse(provider.directory.resolve("second.txt").exists())
                assertFalse(
                    provider.app.filesDir
                        .resolve("sync-folder/baseline.cbor")
                        .exists(),
                )
                assertTrue(
                    provider.app
                        .getSharedPreferences("sync_folder_ledger", 0)
                        .all
                        .isEmpty(),
                )
                assertFalse(settings.settings.value.enabled)
            } finally {
                release.countDown()
                scope.cancel()
                withTimeout(3000) { applying.join() }
            }
        }

    private fun incomingPackage(provider: SyncFolderProviderFixture): java.io.File {
        val entries =
            listOf("note.txt", "second.txt").map { path ->
                Message.SyncFolderEntry(
                    path,
                    3,
                    1000,
                    "new".byteInputStream().use(::sha256Hex),
                    if (path == "note.txt") "old".byteInputStream().use(::sha256Hex) else null,
                    "version-${path.substringBefore('.')}",
                )
            }
        val file = provider.app.cacheDir.resolve("incoming.skeinsync")
        ZipOutputStream(file.outputStream()).use { zip ->
            zip.putNextEntry(ZipEntry("manifest.cbor"))
            zip.write(MessageCodec.encode(Message.SyncFolderBatch("batch-apply", "mac", 1000, entries)))
            zip.closeEntry()
            entries.indices.forEach { index ->
                zip.putNextEntry(ZipEntry("payload/$index"))
                zip.write("new".toByteArray())
                zip.closeEntry()
            }
        }
        return file
    }

    private fun device() = DeviceInfo("mac", "Mac", DeviceType.MAC, "localhost", 1, "pin", 1, 1, false)
}
