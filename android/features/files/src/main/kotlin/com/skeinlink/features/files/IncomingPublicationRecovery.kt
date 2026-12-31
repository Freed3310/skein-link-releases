package com.skeinlink.features.files

import android.content.Context
import android.net.Uri
import android.provider.DocumentsContract
import android.provider.MediaStore
import java.io.File

internal fun recoverPublishingTransfer(
    storage: FileTransferStorage,
    record: IncomingTransferRecord,
): Uri? {
    val descriptor = record.destination
    val published = publishedDestination(storage.context, descriptor)
    return if (published != null && verifiedContent(storage.context, published, record)) {
        published
    } else {
        runCatching { restoreTransferDestination(storage, descriptor) }
            .getOrNull()
            ?.takeIf { verifiedContent(storage.context, it.fileUri, record) }
            ?.also(TransferDestination::publish)
            ?.fileUri
    }
}

private fun publishedDestination(
    context: Context,
    descriptor: TransferDestinationDescriptor,
): Uri? =
    when (descriptor.kind) {
        TransferDestinationKind.FILESYSTEM -> descriptor.targetLocator?.let { Uri.fromFile(File(it)) }
        TransferDestinationKind.DOCUMENT -> findPublishedDocument(context, descriptor)
        TransferDestinationKind.MEDIA_STORE ->
            Uri.parse(descriptor.stagingLocator).takeIf { isMediaStorePublished(context, it) }
    }

private fun isMediaStorePublished(
    context: Context,
    uri: Uri,
): Boolean =
    context.contentResolver
        .query(uri, arrayOf(MediaStore.MediaColumns.IS_PENDING), null, null, null)
        ?.use { cursor -> cursor.moveToFirst() && cursor.getInt(0) == 0 }
        ?: false

private fun findPublishedDocument(
    context: Context,
    descriptor: TransferDestinationDescriptor,
): Uri? {
    val folder = Uri.parse(descriptor.folderLocator)
    val children =
        runCatching {
            DocumentsContract.buildChildDocumentsUriUsingTree(folder, DocumentsContract.getDocumentId(folder))
        }.getOrNull()
    val documentId =
        descriptor.finalName?.let { finalName ->
            children?.let { childUri ->
                context.contentResolver
                    .query(
                        childUri,
                        arrayOf(
                            DocumentsContract.Document.COLUMN_DOCUMENT_ID,
                            DocumentsContract.Document.COLUMN_DISPLAY_NAME,
                        ),
                        null,
                        null,
                        null,
                    )?.use { cursor ->
                        val idColumn = cursor.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_DOCUMENT_ID)
                        val nameColumn = cursor.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_DISPLAY_NAME)
                        generateSequence { if (cursor.moveToNext()) cursor else null }
                            .firstOrNull { it.getString(nameColumn) == finalName }
                            ?.getString(idColumn)
                    }
            }
        }
    return documentId?.let { DocumentsContract.buildDocumentUriUsingTree(folder, it) }
}

private fun verifiedContent(
    context: Context,
    uri: Uri,
    record: IncomingTransferRecord,
): Boolean =
    runCatching {
        if (uri.scheme == "file") {
            val file = File(requireNotNull(uri.path))
            file.length() == record.sizeBytes &&
                file.inputStream().use(::sha256Hex) == record.expectedSha256
        } else {
            contentLength(context, uri) == record.sizeBytes &&
                context.contentResolver.openInputStream(uri)?.use(::sha256Hex) == record.expectedSha256
        }
    }.getOrDefault(false)
