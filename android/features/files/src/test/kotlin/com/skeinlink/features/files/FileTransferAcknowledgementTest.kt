package com.skeinlink.features.files

import android.app.NotificationChannel
import android.app.NotificationManager
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.DeviceType
import com.skeinlink.core.protocol.Message
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config
import java.io.ByteArrayOutputStream
import java.net.HttpURLConnection
import java.net.URL

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class FileTransferAcknowledgementTest {
    private val device = DeviceInfo("mac", "Mac", DeviceType.MAC, "localhost", 1234, "pin", 1, 1, false)

    @Test
    fun `zero byte file is posted until receiver confirms publication`() =
        runTest {
            assertUploadRequests(ByteArray(0), "false", listOf("HEAD", "POST"))
        }

    @Test
    fun `full checkpoint without completion must still publish`() =
        runTest {
            assertUploadRequests("payload".toByteArray(), "false", listOf("HEAD", "POST"))
            assertUploadRequests("payload".toByteArray(), null, listOf("HEAD", "POST"))
        }

    @Test
    fun `confirmed publication replays success without uploading again`() =
        runTest {
            assertUploadRequests("payload".toByteArray(), "true", listOf("HEAD"))
        }

    @Test
    fun `desktop preview transfers bytes without history or notifications and download remains visible`() =
        runTest {
            val context = RuntimeEnvironment.getApplication()
            val manager = context.getSystemService(NotificationManager::class.java)
            val channel = NotificationChannel("connection_v2", "Connection", NotificationManager.IMPORTANCE_NONE)
            manager.createNotificationChannel(channel)
            val history = FileTransferHistoryStore(context)
            val notifier = FileTransferNotifier(context)
            val source = context.cacheDir.resolve("fixture.txt").apply { writeText("preview fixture") }
            val file = BrowserFile(source, source.name, "text/plain", source.length())
            val requests = mutableListOf<FakeConnection>()
            for (type in listOf(DeviceType.MAC, DeviceType.WINDOWS)) {
                val peer = device.copy(deviceType = type, name = type.name)
                val client =
                    FileTransferClient(peer) { _, _ ->
                        FakeConnection(byteArrayOf(), "false").also(requests::add)
                    }
                val request = Message.StorageDownloadRequest("request", type.name, "entry", previewOnly = true)
                client.uploadBrowserFile(context, history, notifier, request, file, peer.name)
                assertEquals(listOf("HEAD", "POST"), requests.map { it.requestMethod })
                assertEquals(source.length().toInt(), requests.last().body.size())
                assertEquals(emptyList<FileTransferItem>(), history.items.value)
                assertEquals(0, manager.activeNotifications.size)
                requests.clear()
            }
            val download = Message.StorageDownloadRequest("request", "save", "entry")
            val client =
                FileTransferClient(device) { _, _ ->
                    FakeConnection(byteArrayOf(), "false").also(requests::add)
                }
            client.uploadBrowserFile(context, history, notifier, download, file, device.name)
            assertEquals(listOf("HEAD", "POST"), requests.map { it.requestMethod })
            assertEquals(source.length().toInt(), requests.last().body.size())
            val saved = FileTransferHistoryStore(context).items.value.single()
            assertEquals("save", saved.id)
            assertEquals(FileTransferState.COMPLETED, saved.state)
            val notification = manager.activeNotifications.single().notification
            assertEquals("file_transfers", notification.channelId)
            assertEquals(NotificationManager.IMPORTANCE_NONE, manager.getNotificationChannel(channel.id).importance)
            manager.cancelAll()
            val silent = download.copy(transferId = "import", silent = true)
            client.uploadBrowserFile(context, history, notifier, silent, file, device.name)
            val imported = history.items.value.first { it.id == "import" }
            assertEquals(FileTransferState.COMPLETED, imported.state)
            assertEquals(0, manager.activeNotifications.size)
        }

    private suspend fun assertUploadRequests(
        bytes: ByteArray,
        completed: String?,
        expected: List<String>,
    ) {
        val requests = mutableListOf<FakeConnection>()
        val client =
            FileTransferClient(device) { _, _ ->
                FakeConnection(bytes, completed).also(requests::add)
            }
        client.upload(
            FileMetadata("test.txt", "text/plain", bytes.size.toLong()),
            "stable-id",
            { bytes.inputStream() },
        ) {}
        assertEquals(expected, requests.map { it.requestMethod })
        requests.filter { it.requestMethod == "POST" }.forEach {
            assertEquals(bytes.size.toString(), it.getRequestProperty("X-Skein-Offset"))
            assertEquals(0, it.body.size())
        }
    }

    private class FakeConnection(
        private val bytes: ByteArray,
        private val completed: String?,
    ) : HttpURLConnection(URL("https://localhost/test")) {
        val body = ByteArrayOutputStream()

        override fun connect() = Unit

        override fun disconnect() = Unit

        override fun usingProxy(): Boolean = false

        override fun getOutputStream() = body

        override fun getResponseCode(): Int = if (requestMethod == "HEAD") 200 else 201

        override fun getHeaderField(name: String): String? =
            when (name) {
                "X-Skein-Offset" -> bytes.size.toString()
                "X-Skein-Prefix-SHA256" -> bytes.inputStream().use(::sha256Hex)
                "X-Skein-Completed" -> completed
                else -> null
            }
    }
}
