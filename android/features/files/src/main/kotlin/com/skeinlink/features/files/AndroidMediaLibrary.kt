package com.skeinlink.features.files

import android.content.ContentResolver
import android.content.Context
import android.database.Cursor
import android.os.Bundle
import android.provider.MediaStore
import java.io.File

internal data class MediaItem(
    val file: File,
    val name: String,
    val mimeType: String,
    val sizeBytes: Long,
    val modifiedAt: Long,
    val takenAt: Long,
    val bucketId: String,
    val bucketName: String,
    val addedAt: Long = 0,
)

internal data class MediaPage(
    val items: List<MediaItem>,
    val hasMore: Boolean,
)

internal class AndroidMediaLibrary(
    private val context: Context,
) {
    enum class Kind(
        val nodeId: String,
        val title: String,
    ) {
        ALL("media:all", "Photos & Videos"),
        IMAGES("media:images", "Photos only"),
        VIDEOS("media:videos", "Videos"),
        ;

        companion object {
            fun fromNodeId(nodeId: String): Kind? = entries.firstOrNull { it.nodeId == nodeId }
        }
    }

    fun page(
        kind: Kind,
        bucketId: String?,
        offset: Int,
        limit: Int,
    ): MediaPage {
        val selection = StringBuilder()
        val arguments = mutableListOf<String>()
        appendKind(kind, selection, arguments)
        if (bucketId != null) {
            appendAnd(selection).append("${MediaStore.MediaColumns.BUCKET_ID} = ?")
            arguments += bucketId
        }
        val items =
            query(
                selection = selection.toString(),
                arguments = arguments.toTypedArray(),
                projection = MEDIA_PROJECTION,
                offset = offset,
                limit = limit + 1,
                reader = ::readItems,
            )
        return MediaPage(items = items.take(limit), hasMore = items.size > limit)
    }

    fun importPage(
        sinceMillis: Long,
        offset: Int,
        limit: Int,
    ): MediaPage {
        val selection = StringBuilder()
        val arguments = mutableListOf<String>()
        appendKind(Kind.ALL, selection, arguments)
        appendAnd(selection).append("${MediaStore.MediaColumns.DATE_ADDED} >= ?")
        arguments += (sinceMillis.coerceAtLeast(0) / MILLIS_PER_SECOND).toString()
        val items =
            query(
                selection = selection.toString(),
                arguments = arguments.toTypedArray(),
                projection = MEDIA_PROJECTION,
                offset = offset,
                limit = limit + 1,
                reader = ::readItems,
                sortOrder = "${MediaStore.MediaColumns.DATE_ADDED} DESC, ${MediaStore.MediaColumns._ID} DESC",
            )
        return MediaPage(items = items.take(limit), hasMore = items.size > limit)
    }

    fun albums(): List<MediaAlbum> {
        val selection = StringBuilder()
        val arguments = mutableListOf<String>()
        appendKind(Kind.ALL, selection, arguments)
        val rows =
            query(
                selection = selection.toString(),
                arguments = arguments.toTypedArray(),
                projection = ALBUM_PROJECTION,
                offset = 0,
                limit = null,
                reader = ::readAlbumRows,
            )
        return rows
            .groupBy { it.bucketId }
            .mapNotNull { (bucketId, media) ->
                val newest = media.maxByOrNull { it.modifiedAt } ?: return@mapNotNull null
                MediaAlbum(
                    bucketId = bucketId,
                    name = newest.bucketName,
                    itemCount = media.size,
                    modifiedAt = newest.modifiedAt,
                )
            }.sortedByDescending { it.modifiedAt }
    }

    private fun <T> query(
        selection: String,
        arguments: Array<String>,
        projection: Array<String>,
        offset: Int,
        limit: Int?,
        reader: (Cursor) -> List<T>,
        sortOrder: String =
            "CASE WHEN ${MediaStore.MediaColumns.DATE_TAKEN} > 0 " +
                "THEN ${MediaStore.MediaColumns.DATE_TAKEN} " +
                "ELSE ${MediaStore.MediaColumns.DATE_MODIFIED} * $MILLIS_PER_SECOND END DESC",
    ): List<T> {
        val queryArguments =
            Bundle().apply {
                putString(ContentResolver.QUERY_ARG_SQL_SELECTION, selection)
                putStringArray(ContentResolver.QUERY_ARG_SQL_SELECTION_ARGS, arguments)
                putString(ContentResolver.QUERY_ARG_SQL_SORT_ORDER, sortOrder)
                if (limit != null) {
                    putInt(ContentResolver.QUERY_ARG_LIMIT, limit)
                    putInt(ContentResolver.QUERY_ARG_OFFSET, offset)
                }
            }
        val cursor =
            runCatching {
                context.contentResolver.query(
                    MediaStore.Files.getContentUri(MediaStore.VOLUME_EXTERNAL),
                    projection,
                    queryArguments,
                    null,
                )
            }.getOrNull() ?: return emptyList()
        return cursor.use(reader)
    }

    private fun readAlbumRows(cursor: Cursor): List<MediaAlbumRow> {
        val bucket = cursor.getColumnIndex(MediaStore.MediaColumns.BUCKET_ID)
        val bucketName = cursor.getColumnIndex(MediaStore.MediaColumns.BUCKET_DISPLAY_NAME)
        val modified = cursor.getColumnIndex(MediaStore.MediaColumns.DATE_MODIFIED)
        val rows = mutableListOf<MediaAlbumRow>()
        while (cursor.moveToNext()) {
            val bucketId = bucket.takeIf { it >= 0 }?.let(cursor::getString).orEmpty()
            if (bucketId.isEmpty()) continue
            rows +=
                MediaAlbumRow(
                    bucketId = bucketId,
                    bucketName =
                        bucketName
                            .takeIf { it >= 0 }
                            ?.let(cursor::getString)
                            .orEmpty()
                            .ifBlank { "Album" },
                    modifiedAt = (modified.takeIf { it >= 0 }?.let(cursor::getLong) ?: 0) * MILLIS_PER_SECOND,
                )
        }
        return rows
    }

    private fun readItems(cursor: Cursor): List<MediaItem> {
        val path = cursor.getColumnIndex(MediaStore.MediaColumns.DATA)
        val name = cursor.getColumnIndex(MediaStore.MediaColumns.DISPLAY_NAME)
        val mime = cursor.getColumnIndex(MediaStore.MediaColumns.MIME_TYPE)
        val size = cursor.getColumnIndex(MediaStore.MediaColumns.SIZE)
        val modified = cursor.getColumnIndex(MediaStore.MediaColumns.DATE_MODIFIED)
        val taken = cursor.getColumnIndex(MediaStore.MediaColumns.DATE_TAKEN)
        val added = cursor.getColumnIndex(MediaStore.MediaColumns.DATE_ADDED)
        val bucket = cursor.getColumnIndex(MediaStore.MediaColumns.BUCKET_ID)
        val bucketName = cursor.getColumnIndex(MediaStore.MediaColumns.BUCKET_DISPLAY_NAME)
        val items = mutableListOf<MediaItem>()
        while (cursor.moveToNext()) {
            val filePath = path.takeIf { it >= 0 }?.let(cursor::getString).orEmpty()
            if (filePath.isEmpty()) continue
            val modifiedSeconds = modified.takeIf { it >= 0 }?.let(cursor::getLong) ?: 0
            items +=
                MediaItem(
                    file = File(filePath),
                    name =
                        name
                            .takeIf { it >= 0 }
                            ?.let(cursor::getString)
                            .orEmpty()
                            .ifBlank { File(filePath).name },
                    mimeType =
                        mime
                            .takeIf { it >= 0 }
                            ?.let(
                                cursor::getString,
                            ).orEmpty()
                            .ifBlank { "application/octet-stream" },
                    sizeBytes = size.takeIf { it >= 0 }?.let(cursor::getLong) ?: 0,
                    modifiedAt = modifiedSeconds * MILLIS_PER_SECOND,
                    takenAt = taken.takeIf { it >= 0 }?.let(cursor::getLong) ?: 0,
                    addedAt = (added.takeIf { it >= 0 }?.let(cursor::getLong) ?: 0) * MILLIS_PER_SECOND,
                    bucketId = bucket.takeIf { it >= 0 }?.let(cursor::getString).orEmpty(),
                    bucketName =
                        bucketName
                            .takeIf { it >= 0 }
                            ?.let(cursor::getString)
                            .orEmpty()
                            .ifBlank { "Album" },
                )
        }
        return items
    }

    private fun appendKind(
        kind: Kind,
        selection: StringBuilder,
        arguments: MutableList<String>,
    ) {
        val types =
            when (kind) {
                Kind.IMAGES -> listOf(MediaStore.Files.FileColumns.MEDIA_TYPE_IMAGE)
                Kind.VIDEOS -> listOf(MediaStore.Files.FileColumns.MEDIA_TYPE_VIDEO)
                Kind.ALL ->
                    listOf(
                        MediaStore.Files.FileColumns.MEDIA_TYPE_IMAGE,
                        MediaStore.Files.FileColumns.MEDIA_TYPE_VIDEO,
                    )
            }
        selection.append(types.joinToString(" OR ", "(", ")") { "${MediaStore.Files.FileColumns.MEDIA_TYPE} = ?" })
        types.forEach { arguments += it.toString() }
    }

    private fun appendAnd(selection: StringBuilder): StringBuilder =
        selection.also { if (it.isNotEmpty()) it.append(" AND ") }
}

private val MEDIA_PROJECTION =
    arrayOf(
        MediaStore.MediaColumns.DATA,
        MediaStore.MediaColumns.DISPLAY_NAME,
        MediaStore.MediaColumns.MIME_TYPE,
        MediaStore.MediaColumns.SIZE,
        MediaStore.MediaColumns.DATE_MODIFIED,
        MediaStore.MediaColumns.DATE_TAKEN,
        MediaStore.MediaColumns.DATE_ADDED,
        MediaStore.MediaColumns.BUCKET_ID,
        MediaStore.MediaColumns.BUCKET_DISPLAY_NAME,
    )

private val ALBUM_PROJECTION =
    arrayOf(
        MediaStore.MediaColumns.BUCKET_ID,
        MediaStore.MediaColumns.BUCKET_DISPLAY_NAME,
        MediaStore.MediaColumns.DATE_MODIFIED,
        MediaStore.MediaColumns.DATE_TAKEN,
    )

private data class MediaAlbumRow(
    val bucketId: String,
    val bucketName: String,
    val modifiedAt: Long,
)

internal data class MediaAlbum(
    val bucketId: String,
    val name: String,
    val itemCount: Int,
    val modifiedAt: Long,
)

internal val MediaItem.sortKey: Long
    get() = if (takenAt > 0) takenAt else modifiedAt

private const val MILLIS_PER_SECOND = 1000L
