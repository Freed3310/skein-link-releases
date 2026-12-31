package com.skeinlink.features.files

import android.content.ContentValues
import android.content.Context
import android.net.Uri
import android.provider.DocumentsContract
import android.provider.MediaStore
import java.io.File
import java.io.FileOutputStream
import java.util.concurrent.atomic.AtomicReference

internal fun restoreTransferDestination(
    storage: FileTransferStorage,
    descriptor: TransferDestinationDescriptor,
): TransferDestination =
    when (descriptor.kind) {
        TransferDestinationKind.MEDIA_STORE ->
            mediaStoreDestination(
                storage.context,
                Uri.parse(descriptor.stagingLocator),
                Uri.parse(descriptor.folderLocator),
            )
        TransferDestinationKind.DOCUMENT ->
            documentDestination(
                storage.context,
                Uri.parse(descriptor.stagingLocator),
                Uri.parse(descriptor.folderLocator),
                requireNotNull(descriptor.finalName),
            )
        TransferDestinationKind.FILESYSTEM ->
            filesystemDestination(
                File(descriptor.stagingLocator),
                File(requireNotNull(descriptor.targetLocator)),
                Uri.parse(descriptor.folderLocator),
            )
    }

internal fun mediaStoreDestination(
    context: Context,
    fileUri: Uri,
    folderUri: Uri,
): TransferDestination =
    TransferDestination(
        fileUri = fileUri,
        folderUri = folderUri,
        descriptor =
            TransferDestinationDescriptor(
                kind = TransferDestinationKind.MEDIA_STORE,
                stagingLocator = fileUri.toString(),
                folderLocator = folderUri.toString(),
            ),
        openOutputAt = { offset ->
            requireNotNull(context.contentResolver.openOutputStream(fileUri, if (offset == 0L) "w" else "wa")) {
                "Android could not open the destination file"
            }
        },
        currentSize = { contentLength(context, fileUri) },
        truncateTo = { truncateDocument(context, fileUri, it) },
        openInput = {
            requireNotNull(context.contentResolver.openInputStream(fileUri)) {
                "Android could not verify the destination file"
            }
        },
        sync = { syncDocument(context, fileUri) },
        publishAction = {
            val changed =
                context.contentResolver.update(
                    fileUri,
                    ContentValues().apply { put(MediaStore.MediaColumns.IS_PENDING, 0) },
                    null,
                    null,
                )
            check(changed == 1) { "Android could not publish the destination file" }
            fileUri
        },
        delete = { context.contentResolver.delete(fileUri, null, null) },
    )

internal fun documentDestination(
    context: Context,
    temporaryUri: Uri,
    folder: Uri,
    fileName: String,
): TransferDestination {
    val currentUri = AtomicReference(temporaryUri)
    return TransferDestination(
        fileUri = temporaryUri,
        folderUri = folder,
        descriptor =
            TransferDestinationDescriptor(
                kind = TransferDestinationKind.DOCUMENT,
                stagingLocator = temporaryUri.toString(),
                folderLocator = folder.toString(),
                finalName = fileName,
            ),
        openOutputAt = { offset ->
            requireNotNull(
                context.contentResolver.openOutputStream(currentUri.get(), if (offset == 0L) "w" else "wa"),
            ) { "Android could not open the destination file" }
        },
        currentSize = { contentLength(context, currentUri.get()) },
        truncateTo = { truncateDocument(context, currentUri.get(), it) },
        openInput = {
            requireNotNull(context.contentResolver.openInputStream(currentUri.get())) {
                "Android could not verify the destination file"
            }
        },
        sync = { syncDocument(context, currentUri.get()) },
        publishAction = {
            requireNotNull(
                DocumentsContract.renameDocument(context.contentResolver, currentUri.get(), fileName),
            ) { "Android could not atomically publish the destination file" }
                .also(currentUri::set)
        },
        delete = { context.contentResolver.delete(currentUri.get(), null, null) },
    )
}

private fun syncDocument(
    context: Context,
    uri: Uri,
) {
    requireNotNull(context.contentResolver.openFileDescriptor(uri, "rw")) {
        "Android could not sync the destination file"
    }.use { descriptor -> descriptor.fileDescriptor.sync() }
}

private fun truncateDocument(
    context: Context,
    uri: Uri,
    size: Long,
) {
    requireNotNull(context.contentResolver.openFileDescriptor(uri, "rw")) {
        "Android could not truncate the destination file"
    }.use { descriptor ->
        FileOutputStream(descriptor.fileDescriptor).channel.use { channel ->
            channel.truncate(size)
            channel.force(true)
        }
    }
}

internal fun contentLength(
    context: Context,
    uri: Uri,
): Long =
    context.contentResolver.openAssetFileDescriptor(uri, "r")?.use { descriptor ->
        descriptor.length.takeIf { it >= 0L }
    } ?: 0L
