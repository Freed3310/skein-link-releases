package com.skeinlink.features.files

import android.content.Context
import android.net.Uri
import androidx.core.content.FileProvider
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.DeviceType
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config
import org.robolectric.shadows.ShadowLog
import org.robolectric.util.ReflectionHelpers
import java.io.File

@OptIn(ExperimentalCoroutinesApi::class)
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class OutgoingFileQueueTest {
    private val context: Context get() = RuntimeEnvironment.getApplication()
    private val device = DeviceInfo("mac", "Mac", DeviceType.MAC, "old-host", 1234, "pin", 1, 1, false)

    @Test
    fun `unreachable receiver stops after three attempts until resume or reconnect`() =
        runTest {
            val history = FileTransferHistoryStore(context)
            val scope = CoroutineScope(SupervisorJob() + StandardTestDispatcher(testScheduler))
            val source = context.cacheDir.resolve("offline.bin").apply { writeText("keep this snapshot") }
            var attempts = 0
            var sourceBytesRead = 0
            var reachable = false
            val ids = mutableSetOf<String>()
            try {
                val queue =
                    OutgoingFileQueue(context, history, scope, Mutex()) { _, id, prepared, _, _ ->
                        ids += id
                        attempts++
                        sourceBytesRead += prepared.openInput().use { it.read(ByteArray(4)) }
                        if (!reachable) throw java.net.ConnectException("receiver offline")
                    }
                queue.enqueue(listOf(Uri.fromFile(source)), device)
                queue.setRoute(device)
                advanceTimeBy(24 * 60 * 60 * 1000L)
                runCurrent()
                assertEquals(3, attempts)
                assertEquals(12, sourceBytesRead)
                advanceTimeBy(24 * 60 * 60 * 1000L)
                runCurrent()
                assertEquals(3, attempts)
                assertEquals(12, sourceBytesRead)
                val paused = history.items.value.single()
                assertEquals(FileTransferState.PAUSED, paused.state)
                val id = paused.id
                assertTrue(queue.resume(id))
                advanceTimeBy(24 * 60 * 60 * 1000L)
                runCurrent()
                assertEquals(6, attempts)
                reachable = true
                queue.setRoute(null)
                queue.setRoute(device)
                runCurrent()
                assertEquals(7, attempts)
                assertEquals(setOf(id), ids)
                val completed = history.items.value.single()
                assertEquals(FileTransferState.COMPLETED, completed.state)
            } finally {
                scope.cancel()
            }
        }

    @Test
    fun `resume of one exhausted upload leaves other uploads asleep`() =
        runTest {
            val history = FileTransferHistoryStore(context)
            val scope = CoroutineScope(SupervisorJob() + StandardTestDispatcher(testScheduler))
            val first = context.cacheDir.resolve("one.bin").apply { writeText("one") }
            val second = context.cacheDir.resolve("two.bin").apply { writeText("two") }
            val attempts = mutableMapOf<String, Int>()
            try {
                val queue =
                    OutgoingFileQueue(context, history, scope, Mutex()) { _, id, _, _, _ ->
                        attempts[id] = attempts.getOrDefault(id, 0) + 1
                        throw java.net.ConnectException("receiver offline")
                    }
                queue.enqueue(listOf(Uri.fromFile(first), Uri.fromFile(second)), device)
                queue.setRoute(device)
                advanceTimeBy(24 * 60 * 60 * 1000L)
                runCurrent()
                assertEquals(2, attempts.size)
                assertTrue(attempts.values.all { it == 3 })
                val id = attempts.keys.first()
                assertTrue(queue.resume(id))
                advanceTimeBy(24 * 60 * 60 * 1000L)
                runCurrent()
                assertEquals(6, attempts.getValue(id))
                assertEquals(3, attempts.filterKeys { it != id }.values.single())
            } finally {
                scope.cancel()
            }
        }

    @Before
    fun resetProviderCache() {
        val cache = ReflectionHelpers.getStaticField<MutableMap<String, Any>>(FileProvider::class.java, "sCache")
        synchronized(cache) { cache.clear() }
    }

    @Test
    @Suppress("LongMethod")
    fun `offline snapshot survives restart original deletion and sends only to matching peer`() =
        runTest {
            val history = FileTransferHistoryStore(context)
            val firstScope = CoroutineScope(SupervisorJob() + StandardTestDispatcher(testScheduler))
            var sent = 0
            val original = context.cacheDir.resolve("original.txt").apply { writeText("snapshot") }
            val queue = OutgoingFileQueue(context, history, firstScope, Mutex()) { _, _, _, _, _ -> sent++ }
            queue.enqueue(listOf(Uri.fromFile(original)), device)
            runCurrent()
            val queued = history.items.value.single()
            assertEquals(
                ShadowLog.getLogs().joinToString("\n") {
                    "${it.msg} ${it.throwable}"
                },
                FileTransferState.WAITING,
                queued.state,
            )
            assertEquals(0, sent)
            assertEquals("snapshot", File(requireNotNull(queued.sourcePath)).readText())
            original.delete()
            firstScope.cancel()
            runCurrent()

            val restored = FileTransferHistoryStore(context)
            val secondScope = CoroutineScope(SupervisorJob() + StandardTestDispatcher(testScheduler))
            try {
                val resumed =
                    OutgoingFileQueue(context, restored, secondScope, Mutex()) { peer, id, source, _, progress ->
                        assertEquals("new-host", peer.host)
                        assertEquals(queued.id, id)
                        assertEquals("snapshot", source.openInput().bufferedReader().use { it.readText() })
                        sent++
                        progress(1f)
                    }
                val otherMac = device.copy(id = "another-mac")
                resumed.restore(otherMac)
                resumed.setRoute(otherMac)
                runCurrent()
                assertEquals(0, sent)
                assertEquals(
                    queued.id,
                    restored.items.value
                        .single()
                        .id,
                )
                assertEquals(
                    FileTransferState.WAITING,
                    restored.items.value
                        .single()
                        .state,
                )
                assertTrue(File(requireNotNull(queued.sourcePath)).isFile)
                resumed.restore(device)
                resumed.setRoute(device.copy(host = "new-host"))
                runCurrent()
                assertEquals(1, sent)
                assertEquals(
                    FileTransferState.COMPLETED,
                    restored.items.value
                        .single()
                        .state,
                )
                assertFalse(File(queued.sourcePath).exists())
            } finally {
                secondScope.cancel()
            }
        }

    @Test
    fun `document keeps request id deletes scanner copy and resumes durable snapshot`() =
        runTest {
            val history = FileTransferHistoryStore(context)
            val scope = CoroutineScope(SupervisorJob() + StandardTestDispatcher(testScheduler))
            val original = context.cacheDir.resolve("Scan.pdf").apply { writeText("%PDF-1.4\nfixture") }
            var sent = 0
            try {
                val queue =
                    OutgoingFileQueue(context, history, scope, Mutex()) { peer, id, source, _, _ ->
                        assertEquals(device.id, peer.id)
                        assertEquals("scan-request", id)
                        assertEquals("application/pdf", source.metadata.mimeType)
                        assertEquals("%PDF-1.4\nfixture", source.openInput().bufferedReader().use { it.readText() })
                        sent++
                    }
                queue.enqueueDocument(original, device, "scan-request")
                runCurrent()
                val item = history.items.value.single()
                assertEquals("scan-request", item.id)
                assertEquals(FileTransferState.WAITING, item.state)
                assertFalse(original.exists())
                assertTrue(File(requireNotNull(item.sourcePath)).isFile)
                queue.setRoute(device)
                runCurrent()
                assertEquals(1, sent)
                assertEquals(
                    FileTransferState.COMPLETED,
                    history.items.value
                        .single()
                        .state,
                )
                assertFalse(File(item.sourcePath).exists())
            } finally {
                scope.cancel()
            }
        }

    @Test
    fun `manual pause survives restart and cancellation never uploads`() =
        runTest {
            val original = context.cacheDir.resolve("paused.txt").apply { writeText("keep") }
            val first = CoroutineScope(SupervisorJob() + StandardTestDispatcher(testScheduler))
            val history = FileTransferHistoryStore(context)
            val queue = OutgoingFileQueue(context, history, first, Mutex()) { _, _, _, _, _ -> error("offline upload") }
            queue.enqueue(listOf(Uri.fromFile(original)), device)
            runCurrent()
            val item = history.items.value.single()
            queue.pause(item.id)
            first.cancel()
            runCurrent()
            val restored = FileTransferHistoryStore(context)
            assertEquals(
                FileTransferState.PAUSED,
                restored.items.value
                    .single()
                    .state,
            )
            val second = CoroutineScope(SupervisorJob() + StandardTestDispatcher(testScheduler))
            try {
                val resumed =
                    OutgoingFileQueue(context, restored, second, Mutex()) { _, _, _, _, _ -> error("paused upload") }
                resumed.restore(device)
                resumed.setRoute(device)
                runCurrent()
                assertEquals(
                    FileTransferState.PAUSED,
                    restored.items.value
                        .single()
                        .state,
                )
                assertTrue(resumed.cancel(item.id))
                runCurrent()
                assertEquals(
                    FileTransferState.CANCELLED,
                    restored.items.value
                        .single()
                        .state,
                )
                assertFalse(File(requireNotNull(item.sourcePath)).exists())
            } finally {
                second.cancel()
            }
        }

    @Test
    fun `rejected upload retains snapshot across restart until manual retry or cancel`() =
        runTest {
            val original = context.cacheDir.resolve("rejected.txt").apply { writeText("retry me") }
            val first = CoroutineScope(SupervisorJob() + StandardTestDispatcher(testScheduler))
            val history = FileTransferHistoryStore(context)
            val queue =
                OutgoingFileQueue(context, history, first, Mutex()) { _, _, _, _, _ ->
                    throw SecurityException("untrusted receiver")
                }
            queue.enqueue(listOf(Uri.fromFile(original)), device)
            queue.setRoute(device)
            runCurrent()
            val item = history.items.value.single()
            assertEquals(FileTransferState.FAILED, item.state)
            assertTrue(File(requireNotNull(item.sourcePath)).isFile)
            first.cancel()
            runCurrent()
            val restored = FileTransferHistoryStore(context)
            val second = CoroutineScope(SupervisorJob() + StandardTestDispatcher(testScheduler))
            try {
                var sent = 0
                val resumed =
                    OutgoingFileQueue(context, restored, second, Mutex()) { _, id, _, _, _ ->
                        assertNotEquals(item.id, id)
                        sent++
                    }
                resumed.restore(device)
                resumed.setRoute(device)
                runCurrent()
                assertEquals(0, sent)
                assertTrue(resumed.resume(item.id))
                runCurrent()
                assertEquals(1, sent)
                assertFalse(File(item.sourcePath).exists())
            } finally {
                second.cancel()
            }
        }

    @Test
    fun `legacy failed source retries manually and never deletes the original`() =
        runTest {
            val history = FileTransferHistoryStore(context)
            val original = context.cacheDir.resolve("legacy.txt").apply { writeText("legacy original") }
            val legacy =
                queuedUploadItem("legacy", Uri.fromFile(original), device).copy(
                    state = FileTransferState.FAILED,
                    sizeBytes = original.length(),
                    sourcePath = original.absolutePath,
                    peerId = null,
                )
            history.start(legacy)
            val scope = CoroutineScope(SupervisorJob() + StandardTestDispatcher(testScheduler))
            var sent = 0
            try {
                val queue =
                    OutgoingFileQueue(context, history, scope, Mutex()) { peer, id, source, _, _ ->
                        assertEquals(device.id, peer.id)
                        assertNotEquals(legacy.id, id)
                        assertEquals("legacy original", source.openInput().bufferedReader().use { it.readText() })
                        sent++
                    }
                queue.restore(device)
                queue.setRoute(device.copy(name = "Another Mac"))
                runCurrent()
                assertFalse(queue.resume(legacy.id))
                assertEquals(0, sent)
                queue.setRoute(device)
                assertTrue(queue.resume(legacy.id))
                runCurrent()
                assertEquals(1, sent)
                val previousState =
                    history.items.value
                        .first { it.id == legacy.id }
                        .state
                assertEquals(FileTransferState.CANCELLED, previousState)
                assertTrue(history.items.value.any { it.id != legacy.id && it.state == FileTransferState.COMPLETED })
                assertEquals("legacy original", original.readText())
            } finally {
                scope.cancel()
            }
        }

    @Test
    fun `history keeps all unfinished jobs and only twenty terminal rows`() {
        val history = FileTransferHistoryStore(context)
        repeat(35) { index -> history.start(queuedUploadItem("pending-$index", Uri.EMPTY, device)) }
        repeat(30) { index ->
            val id = "complete-$index"
            history.start(queuedUploadItem(id, Uri.EMPTY, device))
            history.complete(id)
        }
        val restored = FileTransferHistoryStore(context).items.value
        assertEquals(35, restored.count { it.state.isUnfinished })
        assertEquals(20, restored.count { it.state == FileTransferState.COMPLETED })
    }
}
