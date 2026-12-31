package com.skeinlink.features.clipboard.history

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.ColorSpace
import java.nio.ByteBuffer
import java.security.MessageDigest

internal object ClipboardImageFingerprint {
    private const val MAX_PIXELS = 16_777_216L

    fun fromBytes(data: ByteArray): String? {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(data, 0, data.size, bounds)
        if (bounds.outWidth <= 0 || bounds.outHeight <= 0 || bounds.outWidth.toLong() * bounds.outHeight > MAX_PIXELS) {
            return null
        }
        val options = BitmapFactory.Options().apply { inPreferredColorSpace = ColorSpace.get(ColorSpace.Named.SRGB) }
        val bitmap = BitmapFactory.decodeByteArray(data, 0, data.size, options)
        return bitmap?.let(::digestPixels)
    }

    private fun digestPixels(bitmap: Bitmap): String =
        try {
            val digest = MessageDigest.getInstance("SHA-256")
            digest.update(
                ByteBuffer
                    .allocate(8)
                    .putInt(bitmap.width)
                    .putInt(bitmap.height)
                    .array(),
            )
            val pixels = IntArray(bitmap.width)
            val row = ByteBuffer.allocate(bitmap.width * 4)
            for (y in 0 until bitmap.height) {
                bitmap.getPixels(pixels, 0, bitmap.width, 0, y, bitmap.width, 1)
                row.clear()
                for (pixel in pixels) row.putInt(pixel)
                digest.update(row.array())
            }
            digest.digest().joinToString("") { "%02x".format(it) }
        } finally {
            bitmap.recycle()
        }
}
