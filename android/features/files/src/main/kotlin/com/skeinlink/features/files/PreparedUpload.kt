package com.skeinlink.features.files
import android.content.Context
import android.net.Uri
import android.os.SystemClock
import android.util.Log
import androidx.core.content.FileProvider
import java.io.File
import java.io.FileInputStream
import java.io.InputStream

internal data class PreparedUpload(
    val metadata: FileMetadata,
    val temporaryFile: File?,
    val retainedFile: File?,
    val historyUri: Uri,
    val openInput: () -> InputStream,
)

internal fun prepareDirectUpload(
    context: Context,
    uri: Uri,
    metadata: FileMetadata,
): PreparedUpload {
    if (metadata.sizeBytes >= 0L) {
        return PreparedUpload(metadata, null, null, uri) {
            requireNotNull(context.contentResolver.openInputStream(uri)) {
                "Selected file is no longer readable"
            }
        }
    }
    val temporaryFile = File.createTempFile("skeinlink-upload-", ".tmp", context.cacheDir)
    requireNotNull(context.contentResolver.openInputStream(uri)).use { input ->
        temporaryFile.outputStream().use { output -> input.copyTo(output, FILE_COPY_BUFFER_SIZE) }
    }
    return PreparedUpload(
        metadata = metadata.copy(sizeBytes = temporaryFile.length()),
        temporaryFile = temporaryFile,
        retainedFile = null,
        historyUri = uri,
        openInput = { FileInputStream(temporaryFile) },
    )
}

internal fun retainUploadSource(
    context: Context,
    uri: Uri,
    transferId: String,
    metadata: FileMetadata,
    checkActive: () -> Unit = {},
): PreparedUpload {
    val directory = context.filesDir.resolve("file-transfer-sources/$transferId").apply { mkdirs() }
    var retained = false
    try {
        val retainedFile = directory.resolve(metadata.displayName)
        copyRetainedSource(context, uri, retainedFile, checkActive)
        val retainedUri =
            FileProvider.getUriForFile(
                context,
                "${context.packageName}.transfer-files",
                retainedFile,
            )
        return PreparedUpload(
            metadata = metadata.copy(sizeBytes = retainedFile.length()),
            temporaryFile = null,
            retainedFile = retainedFile,
            historyUri = retainedUri,
            openInput = { FileInputStream(retainedFile) },
        ).also { retained = true }
    } finally {
        if (!retained) directory.deleteRecursively()
    }
}

private fun copyRetainedSource(
    context: Context,
    uri: Uri,
    target: File,
    checkActive: () -> Unit,
) {
    requireNotNull(context.contentResolver.openInputStream(uri)).use { input ->
        target.outputStream().use { output ->
            val buffer = ByteArray(FILE_COPY_BUFFER_SIZE)
            var count = input.read(buffer)
            while (count >= 0) {
                checkActive()
                output.write(buffer, 0, count)
                count = input.read(buffer)
            }
            output.fd.sync()
        }
    }
}

internal fun FileTransferFailure.wireDetail(error: Throwable): String = "$name: ${error.message.orEmpty()}".take(160)

internal fun logFailure(
    transferId: String,
    fileName: String,
    direction: String,
    error: Throwable,
): FileTransferFailure {
    val failure = classifyFileTransferFailure(error)
    Log.w(TAG, "$direction failed: $fileName id=$transferId reason=$failure", error)
    return failure
}

private const val TAG = "FileTransfer"

internal const val FILE_COPY_BUFFER_SIZE = 1024 * 1024
internal const val MAX_TOKEN_LENGTH = 128

internal fun prepareUploadTimed(
    context: Context,
    uri: Uri,
    transferId: String,
    retainSource: Boolean,
    checkActive: () -> Unit = {},
): PreparedUpload {
    val startedAt = SystemClock.elapsedRealtime()
    val prepared =
        if (retainSource) {
            retainUploadSource(context, uri, transferId, readFileMetadata(context, uri), checkActive)
        } else {
            prepareUpload(context, uri, transferId, false)
        }
    val elapsed = SystemClock.elapsedRealtime() - startedAt
    if (retainSource && elapsed > 0L) {
        val megabytes = prepared.metadata.sizeBytes.toDouble() / (1024 * 1024)
        Log.i(TAG, "Retained a %.1f MB source in %.1f s before sending".format(megabytes, elapsed / 1000.0))
    }
    return prepared
}
