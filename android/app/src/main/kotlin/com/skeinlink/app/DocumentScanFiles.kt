package com.skeinlink.app

import android.content.Context
import android.graphics.pdf.PdfRenderer
import android.net.Uri
import android.os.ParcelFileDescriptor
import kotlinx.coroutines.ensureActive
import java.io.File
import java.io.InputStream
import java.util.UUID
import kotlin.coroutines.coroutineContext

internal const val MAX_DOCUMENT_PAGES = 50
private const val MAX_DOCUMENT_BYTES = 100L * 1024 * 1024

internal fun documentScanFile(
    context: Context,
    requestId: String,
): File? {
    if (runCatching { UUID.fromString(requestId).toString() }.getOrNull() != requestId) return null
    return context.cacheDir.resolve("document-scans/Scan-$requestId.pdf")
}

internal suspend fun copyDocumentPdf(
    context: Context,
    uri: Uri,
    requestId: String,
) {
    val target = requireNotNull(documentScanFile(context, requestId))
    target.parentFile?.mkdirs()
    val temporary = File(target.path + ".partial")
    try {
        requireNotNull(context.contentResolver.openInputStream(uri)).use { input ->
            copyBoundedPdf(input, temporary)
        }
        PdfRenderer(ParcelFileDescriptor.open(temporary, ParcelFileDescriptor.MODE_READ_ONLY)).use { pdf ->
            require(pdf.pageCount in 1..MAX_DOCUMENT_PAGES) { "Invalid document page count" }
        }
        coroutineContext.ensureActive()
        check(temporary.renameTo(target)) { "Could not retain scanned PDF" }
    } finally {
        temporary.delete()
    }
}

private suspend fun copyBoundedPdf(
    input: InputStream,
    temporary: File,
) {
    temporary.outputStream().use { output ->
        val buffer = ByteArray(64 * 1024)
        var total = 0L
        var count = input.read(buffer)
        while (count >= 0) {
            coroutineContext.ensureActive()
            total += count
            require(total <= MAX_DOCUMENT_BYTES) { "PDF exceeds scanner size limit" }
            output.write(buffer, 0, count)
            count = input.read(buffer)
        }
        output.fd.sync()
    }
}
