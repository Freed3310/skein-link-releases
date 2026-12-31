package com.skeinlink.app

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Color
import android.graphics.ImageDecoder
import android.graphics.pdf.PdfRenderer
import android.media.MediaMetadataRetriever
import android.net.Uri
import android.util.LruCache
import android.util.Size
import com.skeinlink.features.files.FileTransferDirection
import com.skeinlink.features.files.FileTransferItem
import com.skeinlink.features.files.FileTransferState
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext
import java.io.File

internal object HomeFilePreviewLoader {
    private val workers = Semaphore(2)
    private val cacheLock = Any()
    private var generation = 0L

    fun clear() =
        synchronized(cacheLock) {
            generation++
            cache.evictAll()
            misses.evictAll()
        }

    private val cache =
        object : LruCache<String, Bitmap>(12 * 1024 * 1024) {
            override fun sizeOf(
                key: String,
                value: Bitmap,
            ) = value.allocationByteCount
        }
    private val misses = LruCache<String, Boolean>(64)

    suspend fun load(
        context: Context,
        transfer: FileTransferItem,
        edge: Int,
    ): Bitmap? =
        withContext(Dispatchers.IO) {
            val sources = sources(transfer, edge > 128)
            if (sources.isEmpty()) return@withContext null
            val key = "$sources:$edge:${transfer.state}:${transfer.timestamp}"
            workers.withPermit {
                val epoch =
                    synchronized(cacheLock) {
                        cache.get(key)?.let { return@withPermit it }
                        if (misses.get(key) == true) return@withPermit null
                        generation
                    }
                val preview =
                    sources.firstNotNullOfOrNull { (uri, mime) ->
                        runCatching { decode(context, uri, mime, edge) }.getOrNull()
                    }
                synchronized(cacheLock) {
                    if (epoch == generation) {
                        if (preview == null) misses.put(key, true) else cache.put(key, preview)
                    }
                }
                preview
            }
        }

    private fun sources(
        transfer: FileTransferItem,
        preferOriginal: Boolean,
    ): List<Pair<Uri, String>> {
        val preview =
            transfer.previewPath
                ?.let(::File)
                ?.takeIf { it.isFile }
                ?.let { Uri.fromFile(it) to "image/jpeg" }
        val readable = transfer.direction == FileTransferDirection.SENT || transfer.state == FileTransferState.COMPLETED
        val original =
            if (readable) {
                listOfNotNull(
                    transfer.sourcePath
                        ?.let(::File)
                        ?.takeIf { it.isFile }
                        ?.let(Uri::fromFile),
                    transfer.localUri?.let(Uri::parse)?.takeIf { it.scheme in setOf("content", "file") },
                ).map { it to transfer.mimeType }
            } else {
                emptyList()
            }
        return (if (preferOriginal) original + listOfNotNull(preview) else listOfNotNull(preview) + original).distinct()
    }

    private fun decode(
        context: Context,
        uri: Uri,
        mime: String,
        edge: Int,
    ): Bitmap? {
        runCatching {
            context.contentResolver.loadThumbnail(
                uri,
                Size(edge, edge),
                null,
            )
        }.getOrNull()?.let { return it }
        return when {
            mime.startsWith("image/") ->
                ImageDecoder.decodeBitmap(ImageDecoder.createSource(context.contentResolver, uri)) { decoder, info, _ ->
                    val scale = minOf(1f, edge.toFloat() / maxOf(info.size.width, info.size.height))
                    decoder.setTargetSize(
                        maxOf(1, (info.size.width * scale).toInt()),
                        maxOf(1, (info.size.height * scale).toInt()),
                    )
                    decoder.allocator = ImageDecoder.ALLOCATOR_SOFTWARE
                }
            mime.startsWith("video/") -> video(context, uri, edge)
            mime == "application/pdf" -> pdf(context, uri, edge)
            else -> null
        }
    }

    private fun video(
        context: Context,
        uri: Uri,
        edge: Int,
    ): Bitmap? {
        val retriever = MediaMetadataRetriever()
        return try {
            retriever.setDataSource(context, uri)
            retriever.getScaledFrameAtTime(-1, MediaMetadataRetriever.OPTION_CLOSEST_SYNC, edge, edge)
        } finally {
            retriever.release()
        }
    }

    private fun pdf(
        context: Context,
        uri: Uri,
        edge: Int,
    ): Bitmap? =
        context.contentResolver.openFileDescriptor(uri, "r")?.use { descriptor ->
            PdfRenderer(descriptor).use { renderer ->
                if (renderer.pageCount == 0) return@use null
                renderer.openPage(0).use { page ->
                    val scale = edge.toFloat() / maxOf(page.width, page.height)
                    Bitmap
                        .createBitmap(
                            maxOf(1, (page.width * scale).toInt()),
                            maxOf(1, (page.height * scale).toInt()),
                            Bitmap.Config.ARGB_8888,
                        ).also {
                            it.eraseColor(Color.WHITE)
                            page.render(it, null, null, PdfRenderer.Page.RENDER_MODE_FOR_DISPLAY)
                        }
                }
            }
        }
}
