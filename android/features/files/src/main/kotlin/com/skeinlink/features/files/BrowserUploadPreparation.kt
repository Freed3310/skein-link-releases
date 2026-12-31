package com.skeinlink.features.files

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import java.io.File
import java.nio.file.Files
import java.util.UUID
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream

private const val BROWSER_FOLDER_ARCHIVE_MIME = "application/x-skein-folder+zip"

internal data class PreparedBrowserUpload(
    val metadata: FileMetadata,
    val uploadFile: File,
    val temporaryFile: File?,
)

internal fun prepareBrowserUpload(
    context: Context,
    browserFile: BrowserFile,
    maxPreviewPixelSize: Int = 0,
): PreparedBrowserUpload =
    when {
        maxPreviewPixelSize > 0 && browserFile.mimeType.startsWith("image/") && !browserFile.isDirectory ->
            createBoundedImagePreview(context, browserFile, maxPreviewPixelSize)
                ?: prepareBrowserFile(browserFile)
        !browserFile.isDirectory -> prepareBrowserFile(browserFile)
        else -> prepareBrowserArchive(context, browserFile)
    }

private fun prepareBrowserFile(browserFile: BrowserFile): PreparedBrowserUpload =
    PreparedBrowserUpload(
        metadata = FileMetadata(browserFile.name, browserFile.mimeType, browserFile.sizeBytes),
        uploadFile = browserFile.file,
        temporaryFile = null,
    )

private fun prepareBrowserArchive(
    context: Context,
    browserFile: BrowserFile,
): PreparedBrowserUpload {
    val archiveDirectory = File(context.cacheDir, "browser-folders").apply { mkdirs() }
    check(archiveDirectory.isDirectory) { "Could not prepare folder download" }
    val archive = File(archiveDirectory, "${UUID.randomUUID()}.zip")
    runCatching { writeFolderArchive(browserFile.file, archive) }
        .onFailure { archive.delete() }
        .getOrThrow()
    return PreparedBrowserUpload(
        metadata = FileMetadata(browserFile.name, BROWSER_FOLDER_ARCHIVE_MIME, archive.length()),
        uploadFile = archive,
        temporaryFile = archive,
    )
}

private fun createBoundedImagePreview(
    context: Context,
    browserFile: BrowserFile,
    maxPixelSize: Int,
): PreparedBrowserUpload? =
    runCatching {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeFile(browserFile.file.path, bounds)
        check(bounds.outWidth > 0 && bounds.outHeight > 0)
        var sample = 1
        while (maxOf(bounds.outWidth / sample, bounds.outHeight / sample) > maxPixelSize * 2) {
            sample *= 2
        }
        val bitmap =
            requireNotNull(
                BitmapFactory.decodeFile(
                    browserFile.file.path,
                    BitmapFactory.Options().apply { inSampleSize = sample },
                ),
            )
        val scale = minOf(1f, maxPixelSize.toFloat() / maxOf(bitmap.width, bitmap.height))
        val resized =
            if (scale < 1f) {
                Bitmap
                    .createScaledBitmap(
                        bitmap,
                        (bitmap.width * scale).toInt().coerceAtLeast(1),
                        (bitmap.height * scale).toInt().coerceAtLeast(1),
                        true,
                    ).also {
                        bitmap.recycle()
                    }
            } else {
                bitmap
            }
        val target = File.createTempFile("skeinlink-preview-", ".jpg", context.cacheDir)
        target.outputStream().use { output ->
            check(resized.compress(Bitmap.CompressFormat.JPEG, 88, output))
        }
        resized.recycle()
        PreparedBrowserUpload(
            metadata = FileMetadata(browserFile.name, "image/jpeg", target.length()),
            uploadFile = target,
            temporaryFile = target,
        )
    }.getOrNull()

internal fun writeFolderArchive(
    sourceDirectory: File,
    archive: File,
) {
    val root = sourceDirectory.canonicalFile
    check(root.isDirectory && root.canRead()) { "not_a_readable_file" }
    ZipOutputStream(archive.outputStream().buffered()).use { output ->
        appendFolderArchiveEntries(root, root, "", output)
    }
}

private fun appendFolderArchiveEntries(
    root: File,
    directory: File,
    relativePrefix: String,
    output: ZipOutputStream,
) {
    check(!Files.isSymbolicLink(directory.toPath())) { "access_denied" }
    val children = directory.listFiles()?.sortedBy { it.name } ?: error("access_denied")
    children.forEach { child ->
        check(!Files.isSymbolicLink(child.toPath())) { "access_denied" }
        val canonical = child.canonicalFile
        check(canonical.toPath().startsWith(root.toPath())) { "access_denied" }
        val relative = if (relativePrefix.isEmpty()) child.name else "$relativePrefix/${child.name}"
        if (canonical.isDirectory) {
            output.putNextEntry(ZipEntry("$relative/"))
            output.closeEntry()
            appendFolderArchiveEntries(root, canonical, relative, output)
        } else {
            check(canonical.isFile && canonical.canRead()) { "not_a_readable_file" }
            output.putNextEntry(ZipEntry(relative).apply { time = canonical.lastModified() })
            canonical.inputStream().use { input -> input.copyTo(output, FILE_COPY_BUFFER_SIZE) }
            output.closeEntry()
        }
    }
}
