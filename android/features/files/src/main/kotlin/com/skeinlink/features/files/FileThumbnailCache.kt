package com.skeinlink.features.files

import java.nio.file.Files
import java.nio.file.attribute.BasicFileAttributes
import java.util.concurrent.TimeUnit
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock

internal val sharedFileThumbnailCache = FileThumbnailCache()

internal class FileThumbnailCache(
    private val maxBytes: Int = 8 * 1024 * 1024,
) {
    private data class Key(
        val entryId: String,
        val path: String,
        val inode: String?,
        val size: Long,
        val modified: Long,
        val mime: String,
        val edge: Int,
    )

    private val entries = LinkedHashMap<Key, ByteArray>(16, 0.75f, true)
    private val stripes = Array(8) { ReentrantLock() }
    private var bytes = 0
    private var generation = 0L

    @Synchronized
    fun clear() {
        generation++
        entries.clear()
        bytes = 0
    }

    @Synchronized
    fun invalidate(entryId: String) {
        generation++
        val iterator = entries.iterator()
        while (iterator.hasNext()) {
            val entry = iterator.next()
            if (entry.key.entryId == entryId) {
                bytes -= entry.value.size
                iterator.remove()
            }
        }
    }

    fun load(
        entryId: String,
        edge: Int,
        resolve: () -> BrowserFile,
        generate: (BrowserFile, Int) -> ByteArray,
    ): ByteArray =
        stripes[(entryId.hashCode() and Int.MAX_VALUE) % stripes.size].withLock {
            val file = resolve()
            val key = key(entryId, file, edge)
            val epoch: Long
            synchronized(this) {
                epoch = generation
                entries[key]?.let { return@withLock it }
            }
            val result = generate(file, edge)
            check(key == key(entryId, resolve(), edge)) { "preview_unavailable" }
            synchronized(this) {
                if (epoch == generation && result.size <= maxBytes) {
                    entries[key] = result
                    bytes += result.size
                    val iterator = entries.iterator()
                    while (iterator.hasNext()) {
                        val entry = iterator.next()
                        val obsolete = entry.key.entryId == entryId && entry.key.copy(edge = key.edge) != key
                        if (bytes > maxBytes || entries.size > 256 || obsolete) {
                            bytes -= entry.value.size
                            iterator.remove()
                        }
                    }
                }
            }
            result
        }

    private fun key(
        entryId: String,
        source: BrowserFile,
        edge: Int,
    ): Key {
        val file = source.file.canonicalFile
        val attributes = Files.readAttributes(file.toPath(), BasicFileAttributes::class.java)
        check(attributes.isRegularFile && file.canRead()) { "access_denied" }
        return Key(
            entryId,
            file.path,
            attributes.fileKey()?.toString(),
            attributes.size(),
            attributes.lastModifiedTime().to(TimeUnit.NANOSECONDS),
            source.mimeType,
            edge,
        )
    }
}
