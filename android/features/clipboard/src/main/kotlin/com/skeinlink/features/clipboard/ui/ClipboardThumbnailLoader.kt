package com.skeinlink.features.clipboard.ui

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.util.LruCache
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.remember
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext

internal class ClipboardThumbnailLoader(
    maxBytes: Int = 4 * 1024 * 1024,
    private val decode: (ByteArray) -> Bitmap? = { BitmapFactory.decodeByteArray(it, 0, it.size) },
) {
    private class Preview(
        val bytes: ByteArray,
        val bitmap: Bitmap?,
    )

    private val lock = Any()
    private var closed = false
    private val workers = Semaphore(2)
    private val rows = Array(8) { Mutex() }
    private val cache =
        object : LruCache<String, Preview>(maxBytes) {
            override fun sizeOf(
                key: String,
                value: Preview,
            ): Int = 128 + value.bytes.size + (value.bitmap?.allocationByteCount ?: 0)
        }

    fun peek(
        id: String,
        bytes: ByteArray,
    ): Bitmap? = cached(id, bytes)?.bitmap

    suspend fun load(
        id: String,
        bytes: ByteArray,
    ): Bitmap? =
        withContext(Dispatchers.Default) {
            rows[(id.hashCode() and Int.MAX_VALUE) % rows.size].withLock {
                workers.withPermit {
                    currentCoroutineContext().ensureActive()
                    val existing = cached(id, bytes)
                    if (existing != null || synchronized(lock) { closed }) {
                        existing?.bitmap
                    } else {
                        val bitmap = decode(bytes)
                        currentCoroutineContext().ensureActive()
                        synchronized(lock) {
                            if (!closed) cache.put(id, Preview(bytes, bitmap))
                        }
                        bitmap
                    }
                }
            }
        }

    fun close() =
        synchronized(lock) {
            closed = true
            cache.evictAll()
        }

    private fun cached(
        id: String,
        bytes: ByteArray,
    ): Preview? =
        synchronized(lock) {
            cache.get(id)?.takeIf { it.bytes.contentEquals(bytes) }
        }
}

@Composable
internal fun rememberClipboardThumbnails(): ClipboardThumbnailLoader {
    val loader = remember { ClipboardThumbnailLoader() }
    DisposableEffect(loader) {
        onDispose { loader.close() }
    }
    return loader
}
