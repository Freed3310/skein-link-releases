package com.skeinlink.app

import android.app.Application
import android.content.Context
import androidx.test.core.app.ApplicationProvider
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.DeviceType
import com.skeinlink.core.protocol.Message
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.util.UUID

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], application = Application::class)
@OptIn(kotlinx.coroutines.ExperimentalCoroutinesApi::class)
class DocumentCancellationTest {
    private val context: Context = ApplicationProvider.getApplicationContext()

    private fun peer(id: String) = DeviceInfo(id, "Test Mac", DeviceType.MAC, "127.0.0.1", 1, "test", 1, 1, true)

    private fun request() =
        Message.RemoteScanRequest(UUID.randomUUID().toString(), System.currentTimeMillis() + 600000, "document")

    @Test fun `wrong peer and stale cancellation do not close the current scanner`() =
        runTest {
            val cancelled = mutableListOf<String>()
            val controller = RemoteScanController(context, backgroundScope, {}, { _, _, _, _ -> true }, cancelled::add)
            val first = request()
            val second = request()
            try {
                controller.handle(first, peer("paired"))
                controller.handle(first.copy(mode = "cancel_document"), peer("other"))
                assertEquals(first.requestId, DocumentScanSession.requestId.value)
                controller.handle(second, peer("paired"))
                controller.handle(first.copy(mode = "cancel_document"), peer("paired"))
                assertEquals(second.requestId, DocumentScanSession.requestId.value)
                controller.handle(second.copy(mode = "cancel_document"), peer("paired"))
                assertNull(DocumentScanSession.requestId.value)
                assertEquals(listOf(first.requestId, second.requestId), cancelled)
            } finally {
                controller.close()
            }
        }

    @Test fun `cancellation arriving during file handoff also cancels the queued PDF`() =
        runTest {
            val entered = CompletableDeferred<Unit>()
            val release = CompletableDeferred<Unit>()
            val cancelled = mutableListOf<String>()
            val results = mutableListOf<Message.RemoteScanResult>()
            val controller =
                RemoteScanController(context, backgroundScope, { results.add(it) }, { _, _, _, _ ->
                    entered.complete(Unit)
                    release.await()
                    true
                }, cancelled::add)
            val request = request()
            val file = requireNotNull(documentScanFile(context, request.requestId))
            try {
                controller.handle(request, peer("paired"))
                file.parentFile?.mkdirs()
                file.writeText("isolated test transfer")
                val handoff = launch { controller.completeDocument(request.requestId) }
                entered.await()
                val cancellation = launch { controller.handle(request.copy(mode = "cancel_document"), peer("paired")) }
                runCurrent()
                assertTrue(cancelled.isEmpty())
                release.complete(Unit)
                handoff.join()
                cancellation.join()
                assertEquals(listOf(request.requestId), cancelled)
                assertNull(DocumentScanSession.requestId.value)
                assertTrue(results.any { it.requestId == request.requestId && it.kind == "document" })
            } finally {
                controller.close()
                file.delete()
            }
        }
}
