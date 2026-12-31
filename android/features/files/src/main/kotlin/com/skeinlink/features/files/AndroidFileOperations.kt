package com.skeinlink.features.files

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.pdf.PdfRenderer
import android.media.ThumbnailUtils
import android.os.ParcelFileDescriptor
import android.util.Size
import com.skeinlink.core.protocol.Message
import java.io.ByteArrayOutputStream
import java.io.File
import java.nio.file.Files
import java.nio.file.StandardCopyOption

private const val MAX_REQUEST_ID_LENGTH = 128
private const val MAX_ENTRY_NAME_LENGTH = 240
private const val MAX_MUTATION_ENTRIES = 100

internal class AndroidFileOperations(
    private val hasAllFilesAccess: () -> Boolean,
    private val resolveFile: (String) -> Result<BrowserFile>,
    private val resolveMutableNode: (String) -> File,
    private val thumbnailCache: FileThumbnailCache = sharedFileThumbnailCache,
    private val destinationChild: (String, String, File?) -> File = { _, _, _ -> error("unsupported_operation") },
    private val generatePreview: (BrowserFile, Int) -> ByteArray = ::encodeThumbnail,
) {
    fun thumbnail(request: Message.StorageThumbnailRequest): Message.StorageThumbnailResult {
        val result = runCatching { thumbnailBytes(request) }
        return result.fold(
            onSuccess = { bytes ->
                Message.StorageThumbnailResult(
                    requestId = request.requestId,
                    entryId = request.entryId,
                    imageData = bytes,
                )
            },
            onFailure = { error ->
                thumbnailCache.invalidate(request.entryId)
                Message.StorageThumbnailResult(
                    requestId = request.requestId.take(MAX_REQUEST_ID_LENGTH),
                    entryId = request.entryId.take(MAX_REQUEST_ID_LENGTH),
                    error = (error.message ?: "preview_unavailable").take(160),
                )
            },
        )
    }

    fun mutate(request: Message.StorageMutationRequest): Message.StorageMutationResult {
        val result = runCatching { performMutation(request) }
        if (result.isSuccess) thumbnailCache.clear()
        return Message.StorageMutationResult(
            requestId = request.requestId.take(MAX_REQUEST_ID_LENGTH),
            success = result.isSuccess,
            error = result.exceptionOrNull()?.message?.take(160),
        )
    }

    private fun thumbnailBytes(request: Message.StorageThumbnailRequest): ByteArray {
        check(request.requestId.isNotBlank() && request.requestId.length <= MAX_REQUEST_ID_LENGTH) {
            "invalid_request"
        }
        check(request.maxPixelSize in 64..512) { "invalid_request" }
        return thumbnailCache.load(
            request.entryId,
            request.maxPixelSize,
            { resolveFile(request.entryId).getOrThrow() },
            generatePreview,
        )
    }

    private fun performMutation(request: Message.StorageMutationRequest) {
        check(hasAllFilesAccess()) { "permission_required" }
        check(request.requestId.isNotBlank() && request.requestId.length <= MAX_REQUEST_ID_LENGTH) {
            "invalid_request"
        }
        check(request.entryIds.isNotEmpty() && request.entryIds.size <= MAX_MUTATION_ENTRIES) {
            "invalid_request"
        }
        if (request.action == "mkdir") {
            val child = destinationChild(request.entryIds.single(), validatedName(request.newName), null)
            check(child.mkdir()) { "operation_failed" }
            return
        }
        val sources = request.entryIds.distinct().map(resolveMutableNode)
        when (request.action) {
            "rename", "move" -> relocate(sources.single(), request)
            "replace" -> replaceStagedFile(sources, request.newName)
            "delete" -> sources.forEach { source -> check(deleteSafely(source)) { "operation_failed" } }
            "copy" -> {
                val destination = resolveMutableNode(request.destinationDirectoryId)
                check(destination.isDirectory) { "not_a_directory" }
                sources.forEach { source -> copyToUniqueDestination(source, destination) }
            }
            "duplicate" ->
                sources.forEach { source ->
                    copyToUniqueDestination(source, source.parentFile ?: error("protected_entry"))
                }
            else -> error("unsupported_operation")
        }
    }

    private fun relocate(
        source: File,
        request: Message.StorageMutationRequest,
    ) {
        val name = validatedName(request.newName)
        val target =
            if (request.action == "move") {
                destinationChild(request.destinationDirectoryId, name, source)
            } else {
                File(source.parentFile ?: error("protected_entry"), name)
            }
        check(!target.toPath().startsWith(source.toPath())) { "invalid_destination" }
        check(!target.exists() && !Files.isSymbolicLink(target.toPath())) { "name_already_exists" }
        check(source.renameTo(target)) { "operation_failed" }
    }

    private fun copyToUniqueDestination(
        source: File,
        destination: File,
    ) {
        val canonicalDestination = destination.canonicalFile
        if (source.isDirectory) {
            check(!canonicalDestination.toPath().startsWith(source.canonicalFile.toPath())) {
                "invalid_destination"
            }
        }
        val target = uniqueCopyTarget(canonicalDestination, source.name, source.isDirectory)
        runCatching { copySafely(source, target) }
            .onFailure { target.deleteRecursively() }
            .getOrThrow()
    }

    private fun copySafely(
        source: File,
        target: File,
    ) {
        check(!Files.isSymbolicLink(source.toPath())) { "access_denied" }
        if (source.isDirectory) {
            check(target.mkdir()) { "operation_failed" }
            val children = source.listFiles() ?: error("access_denied")
            children.forEach { child -> copySafely(child, File(target, child.name)) }
        } else {
            source.copyTo(target, overwrite = false, bufferSize = FILE_COPY_BUFFER_SIZE)
        }
    }

    private fun deleteSafely(source: File): Boolean =
        when {
            Files.isSymbolicLink(source.toPath()) || source.isFile -> source.delete()
            else -> source.listFiles()?.all(::deleteSafely) == true && source.delete()
        }
}

private fun replaceStagedFile(
    sources: List<File>,
    version: String,
) {
    check(sources.size == 2) { "invalid_request" }
    val (target, staged) = sources
    check(staged.name.matches(Regex("skein-[a-f0-9]{32}[.]tmp")) && staged.parentFile == target.parentFile) {
        "invalid_source"
    }
    check(target.isFile && staged.isFile && "${target.length()}:${target.lastModified()}" == version) {
        "version_conflict"
    }
    Files.move(
        staged.toPath(),
        target.toPath(),
        StandardCopyOption.ATOMIC_MOVE,
        StandardCopyOption.REPLACE_EXISTING,
    )
}

private fun uniqueCopyTarget(
    directory: File,
    sourceName: String,
    isDirectory: Boolean,
): File {
    val rawExtension = if (isDirectory) "" else sourceName.substringAfterLast('.', "")
    val extension = rawExtension.takeIf(String::isNotEmpty)?.let { ".$it" }.orEmpty()
    val stem = if (extension.isEmpty()) sourceName else sourceName.dropLast(extension.length)
    var index = 1
    while (true) {
        val suffix = if (index == 1) " copy" else " copy $index"
        val candidate = File(directory, "$stem$suffix$extension")
        if (!candidate.exists()) return candidate
        index += 1
    }
}

private fun validatedName(value: String): String {
    val name = value.trim()
    check(name.isNotEmpty() && name.length <= MAX_ENTRY_NAME_LENGTH) { "invalid_name" }
    check(name != "." && name != ".." && name.none { it == '/' || it == '\\' || it.isISOControl() }) {
        "invalid_name"
    }
    return name
}

private fun createThumbnail(
    browserFile: BrowserFile,
    maxPixelSize: Int,
): Bitmap? =
    when {
        browserFile.mimeType.startsWith("image/") -> imageThumbnail(browserFile.file, maxPixelSize)
        browserFile.mimeType.startsWith("video/") ->
            ThumbnailUtils
                .createVideoThumbnail(browserFile.file, Size(maxPixelSize, maxPixelSize), null)
                .scaledWithin(maxPixelSize)
        browserFile.mimeType == "application/pdf" -> pdfThumbnail(browserFile.file, maxPixelSize)
        else -> null
    }

private fun imageThumbnail(
    file: File,
    maxPixelSize: Int,
): Bitmap? {
    val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
    BitmapFactory.decodeFile(file.path, bounds)
    var sampleSize = 1
    while (bounds.outWidth / sampleSize > maxPixelSize * 2 || bounds.outHeight / sampleSize > maxPixelSize * 2) {
        sampleSize *= 2
    }
    val bitmap = BitmapFactory.decodeFile(file.path, BitmapFactory.Options().apply { inSampleSize = sampleSize })
    return bitmap?.scaledWithin(maxPixelSize)
}

private fun pdfThumbnail(
    file: File,
    maxPixelSize: Int,
): Bitmap? =
    ParcelFileDescriptor.open(file, ParcelFileDescriptor.MODE_READ_ONLY).use { descriptor ->
        PdfRenderer(descriptor).use { renderer ->
            if (renderer.pageCount == 0) return@use null
            renderer.openPage(0).use { page ->
                val scale = minOf(maxPixelSize.toFloat() / page.width, maxPixelSize.toFloat() / page.height, 1f)
                val bitmap =
                    Bitmap.createBitmap(
                        (page.width * scale).toInt().coerceAtLeast(1),
                        (page.height * scale).toInt().coerceAtLeast(1),
                        Bitmap.Config.ARGB_8888,
                    )
                bitmap.eraseColor(android.graphics.Color.WHITE)
                page.render(bitmap, null, null, PdfRenderer.Page.RENDER_MODE_FOR_DISPLAY)
                bitmap
            }
        }
    }

private fun Bitmap.scaledWithin(maxPixelSize: Int): Bitmap {
    if (width <= maxPixelSize && height <= maxPixelSize) return this
    val scale = minOf(maxPixelSize.toFloat() / width, maxPixelSize.toFloat() / height)
    val scaled =
        Bitmap.createScaledBitmap(
            this,
            (width * scale).toInt().coerceAtLeast(1),
            (height * scale).toInt().coerceAtLeast(1),
            true,
        )
    if (scaled !== this) recycle()
    return scaled
}

private fun encodeThumbnail(
    browserFile: BrowserFile,
    edge: Int,
): ByteArray {
    val bitmap = createThumbnail(browserFile, edge) ?: error("preview_unavailable")
    return try {
        ByteArrayOutputStream().use { output ->
            check(bitmap.compress(Bitmap.CompressFormat.JPEG, 82, output)) { "preview_unavailable" }
            output.toByteArray().also { check(it.size <= 512 * 1024) { "preview_too_large" } }
        }
    } finally {
        bitmap.recycle()
    }
}
