package com.skeinlink.features.files

import com.skeinlink.core.protocol.Message

internal fun rejectedBrowserMedia(
    request: Message.StorageDownloadRequest,
    file: BrowserFile,
): Message.StorageDownloadResult? =
    if (request.silent && !hasMatchingMediaHeader(file)) {
        Message.StorageDownloadResult(request.requestId, request.transferId, false, "invalid_media_type")
    } else {
        null
    }

internal fun hasMatchingMediaHeader(file: BrowserFile): Boolean {
    if (file.isDirectory || (!file.mimeType.startsWith("image/") && !file.mimeType.startsWith("video/"))) return true
    val bytes = ByteArray(32)
    val input = file.file.inputStream()
    val length = input.use { maxOf(0, it.read(bytes)) }
    val header = bytes.copyOf(length)
    val jpeg = header.take(3) == listOf(0xff, 0xd8, 0xff).map(Int::toByte)
    val png = header.take(8) == listOf(0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a).map(Int::toByte)
    val iso = header.size >= 12 && String(header, 4, 4, Charsets.US_ASCII) == "ftyp"
    val video =
        iso && String(header, 8, 4, Charsets.US_ASCII) in setOf("isom", "iso2", "mp41", "mp42", "avc1", "M4V ", "qt  ")
    return when {
        file.mimeType == "image/jpeg" -> jpeg
        file.mimeType == "image/png" -> png
        file.mimeType.startsWith("image/") -> !video
        else -> !jpeg && !png
    }
}
