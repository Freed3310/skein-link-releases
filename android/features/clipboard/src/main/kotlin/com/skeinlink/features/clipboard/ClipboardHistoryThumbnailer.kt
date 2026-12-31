package com.skeinlink.features.clipboard

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import java.io.ByteArrayOutputStream

private const val PREVIEW_MAX_EDGE_PX = 160
private const val PREVIEW_WEBP_QUALITY = 78
internal const val MAX_CLIPBOARD_PREVIEW_BYTES = 128 * 1024

internal object ClipboardHistoryThumbnailer {
    fun create(data: ByteArray): ByteArray? =
        data
            .takeIf(ByteArray::hasNormalizedImageSignature)
            ?.decodePreviewBitmap()
            ?.encodePreview()

    private fun ByteArray.decodePreviewBitmap(): Bitmap? {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(this, 0, size, bounds)

        return if (bounds.outWidth > 0 && bounds.outHeight > 0) {
            val options =
                BitmapFactory.Options().apply {
                    inSampleSize = calculateSampleSize(bounds.outWidth, bounds.outHeight)
                }
            BitmapFactory.decodeByteArray(this, 0, size, options)
        } else {
            null
        }
    }

    private fun Bitmap.encodePreview(): ByteArray? {
        val decoded = this
        val preview = decoded.scaledToPreview()
        val bytes =
            ByteArrayOutputStream().use { output ->
                preview.compress(Bitmap.CompressFormat.WEBP_LOSSY, PREVIEW_WEBP_QUALITY, output)
                output.toByteArray()
            }
        if (preview !== decoded) preview.recycle()
        decoded.recycle()
        return bytes.takeIf { it.isNotEmpty() && it.size <= MAX_CLIPBOARD_PREVIEW_BYTES }
    }

    private fun calculateSampleSize(
        width: Int,
        height: Int,
    ): Int {
        var sampleSize = 1
        while (width / (sampleSize * 2) >= PREVIEW_MAX_EDGE_PX ||
            height / (sampleSize * 2) >= PREVIEW_MAX_EDGE_PX
        ) {
            sampleSize *= 2
        }
        return sampleSize
    }

    private fun Bitmap.scaledToPreview(): Bitmap {
        val longestEdge = maxOf(width, height)
        if (longestEdge <= PREVIEW_MAX_EDGE_PX) return this
        val scale = PREVIEW_MAX_EDGE_PX.toFloat() / longestEdge
        return Bitmap.createScaledBitmap(
            this,
            (width * scale).toInt().coerceAtLeast(1),
            (height * scale).toInt().coerceAtLeast(1),
            true,
        )
    }
}

private fun ByteArray.hasNormalizedImageSignature(): Boolean {
    val isPng =
        size >= 8 &&
            this[0] == 0x89.toByte() &&
            this[1] == 0x50.toByte() &&
            this[2] == 0x4E.toByte() &&
            this[3] == 0x47.toByte() &&
            this[4] == 0x0D.toByte() &&
            this[5] == 0x0A.toByte() &&
            this[6] == 0x1A.toByte() &&
            this[7] == 0x0A.toByte()
    val isJpeg =
        size >= 3 &&
            this[0] == 0xFF.toByte() &&
            this[1] == 0xD8.toByte() &&
            this[2] == 0xFF.toByte()
    return isPng || isJpeg
}
