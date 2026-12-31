package com.skeinlink.features.files

import android.content.Context
import android.net.Uri
import java.io.File
import java.nio.file.AtomicMoveNotSupportedException
import java.nio.file.Files
import java.nio.file.StandardCopyOption

internal class BrowserUploadDestinationFactory(
    private val contextProvider: () -> Context?,
    private val hasAllFilesAccess: () -> Boolean,
    private val resolveDirectory: (String) -> File?,
) {
    fun create(
        directoryId: String,
        fileName: String,
        mimeType: String,
        transferId: String,
        sizeBytes: Long = 0L,
        allowRenameOnConflict: Boolean = true,
    ): TransferDestination {
        val context = requireNotNull(contextProvider()) { "upload_not_available" }
        if (directoryId.startsWith(MEDIA_ID_PREFIX)) {
            check(mimeType.startsWith("image/") || mimeType.startsWith("video/")) { "unsupported_media_type" }
            return createPhotoDestination(context, safeName(fileName), mimeType, directoryId)
        }
        check(hasAllFilesAccess()) { "permission_required" }
        val directory = resolveDirectory(directoryId) ?: error("entry_not_found")
        check(directory.isDirectory && directory.canWrite()) { "not_a_writable_directory" }
        val safeFileName = safeName(fileName)
        val target =
            if (allowRenameOnConflict) {
                uniqueChild(directory, safeFileName)
            } else {
                directory.resolve(safeFileName).also { candidate ->
                    check(!candidate.exists() && !Files.isSymbolicLink(candidate.toPath())) {
                        "name_already_exists"
                    }
                }
            }
        val staging = directory.resolve(".${safeName(transferId)}.skeinpart")
        if (staging.exists()) {
            check(staging.isFile && !Files.isSymbolicLink(staging.toPath())) { "invalid_staging_file" }
        }
        if (sizeBytes > 0L) checkAvailableSpace(directory, sizeBytes)
        return filesystemDestination(staging, target, Uri.fromFile(directory))
    }
}

internal fun checkAvailableSpace(
    directory: File,
    requiredBytes: Long,
) {
    check(!hasInsufficientSpace(directory, requiredBytes)) { "insufficient_space" }
}

internal fun hasInsufficientSpace(
    directory: File?,
    requiredBytes: Long,
): Boolean {
    if (directory == null || requiredBytes <= 0L) return false
    val usable = directory.usableSpace
    return usable > 0L && usable < requiredBytes
}

internal fun precheckFilesystemPartial(
    ledger: IncomingTransferLedger,
    record: IncomingTransferRecord,
    isExplorer: Boolean,
): IncomingTransferResolution? {
    val target =
        record.destination.targetLocator
            ?.takeIf { record.destination.kind == TransferDestinationKind.FILESYSTEM }
            ?.let(::File)
    val targetConflict = target != null && isExplorer && (target.exists() || Files.isSymbolicLink(target.toPath()))
    val remaining = (record.sizeBytes - record.confirmedOffset).coerceAtLeast(0L)
    return when {
        targetConflict -> {
            safeDeleteOwnedStaging(record.destination.stagingLocator)
            ledger.terminate(record.transferId, IncomingTransferState.FAILED, "name_already_exists")
            IncomingTransferResolution(terminalSuccess = false, terminalError = "name_already_exists")
        }
        target != null && hasInsufficientSpace(target.parentFile, remaining) ->
            IncomingTransferResolution(terminalSuccess = false, terminalError = "insufficient_space")
        else -> null
    }
}

internal fun commitAtomicSibling(
    staging: File,
    target: File,
) {
    check(staging.canonicalFile.parentFile == target.canonicalFile.parentFile) {
        "Staging file must be a sibling of its destination"
    }
    check(!target.exists()) { "Destination file appeared before commit" }
    try {
        Files.move(staging.toPath(), target.toPath(), StandardCopyOption.ATOMIC_MOVE)
    } catch (error: AtomicMoveNotSupportedException) {
        throw IllegalStateException("Destination filesystem cannot atomically publish files", error)
    }
}

private fun uniqueChild(
    directory: File,
    requestedName: String,
): File {
    val direct = directory.resolve(requestedName)
    if (!direct.exists()) return direct
    val dot = requestedName.lastIndexOf('.')
    val stem = if (dot > 0) requestedName.substring(0, dot) else requestedName
    val extension = if (dot > 0) requestedName.substring(dot) else ""
    var suffix = 2
    while (true) {
        val candidate = directory.resolve("$stem ($suffix)$extension")
        if (!candidate.exists()) return candidate
        suffix += 1
    }
}
