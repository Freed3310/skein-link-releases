package com.skeinlink.features.files

import android.content.ActivityNotFoundException
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.media.MediaMetadataRetriever
import android.net.Uri
import android.provider.DocumentsContract
import android.provider.MediaStore
import android.util.Log
import android.util.Size
import java.io.File
import java.io.FileOutputStream
import java.io.InputStream
import java.io.OutputStream
import java.io.RandomAccessFile
import java.util.UUID

private const val ANY_MIME_TYPE = "*/*"
private const val TAG = "FileTransfer"
private const val DEFAULT_DOWNLOAD_RELATIVE_PATH = "Download"
private const val SKEIN_LINK_FOLDER_NAME = "Skein Link"
private const val EXTERNAL_STORAGE_AUTHORITY = "com.android.externalstorage.documents"

internal class FileTransferStorage(
    internal val context: Context,
) {
    private val storageSettings = FileStorageSettingsStore.getInstance(context)

    fun createDestination(
        fileName: String,
        mimeType: String,
    ): TransferDestination {
        val settings = storageSettings.settings.value
        val treeUri = settings.treeUri?.let(Uri::parse)
        return if (treeUri == null) {
            createMediaStoreDestination(fileName, mimeType, settings.createSkeinLinkFolder)
        } else {
            createDocumentDestination(treeUri, fileName, mimeType, settings.createSkeinLinkFolder)
        }
    }

    fun createSyncPackageDestination(transferId: String): TransferDestination {
        val directory = context.filesDir.resolve("sync-folder/incoming").apply { mkdirs() }
        val staging = directory.resolve(".$transferId.part")
        val target = directory.resolve("$transferId$SYNC_FOLDER_PACKAGE_EXTENSION")
        return filesystemDestination(staging, target, Uri.fromFile(directory))
    }

    fun createPreview(
        uri: Uri,
        transferId: String,
        mimeType: String,
    ): String? {
        if (!mimeType.startsWith("image/") && !mimeType.startsWith("video/")) return null
        return runCatching {
            val bitmap = requireNotNull(loadMediaThumbnail(context, uri, mimeType)) { "Could not create preview" }
            val directory = context.filesDir.resolve("file-transfer-previews").apply { mkdirs() }
            val target = directory.resolve("$transferId.jpg")
            FileOutputStream(target).use { output ->
                check(bitmap.compress(Bitmap.CompressFormat.JPEG, 86, output)) { "Could not encode preview" }
            }
            bitmap.recycle()
            target.absolutePath
        }.getOrNull()
    }

    fun sourceFolderUri(uri: Uri): String? {
        val documentFolder = documentFolderUri(uri)
        return documentFolder ?: mediaStoreFolderUri(uri)
    }

    private fun createMediaStoreDestination(
        fileName: String,
        mimeType: String,
        createSubfolder: Boolean,
    ): TransferDestination =
        createMediaDestination(
            fileName = fileName,
            mimeType = mimeType,
            relativePath =
                if (createSubfolder) {
                    "$DEFAULT_DOWNLOAD_RELATIVE_PATH/$SKEIN_LINK_FOLDER_NAME"
                } else {
                    DEFAULT_DOWNLOAD_RELATIVE_PATH
                },
            collection = MediaStore.Downloads.EXTERNAL_CONTENT_URI,
        )

    internal fun createMediaDestination(
        fileName: String,
        mimeType: String,
        relativePath: String,
        collection: Uri,
    ): TransferDestination {
        val values =
            ContentValues().apply {
                put(MediaStore.MediaColumns.DISPLAY_NAME, fileName)
                put(MediaStore.MediaColumns.MIME_TYPE, mimeType)
                put(MediaStore.MediaColumns.RELATIVE_PATH, relativePath)
                put(MediaStore.MediaColumns.IS_PENDING, 1)
            }
        val fileUri =
            requireNotNull(context.contentResolver.insert(collection, values)) {
                "Android could not create the destination file"
            }
        return mediaStoreDestination(context, fileUri, externalStorageDocumentUri(relativePath))
    }

    private fun createDocumentDestination(
        treeUri: Uri,
        fileName: String,
        mimeType: String,
        createSubfolder: Boolean,
    ): TransferDestination {
        check(treeUri.authority == EXTERNAL_STORAGE_AUTHORITY) {
            "Selected document provider cannot guarantee atomic file publication"
        }
        val root = DocumentsContract.buildDocumentUriUsingTree(treeUri, DocumentsContract.getTreeDocumentId(treeUri))
        val folder = if (createSubfolder) findOrCreateDirectory(treeUri, root, SKEIN_LINK_FOLDER_NAME) else root
        val temporaryUri =
            requireNotNull(
                DocumentsContract.createDocument(
                    context.contentResolver,
                    folder,
                    mimeType,
                    ".skein-${UUID.randomUUID()}.part",
                ),
            ) {
                "Android could not create the temporary destination file"
            }
        return documentDestination(context, temporaryUri, folder, fileName)
    }

    private fun findOrCreateDirectory(
        treeUri: Uri,
        parent: Uri,
        name: String,
    ): Uri {
        val children =
            DocumentsContract.buildChildDocumentsUriUsingTree(treeUri, DocumentsContract.getDocumentId(parent))
        val existing =
            context.contentResolver
                .query(
                    children,
                    arrayOf(
                        DocumentsContract.Document.COLUMN_DOCUMENT_ID,
                        DocumentsContract.Document.COLUMN_DISPLAY_NAME,
                        DocumentsContract.Document.COLUMN_MIME_TYPE,
                    ),
                    null,
                    null,
                    null,
                )?.use { cursor ->
                    val idColumn = cursor.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_DOCUMENT_ID)
                    val nameColumn = cursor.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_DISPLAY_NAME)
                    val typeColumn = cursor.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_MIME_TYPE)
                    generateSequence { if (cursor.moveToNext()) cursor else null }
                        .firstOrNull {
                            it.getString(nameColumn) == name &&
                                it.getString(typeColumn) == DocumentsContract.Document.MIME_TYPE_DIR
                        }?.getString(idColumn)
                }
        return existing?.let { DocumentsContract.buildDocumentUriUsingTree(treeUri, it) }
            ?: requireNotNull(
                DocumentsContract.createDocument(
                    context.contentResolver,
                    parent,
                    DocumentsContract.Document.MIME_TYPE_DIR,
                    name,
                ),
            ) { "Android could not create the Skein Link folder" }
    }

    private fun documentFolderUri(uri: Uri): String? {
        val isExternalDocument =
            DocumentsContract.isDocumentUri(context, uri) && uri.authority == EXTERNAL_STORAGE_AUTHORITY
        return when {
            DocumentsContract.isTreeUri(uri) -> uri.toString()
            !isExternalDocument -> null
            else ->
                runCatching { DocumentsContract.getDocumentId(uri) }
                    .getOrNull()
                    ?.let { documentId ->
                        val separator = documentId.lastIndexOf('/')
                        if (separator > documentId.indexOf(':')) {
                            DocumentsContract
                                .buildDocumentUri(uri.authority, documentId.substring(0, separator))
                                .toString()
                        } else {
                            null
                        }
                    }
        }
    }

    private fun mediaStoreFolderUri(uri: Uri): String? =
        runCatching {
            context.contentResolver
                .query(uri, arrayOf(MediaStore.MediaColumns.RELATIVE_PATH), null, null, null)
                ?.use { cursor -> if (cursor.moveToFirst()) cursor.getString(0)?.trimEnd('/') else null }
        }.getOrNull()?.let(::externalStorageDocumentUri)?.toString()
}

internal fun createPhotoDestination(
    context: Context,
    fileName: String,
    mimeType: String,
    directoryId: String,
): TransferDestination {
    val collection =
        if (mimeType.startsWith("video/")) {
            MediaStore.Video.Media.EXTERNAL_CONTENT_URI
        } else {
            MediaStore.Images.Media.EXTERNAL_CONTENT_URI
        }
    return FileTransferStorage(context).createMediaDestination(
        fileName = fileName,
        mimeType = mimeType,
        relativePath = mediaRelativePath(context, directoryId) ?: "Pictures/$SKEIN_LINK_FOLDER_NAME",
        collection = collection,
    )
}

private fun mediaRelativePath(
    context: Context,
    directoryId: String,
): String? {
    val bucketId =
        directoryId
            .removePrefix("media:album:")
            .takeIf { directoryId.startsWith("media:album:") }
            ?: return null
    return context.contentResolver
        .query(
            MediaStore.Files.getContentUri(MediaStore.VOLUME_EXTERNAL),
            arrayOf(MediaStore.MediaColumns.RELATIVE_PATH),
            "${MediaStore.MediaColumns.BUCKET_ID}=?",
            arrayOf(bucketId),
            "${MediaStore.MediaColumns.DATE_MODIFIED} DESC",
        )?.use { cursor ->
            if (cursor.moveToFirst()) cursor.getString(0)?.trim('/')?.takeIf(String::isNotBlank) else null
        }
}

fun openTransferLocation(
    context: Context,
    item: FileTransferItem,
) {
    if (item.direction == FileTransferDirection.RECEIVED) {
        receivedFileChooser(context, item)?.let { chooser ->
            try {
                context.startActivity(chooser)
            } catch (error: ActivityNotFoundException) {
                Log.i(TAG, "No activity can open ${item.fileName}", error)
            }
        }
    } else {
        item.localUri?.let(Uri::parse)?.let { openFile(context, it, item.fileName) }
    }
}

internal fun receivedFileChooser(
    context: Context,
    item: FileTransferItem,
): Intent? {
    val uri = item.localUri?.let(Uri::parse)?.let { viewerUri(context, it) }
    return if (item.direction != FileTransferDirection.RECEIVED || uri == null) {
        null
    } else {
        val reportedMime = runCatching { context.contentResolver.getType(uri) }.getOrNull() ?: item.mimeType
        val mimeType = resolveMimeType(item.fileName, reportedMime)
        val view =
            Intent(Intent.ACTION_VIEW)
                .setDataAndType(uri, mimeType)
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        Intent
            .createChooser(view, context.getString(R.string.files_open_with))
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_GRANT_READ_URI_PERMISSION)
    }
}

private fun openFile(
    context: Context,
    uri: Uri,
    fileName: String,
) {
    viewerUri(context, uri)?.let { shareableUri ->
        val mimeType = resolveMimeType(fileName, context.contentResolver.getType(shareableUri))
        if (startViewer(context, shareableUri, mimeType, useChooser = false)) return
        if (startViewer(context, shareableUri, ANY_MIME_TYPE, useChooser = true)) return
        Log.w(TAG, "Nothing on this device can open $fileName ($mimeType)")
    }
}

private fun startViewer(
    context: Context,
    uri: Uri,
    mimeType: String,
    useChooser: Boolean,
): Boolean {
    val view =
        Intent(Intent.ACTION_VIEW)
            .setDataAndType(uri, mimeType)
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
    val intent = if (useChooser) Intent.createChooser(view, null) else view
    intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_GRANT_READ_URI_PERMISSION)
    return try {
        context.startActivity(intent)
        true
    } catch (error: ActivityNotFoundException) {
        Log.i(TAG, "No activity handles $mimeType", error)
        false
    }
}

private fun externalStorageDocumentUri(relativePath: String): Uri =
    DocumentsContract.buildDocumentUri(EXTERNAL_STORAGE_AUTHORITY, "primary:${relativePath.trim('/')}")

internal fun loadMediaThumbnail(
    context: Context,
    uri: Uri,
    mimeType: String,
): Bitmap? =
    if (mimeType.startsWith("video/")) {
        val retriever = MediaMetadataRetriever()
        try {
            retriever.setDataSource(context, uri)
            retriever.getFrameAtTime(-1, MediaMetadataRetriever.OPTION_CLOSEST_SYNC)?.scaledPreview()
        } finally {
            retriever.release()
        }
    } else {
        context.contentResolver.loadThumbnail(uri, Size(192, 192), null)
    }

private fun Bitmap.scaledPreview(): Bitmap {
    val longestSide = maxOf(width, height)
    if (longestSide <= 192) return this
    val scale = 192f / longestSide
    return Bitmap.createScaledBitmap(this, (width * scale).toInt(), (height * scale).toInt(), true).also {
        if (it !== this) recycle()
    }
}

internal class TransferDestination(
    fileUri: Uri,
    val folderUri: Uri,
    val descriptor: TransferDestinationDescriptor,
    val openOutputAt: (Long) -> OutputStream,
    val currentSize: () -> Long,
    val truncateTo: (Long) -> Unit,
    val openInput: () -> InputStream,
    val sync: () -> Unit,
    private val publishAction: () -> Uri,
    val delete: () -> Unit,
) {
    var fileUri: Uri = fileUri
        private set

    fun publish() {
        fileUri = publishAction()
    }
}

internal fun filesystemDestination(
    staging: File,
    target: File,
    folderUri: Uri,
): TransferDestination =
    TransferDestination(
        fileUri = Uri.fromFile(staging),
        folderUri = folderUri,
        descriptor =
            TransferDestinationDescriptor(
                kind = TransferDestinationKind.FILESYSTEM,
                stagingLocator = staging.absolutePath,
                folderLocator = folderUri.toString(),
                targetLocator = target.absolutePath,
            ),
        openOutputAt = { offset -> FileOutputStream(staging, offset > 0L) },
        currentSize = { staging.length() },
        truncateTo = { size -> RandomAccessFile(staging, "rw").use { it.setLength(size) } },
        openInput = staging::inputStream,
        sync = { FileOutputStream(staging, true).use { it.fd.sync() } },
        publishAction = {
            commitAtomicSibling(staging, target)
            Uri.fromFile(target)
        },
        delete = {
            staging.delete()
        },
    )
