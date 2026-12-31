package com.skeinlink.features.files

import android.content.Context
import android.net.Uri
import android.provider.OpenableColumns
import android.webkit.MimeTypeMap

private const val FALLBACK_MIME_TYPE = "application/octet-stream"
private val GENERIC_MIME_TYPES = setOf(FALLBACK_MIME_TYPE, "application/binary", "*/*")

private val EXTRA_MIME_TYPES = mapOf("apk" to "application/vnd.android.package-archive")

internal fun resolveMimeType(
    fileName: String,
    declared: String?,
): String = resolveMimeType(fileName, declared, MimeTypeMap.getSingleton()::getMimeTypeFromExtension)

internal fun resolveMimeType(
    fileName: String,
    declared: String?,
    fromExtension: (String) -> String?,
): String {
    val trimmed = declared?.trim().orEmpty()
    if (trimmed.isNotEmpty() && trimmed !in GENERIC_MIME_TYPES) return trimmed
    val extension = fileName.substringAfterLast('.', "").lowercase()
    return fromExtension(extension)?.takeIf(String::isNotBlank)
        ?: EXTRA_MIME_TYPES[extension]
        ?: trimmed.ifEmpty { FALLBACK_MIME_TYPE }
}

internal fun readFileMetadata(
    context: Context,
    uri: Uri,
): FileMetadata {
    var displayName: String? = null
    var sizeBytes = -1L
    context.contentResolver
        .query(
            uri,
            arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE),
            null,
            null,
            null,
        )?.use { cursor ->
            if (cursor.moveToFirst()) {
                val nameIndex = cursor.getColumnIndex(OpenableColumns.DISPLAY_NAME)
                val sizeIndex = cursor.getColumnIndex(OpenableColumns.SIZE)
                if (nameIndex >= 0) displayName = cursor.getString(nameIndex)
                if (sizeIndex >= 0 && !cursor.isNull(sizeIndex)) sizeBytes = cursor.getLong(sizeIndex)
            }
        }
    val safeName = sanitizeFileName(displayName ?: uri.lastPathSegment ?: "File")
    return FileMetadata(
        displayName = safeName,
        mimeType = resolveMimeType(safeName, context.contentResolver.getType(uri)),
        sizeBytes = sizeBytes,
    )
}
