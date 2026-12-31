package com.skeinlink.features.files

import android.content.Intent
import android.net.Uri
import android.os.Environment
import androidx.core.content.FileProvider
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import org.robolectric.util.ReflectionHelpers

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class ReceivedFileChooserTest {
    @Before
    fun resetProviderCache() {
        val cache = ReflectionHelpers.getStaticField<MutableMap<String, Any>>(FileProvider::class.java, "sCache")
        synchronized(cache) { cache.clear() }
    }

    @Test
    fun `received APK gets system chooser with exact MIME and read grant`() {
        val item =
            FileTransferItem(
                id = "file-1",
                fileName = "demo.apk",
                mimeType = DEFAULT_MIME_TYPE,
                sizeBytes = 10,
                direction = FileTransferDirection.RECEIVED,
                peerName = "Mac",
                progress = 1f,
                state = FileTransferState.COMPLETED,
                timestamp = 1,
                localUri = "content://test.provider/demo.apk",
            )

        val chooser = receivedFileChooser(RuntimeEnvironment.getApplication(), item)
        assertNotNull(chooser)
        assertEquals(Intent.ACTION_CHOOSER, chooser?.action)
        val view = chooser?.getParcelableExtra(Intent.EXTRA_INTENT, Intent::class.java)
        assertEquals(Intent.ACTION_VIEW, view?.action)
        assertEquals("application/vnd.android.package-archive", view?.type)
        assertTrue(view!!.flags and Intent.FLAG_GRANT_READ_URI_PERMISSION != 0)
        assertNull(
            receivedFileChooser(RuntimeEnvironment.getApplication(), item.copy(direction = FileTransferDirection.SENT)),
        )
    }

    @Test
    fun `sent file from shared storage opens with content URI and read grant`() {
        val context = RuntimeEnvironment.getApplication()
        val photo = Environment.getExternalStorageDirectory().resolve("DCIM/Camera/skein-viewer-test.jpg")
        photo.parentFile?.mkdirs()
        photo.writeText("photo")
        try {
            val item =
                FileTransferItem(
                    id = "sent-1",
                    fileName = photo.name,
                    mimeType = "image/jpeg",
                    sizeBytes = photo.length(),
                    direction = FileTransferDirection.SENT,
                    peerName = "Mac",
                    progress = 1f,
                    state = FileTransferState.COMPLETED,
                    timestamp = 1,
                    localUri = Uri.fromFile(photo).toString(),
                )

            openTransferLocation(context, item)

            val viewer = shadowOf(context).nextStartedActivity
            assertEquals(Intent.ACTION_VIEW, viewer.action)
            assertEquals("content", viewer.data?.scheme)
            assertTrue(viewer.flags and Intent.FLAG_GRANT_READ_URI_PERMISSION != 0)
            val opened = context.contentResolver.openInputStream(requireNotNull(viewer.data))
            assertEquals("photo", opened?.bufferedReader()?.use { it.readText() })
        } finally {
            photo.delete()
        }
    }

    @Test
    fun `received file URI uses content URI in chooser`() {
        val context = RuntimeEnvironment.getApplication()
        val photo = Environment.getExternalStorageDirectory().resolve("DCIM/Camera/skein-received-test.jpg")
        photo.parentFile?.mkdirs()
        photo.writeText("photo")
        try {
            val item =
                FileTransferItem(
                    id = "received-1",
                    fileName = photo.name,
                    mimeType = "image/jpeg",
                    sizeBytes = photo.length(),
                    direction = FileTransferDirection.RECEIVED,
                    peerName = "Mac",
                    progress = 1f,
                    state = FileTransferState.COMPLETED,
                    timestamp = 1,
                    localUri = Uri.fromFile(photo).toString(),
                )

            val chooser = requireNotNull(receivedFileChooser(context, item))
            val viewer = chooser.getParcelableExtra(Intent.EXTRA_INTENT, Intent::class.java)
            assertEquals("content", viewer?.data?.scheme)
            assertTrue(viewer!!.flags and Intent.FLAG_GRANT_READ_URI_PERMISSION != 0)
        } finally {
            photo.delete()
        }
    }
}
