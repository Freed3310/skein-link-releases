package com.skeinlink.features.clipboard

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class ClipboardImageNormalizerTest {
    @Test
    fun `small clipboard bitmap stays lossless PNG`() {
        val bitmap = Bitmap.createBitmap(64, 64, Bitmap.Config.ARGB_8888)
        bitmap.eraseColor(0xFF42D9C8.toInt())

        val result = ClipboardImageNormalizer.fromBitmap(bitmap)

        assertNotNull(result)
        assertEquals("image/png", result?.mimeType)
        assertTrue(checkNotNull(result).data.size <= MAX_CLIPBOARD_IMAGE_BYTES)
        assertEquals(64, BitmapFactory.decodeByteArray(result.data, 0, result.data.size).width)
        bitmap.recycle()
    }

    @Test
    fun `large lossless candidate falls back to bounded JPEG`() {
        val bitmap = Bitmap.createBitmap(512, 512, Bitmap.Config.ARGB_8888)
        val pixels = IntArray(512 * 512) { index -> 0xFF000000.toInt() or pseudoRandomRgb(index) }
        bitmap.setPixels(pixels, 0, 512, 0, 0, 512, 512)

        val maximumBytes = 100 * 1024
        val result = ClipboardImageNormalizer.fromBitmap(bitmap, maximumBytes)

        assertNotNull(result)
        assertEquals("image/jpeg", result?.mimeType)
        assertTrue(checkNotNull(result).data.size <= maximumBytes)
        bitmap.recycle()
    }
}

private fun pseudoRandomRgb(index: Int): Int {
    var value = index * 1_103_515_245 + 12_345
    value = value xor (value ushr 16)
    return value and 0x00FF_FFFF
}
