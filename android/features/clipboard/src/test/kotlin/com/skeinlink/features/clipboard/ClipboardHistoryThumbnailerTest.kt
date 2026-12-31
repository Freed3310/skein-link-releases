package com.skeinlink.features.clipboard

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.io.ByteArrayOutputStream

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class ClipboardHistoryThumbnailerTest {
    @Test
    fun `creates a decodable bounded preview with a 160px maximum edge`() {
        val bitmap = Bitmap.createBitmap(640, 320, Bitmap.Config.ARGB_8888)
        val source =
            ByteArrayOutputStream().use { output ->
                bitmap.compress(Bitmap.CompressFormat.PNG, 100, output)
                output.toByteArray()
            }

        val preview = ClipboardHistoryThumbnailer.create(source)
        val decoded = preview?.let { BitmapFactory.decodeByteArray(it, 0, it.size) }

        assertNotNull(preview)
        assertTrue(checkNotNull(preview).size <= MAX_CLIPBOARD_PREVIEW_BYTES)
        assertNotNull(decoded)
        assertTrue(maxOf(checkNotNull(decoded).width, decoded.height) <= 160)
    }

    @Test
    fun `rejects bytes that are not an image`() {
        assertTrue(ClipboardHistoryThumbnailer.create(byteArrayOf(1, 2, 3)) == null)
    }
}
