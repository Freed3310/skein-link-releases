package com.skeinlink.features.files

import android.content.Context
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.DeviceType
import com.skeinlink.core.protocol.Message
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.cancel
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config
import org.robolectric.util.ReflectionHelpers
import java.io.File

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class BrowserMediaValidationTest {
    @Test
    fun `silent browser request rejects mislabeled media before creating a transfer`() =
        runBlocking {
            val context: Context = RuntimeEnvironment.getApplication()
            val manager =
                ReflectionHelpers.callConstructor(
                    FileTransferManager::class.java,
                    ReflectionHelpers.ClassParameter.from(Context::class.java, context),
                )
            val source = context.cacheDir.resolve("mislabeled.jpg")
            source.writeBytes(byteArrayOf(0, 0, 0, 28) + "ftypisom".toByteArray())
            try {
                val media = BrowserFile(source, source.name, "image/jpeg", source.length())
                val request = Message.StorageDownloadRequest("request", "transfer", "entry", silent = true)
                val result = CompletableDeferred<Message.StorageDownloadResult>()
                val device = DeviceInfo("peer", "Mac", DeviceType.MAC, "localhost", 1234, "pin", 1, 1, false)
                manager.uploadFromBrowser(request, media, device) { result.complete(it) }
                val rejected = withTimeout(5_000) { result.await() }
                assertFalse(rejected.success)
                assertEquals("invalid_media_type", rejected.error)
                assertTrue(manager.items.value.isEmpty())
                assertTrue(source.isFile)
                assertNull(rejectedBrowserMedia(request.copy(silent = false), media))
            } finally {
                ReflectionHelpers.getField<CoroutineScope>(manager, "scope").cancel()
                source.delete()
            }
        }

    @Test
    fun `MP4 mislabeled as JPEG is rejected while real photos and videos are accepted`() {
        val file = File.createTempFile("skein-media-header", ".jpg")
        try {
            file.writeBytes(byteArrayOf(0, 0, 0, 28) + "ftypisom".toByteArray() + byteArrayOf(0, 2, 0, 0))
            val media = BrowserFile(file, "camera.jpg", "image/jpeg", file.length())
            assertFalse(hasMatchingMediaHeader(media))
            assertTrue(hasMatchingMediaHeader(media.copy(mimeType = "video/mp4")))
            file.writeBytes(byteArrayOf(0xff.toByte(), 0xd8.toByte(), 0xff.toByte(), 0xe0.toByte()))
            assertTrue(hasMatchingMediaHeader(media))
            assertFalse(hasMatchingMediaHeader(media.copy(mimeType = "video/mp4")))
            file.writeBytes(listOf(0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a).map(Int::toByte).toByteArray())
            assertTrue(hasMatchingMediaHeader(media.copy(mimeType = "image/png")))
            assertFalse(hasMatchingMediaHeader(media.copy(mimeType = "video/mp4")))
            file.writeBytes(byteArrayOf(0, 0, 0, 24) + "ftypheic".toByteArray())
            assertTrue(hasMatchingMediaHeader(media.copy(mimeType = "image/heic")))
        } finally {
            file.delete()
        }
    }
}
