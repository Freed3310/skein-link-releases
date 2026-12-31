package com.skeinlink.features.clipboard.history

import android.content.Context
import android.util.Log
import com.skeinlink.features.clipboard.MAX_CLIPBOARD_IMAGE_BYTES
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File
import java.io.IOException

private const val TAG = "ClipboardHistoryImages"
private const val DIRECTORY_NAME = "clipboard_history_images"
private val IMAGE_FILE_NAME = Regex("[0-9a-f]{64}\\.bin")

internal class ClipboardHistoryImageStorage(
    private val directory: File,
) {
    suspend fun write(
        fileName: String,
        data: ByteArray,
    ): Boolean =
        withContext(Dispatchers.IO) {
            if (!fileName.matches(IMAGE_FILE_NAME) || data.isEmpty() || data.size > MAX_CLIPBOARD_IMAGE_BYTES) {
                return@withContext false
            }
            val temporary = File(directory, "$fileName.tmp")
            try {
                directory.mkdirs()
                temporary.outputStream().use { output -> output.write(data) }
                val destination = File(directory, fileName)
                if (destination.exists() && !destination.delete()) {
                    throw IOException("Could not replace ${destination.name}")
                }
                if (!temporary.renameTo(destination)) {
                    throw IOException("Could not publish ${destination.name}")
                }
                true
            } catch (e: IOException) {
                temporary.delete()
                Log.w(TAG, "Could not persist clipboard history image", e)
                false
            }
        }

    suspend fun read(fileName: String): ByteArray? =
        withContext(Dispatchers.IO) {
            if (!fileName.matches(IMAGE_FILE_NAME)) return@withContext null
            try {
                File(directory, fileName)
                    .takeIf { file -> file.isFile && file.length() in 1..MAX_CLIPBOARD_IMAGE_BYTES.toLong() }
                    ?.readBytes()
            } catch (e: IOException) {
                Log.w(TAG, "Could not read clipboard history image", e)
                null
            }
        }

    suspend fun retain(fileNames: Set<String>) {
        withContext(Dispatchers.IO) {
            directory.listFiles()?.forEach { file ->
                if (file.name !in fileNames && !file.delete()) {
                    Log.w(TAG, "Could not remove stale clipboard history image ${file.name}")
                }
            }
        }
    }

    suspend fun clear() {
        retain(emptySet())
    }

    companion object {
        fun forContext(
            context: Context,
            namespace: String? = null,
        ): ClipboardHistoryImageStorage =
            ClipboardHistoryImageStorage(
                File(
                    context.filesDir,
                    if (namespace ==
                        null
                    ) {
                        DIRECTORY_NAME
                    } else {
                        "$namespace-$DIRECTORY_NAME"
                    },
                ),
            )
    }
}
