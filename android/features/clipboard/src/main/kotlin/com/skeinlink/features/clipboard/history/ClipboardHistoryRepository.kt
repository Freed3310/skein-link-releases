package com.skeinlink.features.clipboard.history

import android.content.Context
import com.skeinlink.features.clipboard.ClipboardContent
import com.skeinlink.features.clipboard.ClipboardHistoryThumbnailer
import com.skeinlink.features.clipboard.MAX_CLIPBOARD_IMAGE_BYTES
import com.skeinlink.features.clipboard.isEmpty
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.onStart
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.security.MessageDigest
import java.util.UUID

private const val IMAGE_KEY_PREFIX = "\u0000image:"
private const val PIXEL_KEY_PREFIX = IMAGE_KEY_PREFIX + "pixels-v1:"
private const val IMAGE_FILE_SUFFIX = ".bin"
private const val LEGACY_PREVIEW_MIME_TYPE = "image/webp"

class ClipboardHistoryRepository internal constructor(
    private val dao: ClipboardHistoryDao,
    private val settings: ClipboardHistorySettings,
    private val idGenerator: () -> String = { UUID.randomUUID().toString() },
    private val clock: () -> Long = { System.currentTimeMillis() },
    private val thumbnailGenerator: (ByteArray) -> ByteArray? = ClipboardHistoryThumbnailer::create,
    private val imageStorage: ClipboardHistoryImageStorage,
    private val imageReader: suspend (String) -> ByteArray? = imageStorage::read,
) {
    private val mutationMutex = Mutex()
    val history: Flow<List<ClipboardHistoryEntity>> =
        dao.observeAll().onStart {
            mutationMutex.withLock {
                migrateImageKeysLocked()
                cleanupStoredImagesLocked()
            }
        }
    val limit: Flow<Int> = settings.limitFlow

    suspend fun setLimit(limit: Int) {
        mutationMutex.withLock {
            settings.setLimit(limit)
            dao.trimToLimit(limit)
            cleanupStoredImagesLocked()
        }
    }

    suspend fun addEntry(
        text: String,
        source: ClipboardSource,
        originDeviceId: String? = null,
        eventId: String? = null,
        createdAt: Long = clock(),
    ): Boolean {
        if (text.isBlank()) return false

        return mutationMutex.withLock {
            addContentLocked(
                contentKey = text,
                contentType = ClipboardHistoryContentType.TEXT,
                imagePreview = null,
                imageFileName = null,
                imageMimeType = null,
                source = source,
                originDeviceId = originDeviceId,
                eventId = eventId,
                createdAt = createdAt,
            )
        }
    }

    suspend fun addImageEntry(
        data: ByteArray,
        mimeType: String,
        source: ClipboardSource,
        originDeviceId: String? = null,
        eventId: String? = null,
        createdAt: Long = clock(),
    ): Boolean {
        val content = ClipboardContent.Image(data, mimeType)
        val isWithinPayloadLimit = !content.isEmpty() && data.size <= MAX_CLIPBOARD_IMAGE_BYTES
        val preview = if (isWithinPayloadLimit) thumbnailGenerator(data) else null
        return if (preview == null) {
            false
        } else {
            val contentHash = data.sha256Hex()
            val contentKey = imageContentKey(data, contentHash)
            val fileName = contentHash + IMAGE_FILE_SUFFIX
            mutationMutex.withLock {
                migrateImageKeysLocked()
                if (!imageStorage.write(fileName, data)) {
                    false
                } else {
                    addContentLocked(
                        contentKey = contentKey,
                        contentType = ClipboardHistoryContentType.IMAGE,
                        imagePreview = preview,
                        imageFileName = fileName,
                        imageMimeType = mimeType,
                        source = source,
                        originDeviceId = originDeviceId,
                        eventId = eventId,
                        createdAt = createdAt,
                    )
                }
            }
        }
    }

    private suspend fun migrateImageKeysLocked() {
        val legacy = dao.legacyImages(PIXEL_KEY_PREFIX.toByteArray(Charsets.UTF_8))
        if (legacy.isEmpty()) return
        val groups = linkedMapOf<String, MutableList<ClipboardHistoryEntity>>()
        for (entry in legacy) {
            val bytes = entry.imageFileName?.let { imageReader(it) } ?: continue
            val key = imageContentKey(bytes, bytes.sha256Hex())
            if (key.startsWith(PIXEL_KEY_PREFIX)) {
                groups.getOrPut(key) { mutableListOf() }.add(entry)
            }
        }
        for ((key, legacyGroup) in groups) {
            val group = (legacyGroup + listOfNotNull(dao.findByText(key))).distinctBy { it.id }
            val newest =
                group.maxWith(
                    compareBy<ClipboardHistoryEntity> { it.createdAt }.thenBy { it.source == ClipboardSource.REMOTE },
                )
            val identity = group.minBy { it.createdAt }.id
            val merged = newest.copy(id = identity, text = key, pinnedAt = group.mapNotNull { it.pinnedAt }.maxOrNull())
            dao.mergeEquivalentImages(merged, group.filter { it.id != identity }.map { it.id })
        }
    }

    suspend fun readImage(entry: ClipboardHistoryEntity): ClipboardContent.Image? =
        mutationMutex.withLock {
            if (entry.contentType != ClipboardHistoryContentType.IMAGE) return@withLock null
            val original = entry.imageFileName?.let { fileName -> imageReader(fileName) }
            val bytesAndMime =
                original?.let { bytes -> bytes to (entry.imageMimeType ?: "image/png") }
                    ?: entry.imagePreview?.let { preview -> preview to LEGACY_PREVIEW_MIME_TYPE }
            bytesAndMime
                ?.let { (bytes, mimeType) -> ClipboardContent.Image(bytes, mimeType) }
                ?.takeUnless(ClipboardContent.Image::isEmpty)
        }

    private suspend fun addContentLocked(
        contentKey: String,
        contentType: ClipboardHistoryContentType,
        imagePreview: ByteArray?,
        imageFileName: String?,
        imageMimeType: String?,
        source: ClipboardSource,
        originDeviceId: String?,
        eventId: String?,
        createdAt: Long,
    ): Boolean {
        val isNewEvent =
            dao.upsertBumping(
                contentKey = contentKey,
                contentType = contentType,
                imagePreview = imagePreview,
                imageFileName = imageFileName,
                imageMimeType = imageMimeType,
                source = source,
                originDeviceId = originDeviceId,
                eventId = eventId,
                createdAt = createdAt,
                newId = idGenerator(),
            )
        if (isNewEvent) {
            dao.trimToLimit(settings.limitFlow.first())
        }
        cleanupStoredImagesLocked()
        return isNewEvent
    }

    private suspend fun cleanupStoredImagesLocked() {
        imageStorage.retain(dao.imageFileNames().toSet())
    }

    suspend fun setPinned(
        id: String,
        pinned: Boolean,
    ) {
        mutationMutex.withLock {
            dao.setPinned(id, pinned, clock())
            dao.trimToLimit(settings.limitFlow.first())
            cleanupStoredImagesLocked()
        }
    }

    suspend fun clearUnpinned() {
        mutationMutex.withLock {
            dao.clearUnpinned()
            cleanupStoredImagesLocked()
        }
    }

    suspend fun clearAll() {
        mutationMutex.withLock {
            dao.clearAll()
            imageStorage.clear()
        }
    }

    companion object {
        private val instances = mutableMapOf<String?, ClipboardHistoryRepository>()
        private val selected = kotlinx.coroutines.flow.MutableStateFlow<String?>(null)
        val selectedNamespace: kotlinx.coroutines.flow.StateFlow<String?> = selected

        fun selectNamespace(namespace: String?) {
            selected.value = namespace
        }

        fun getInstance(
            context: Context,
            namespace: String? = null,
        ): ClipboardHistoryRepository =
            synchronized(this) {
                instances.getOrPut(namespace) {
                    ClipboardHistoryRepository(
                        ClipboardDatabase.getInstance(context, namespace).clipboardHistoryDao(),
                        ClipboardHistorySettings(context.applicationContext),
                        imageStorage = ClipboardHistoryImageStorage.forContext(context.applicationContext, namespace),
                    )
                }
            }
    }
}

private fun ByteArray.sha256Hex(): String =
    MessageDigest
        .getInstance("SHA-256")
        .digest(this)
        .joinToString(separator = "") { byte -> "%02x".format(byte) }

private suspend fun imageContentKey(
    data: ByteArray,
    byteDigest: String,
): String =
    withContext(Dispatchers.IO) {
        ClipboardImageFingerprint.fromBytes(data)?.let { PIXEL_KEY_PREFIX + it }
            ?: (IMAGE_KEY_PREFIX + byteDigest)
    }
