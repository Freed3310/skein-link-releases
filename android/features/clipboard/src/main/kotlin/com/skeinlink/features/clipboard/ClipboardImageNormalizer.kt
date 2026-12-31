package com.skeinlink.features.clipboard

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import android.util.Log
import java.io.ByteArrayOutputStream
import java.io.IOException

private const val TAG = "ClipboardImage"
private val TARGET_LONGEST_SIDES = listOf(2_048, 1_600, 1_280, 1_024)
private val JPEG_QUALITIES = listOf(86, 74, 62, 50, 40)

internal object ClipboardImageNormalizer {
    fun fromUri(
        context: Context,
        uri: Uri,
    ): ClipboardContent.Image? =
        try {
            val bitmap =
                context.contentResolver.openInputStream(uri)?.use { input ->
                    BitmapFactory.decodeStream(input)
                }
                    ?: return null
            try {
                fromBitmap(bitmap)
            } finally {
                bitmap.recycle()
            }
        } catch (e: IOException) {
            Log.w(TAG, "Could not read clipboard image URI", e)
            null
        } catch (e: SecurityException) {
            Log.w(TAG, "Clipboard image URI permission was denied", e)
            null
        } catch (e: OutOfMemoryError) {
            Log.e(TAG, "Not enough memory to normalize clipboard image", e)
            null
        }

    internal fun fromBitmap(
        bitmap: Bitmap,
        maximumBytes: Int = MAX_CLIPBOARD_IMAGE_BYTES,
    ): ClipboardContent.Image? {
        compress(bitmap, Bitmap.CompressFormat.PNG, 100, maximumBytes)?.let { png ->
            return ClipboardContent.Image(png, "image/png")
        }
        val jpeg =
            TARGET_LONGEST_SIDES.firstNotNullOfOrNull { targetLongestSide ->
                jpegCandidate(bitmap, targetLongestSide, maximumBytes)
            }
        if (jpeg == null) Log.w(TAG, "Clipboard image is still larger than $maximumBytes bytes after compression")
        return jpeg?.let { ClipboardContent.Image(it, "image/jpeg") }
    }

    private fun jpegCandidate(
        bitmap: Bitmap,
        targetLongestSide: Int,
        maximumBytes: Int,
    ): ByteArray? {
        val candidate = bitmap.scaledToFit(targetLongestSide)
        return try {
            JPEG_QUALITIES.firstNotNullOfOrNull { quality ->
                compress(candidate, Bitmap.CompressFormat.JPEG, quality, maximumBytes)
            }
        } finally {
            if (candidate !== bitmap) candidate.recycle()
        }
    }

    private fun compress(
        bitmap: Bitmap,
        format: Bitmap.CompressFormat,
        quality: Int,
        maximumBytes: Int,
    ): ByteArray? =
        ByteArrayOutputStream().use { output ->
            if (!bitmap.compress(format, quality, output)) return null
            output.toByteArray().takeIf { it.isNotEmpty() && it.size <= maximumBytes }
        }
}

private fun Bitmap.scaledToFit(maximumLongestSide: Int): Bitmap {
    val longestSide = maxOf(width, height)
    if (longestSide <= maximumLongestSide) return this
    val scale = maximumLongestSide.toFloat() / longestSide.toFloat()
    return Bitmap.createScaledBitmap(
        this,
        maxOf(1, (width * scale).toInt()),
        maxOf(1, (height * scale).toInt()),
        true,
    )
}
