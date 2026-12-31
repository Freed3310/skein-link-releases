package com.skeinlink.features.files

import android.content.ContentProvider
import android.content.ContentValues
import android.content.Context
import android.content.pm.ProviderInfo
import android.database.Cursor
import android.database.MatrixCursor
import android.net.Uri
import android.os.Bundle
import android.os.CancellationSignal
import android.os.ParcelFileDescriptor
import android.provider.DocumentsContract
import android.provider.DocumentsProvider
import org.robolectric.RuntimeEnvironment
import org.robolectric.shadows.ShadowContentResolver
import java.io.File

@Suppress("TooManyFunctions")
internal class SyncFolderProviderFixture : DocumentsProvider() {
    val app: Context = RuntimeEnvironment.getApplication()
    val directory: File = app.cacheDir.resolve("sync-provider-fixture").apply { mkdirs() }
    val tree: Uri = DocumentsContract.buildTreeDocumentUri(AUTHORITY, "root")
    var notifying = true
    var unknownModifiedTime = false
    var nullListing = false
    var listings = 0
    var listedRows = 0
    var readBytes = 0L
    var beforeCreate: ((String) -> Unit)? = null
    var beforeRename: ((String, String) -> Unit)? = null
    var afterRename: (() -> Unit)? = null
    var afterDelete: (() -> Unit)? = null
    var beforeOpen: ((String, String) -> Unit)? = null
    var beforeList: (() -> Unit)? = null
    var stableDocumentIds = false
    private val renamedIds = mutableMapOf<String, String>()

    fun install() {
        attachInfo(
            app,
            ProviderInfo().apply {
                authority = AUTHORITY
                exported = true
                grantUriPermissions = true
                readPermission = "android.permission.MANAGE_DOCUMENTS"
                writePermission = "android.permission.MANAGE_DOCUMENTS"
            },
        )
        val delegate = this
        val bridge =
            object : ContentProvider() {
                override fun onCreate() = true

                override fun query(
                    uri: Uri,
                    projection: Array<out String>?,
                    selection: String?,
                    selectionArgs: Array<out String>?,
                    sortOrder: String?,
                ): Cursor? = delegate.query(uri, projection, Bundle(), null)

                override fun getType(uri: Uri): String? = delegate.getType(uri)

                override fun insert(
                    uri: Uri,
                    values: ContentValues?,
                ): Uri? = error("Unused fixture operation")

                override fun update(
                    uri: Uri,
                    values: ContentValues?,
                    selection: String?,
                    selectionArgs: Array<out String>?,
                ): Int = error("Unused fixture operation")

                override fun delete(
                    uri: Uri,
                    selection: String?,
                    selectionArgs: Array<out String>?,
                ): Int = error("Unused fixture operation")

                override fun openFile(
                    uri: Uri,
                    mode: String,
                ): ParcelFileDescriptor = delegate.openDocument(DocumentsContract.getDocumentId(uri), mode, null)

                override fun call(
                    method: String,
                    arg: String?,
                    extras: Bundle?,
                ): Bundle? = delegate.call(method, arg, extras)
            }
        bridge.attachInfo(app, ProviderInfo().apply { authority = AUTHORITY })
        ShadowContentResolver.registerProviderInternal(AUTHORITY, bridge)
    }

    fun write(
        path: String,
        text: String,
        modified: Long = 1000,
    ) {
        val file = directory.resolve(path)
        file.parentFile!!.mkdirs()
        file.writeText(text)
        check(file.setLastModified(modified))
        notifyDocument("root/$path")
    }

    fun remove(path: String) {
        check(directory.resolve(path).delete())
        notifyDocument("root/$path")
    }

    fun moveKeepingId(
        path: String,
        destination: String,
    ) {
        val target = directory.resolve(destination)
        target.parentFile!!.mkdirs()
        check(directory.resolve(path).renameTo(target))
        renamedIds["root/$path"] = "root/$destination"
        notifyDocument("root/$path")
    }

    override fun onCreate() = true

    override fun queryRoots(projection: Array<out String>?): Cursor = MatrixCursor(projection ?: emptyArray())

    override fun queryDocument(
        documentId: String,
        projection: Array<out String>?,
    ): Cursor = MatrixCursor(projection ?: columns).apply { addFile(this, documentId, file(documentId)) }

    override fun queryChildDocuments(
        parentDocumentId: String,
        projection: Array<out String>?,
        sortOrder: String?,
    ): Cursor? {
        beforeList?.invoke()
        listings++
        if (nullListing) return null
        return MatrixCursor(projection ?: columns).apply {
            file(parentDocumentId).listFiles().orEmpty().sortedBy(File::getName).forEach { child ->
                listedRows++
                addFile(this, "$parentDocumentId/${child.name}", child)
            }
        }
    }

    override fun openDocument(
        documentId: String,
        mode: String,
        signal: CancellationSignal?,
    ): ParcelFileDescriptor {
        beforeOpen?.invoke(documentId, mode)
        val document = file(documentId)
        if (mode == "r") readBytes += document.length()
        return ParcelFileDescriptor.open(document, ParcelFileDescriptor.parseMode(mode))
    }

    override fun createDocument(
        parentDocumentId: String,
        mimeType: String,
        displayName: String,
    ): String {
        beforeCreate?.invoke(displayName)
        val target = file(parentDocumentId).resolve(displayName)
        check(if (mimeType == DocumentsContract.Document.MIME_TYPE_DIR) target.mkdir() else target.createNewFile())
        return "$parentDocumentId/$displayName".also(::notifyDocument)
    }

    override fun renameDocument(
        documentId: String,
        displayName: String,
    ): String? {
        beforeRename?.invoke(documentId, displayName)
        val old = file(documentId)
        check(old.renameTo(old.parentFile!!.resolve(displayName)))
        val renamed = "${documentId.substringBeforeLast('/')}/$displayName"
        if (stableDocumentIds) renamedIds[documentId] = renamed
        afterRename?.invoke()
        notifyDocument(renamed)
        return if (stableDocumentIds) null else renamed
    }

    override fun deleteDocument(documentId: String) {
        check(file(documentId).deleteRecursively())
        notifyDocument(documentId)
        afterDelete?.invoke()
    }

    override fun isChildDocument(
        parentDocumentId: String,
        documentId: String,
    ) = documentId.startsWith("$parentDocumentId/")

    private fun file(id: String): File {
        val current = renamedIds[id] ?: id
        return if (current == "root") directory else directory.resolve(current.removePrefix("root/"))
    }

    private fun notifyDocument(id: String) {
        if (notifying) app.contentResolver.notifyChange(DocumentsContract.buildDocumentUri(AUTHORITY, id), null)
    }

    private fun addFile(
        cursor: MatrixCursor,
        id: String,
        file: File,
    ) {
        val values =
            mapOf<String, Any>(
                DocumentsContract.Document.COLUMN_DOCUMENT_ID to id,
                DocumentsContract.Document.COLUMN_DISPLAY_NAME to file.name,
                DocumentsContract.Document.COLUMN_MIME_TYPE to
                    if (file.isDirectory) DocumentsContract.Document.MIME_TYPE_DIR else "text/plain",
                DocumentsContract.Document.COLUMN_SIZE to file.length(),
                DocumentsContract.Document.COLUMN_LAST_MODIFIED to if (unknownModifiedTime) 0 else file.lastModified(),
            )
        cursor.addRow(cursor.columnNames.map(values::get).toTypedArray())
    }

    private companion object {
        const val AUTHORITY = "com.skeinlink.sync.fixture"
        val columns =
            arrayOf(
                DocumentsContract.Document.COLUMN_DOCUMENT_ID,
                DocumentsContract.Document.COLUMN_DISPLAY_NAME,
                DocumentsContract.Document.COLUMN_MIME_TYPE,
                DocumentsContract.Document.COLUMN_SIZE,
                DocumentsContract.Document.COLUMN_LAST_MODIFIED,
            )
    }
}
