package com.skeinlink.features.files

import android.content.Context
import android.net.Uri
import android.provider.DocumentsContract
import com.skeinlink.core.protocol.Message
import java.io.FileNotFoundException
import java.io.InputStream

private const val SYNC_TRASH_NAME = ".Skein Link Trash"
private const val MAX_SYNC_PATH_LENGTH = 1_024
private const val MAX_SYNC_DEPTH = 32
private const val MAX_INDEX_DIRECTORIES = 64
private const val MAX_INDEX_CHILDREN = 10_000

internal data class SyncDocument(
    val relativePath: String,
    val uri: Uri,
    val sizeBytes: Long,
    val modifiedAt: Long,
    val sha256: String,
)

@Suppress("TooManyFunctions")
internal class SyncFolderDocuments(
    private val context: Context,
    private val treeUri: Uri,
) {
    private val resolver = context.contentResolver
    private val root =
        DocumentsContract.buildDocumentUriUsingTree(
            treeUri,
            DocumentsContract.getTreeDocumentId(treeUri),
        )
    private val publication = SyncFolderPublication(context, treeUri) { parent, name -> findChild(parent, name)?.uri }
    private var applyIndex: ApplyIndex? = null

    fun applyBatch(
        checkCurrent: () -> Unit = {},
        block: () -> Unit,
    ) {
        check(applyIndex == null) { "A synchronized batch is already active" }
        publication.recover()
        val index = ApplyIndex()
        applyIndex = index
        try {
            block()
            val verification = ApplyIndex(trackPaths = true)
            index.matched.forEach { entry ->
                checkCurrent()
                val current = verification.find(entry.relativePath.split('/'))
                check(current != null && !current.directory && hash(current) == entry.sha256) {
                    "Synchronized file changed during batch verification"
                }
            }
            verification.verifyNamespace(checkCurrent)
        } finally {
            applyIndex = null
        }
    }

    fun scan(
        baseline: Map<String, Message.SyncFolderEntry> = emptyMap(),
        maxFiles: Int = 10_000,
    ): List<SyncDocument> {
        publication.recover()
        val result = mutableListOf<SyncDocument>()
        scanDirectory(root, "", 0, result, baseline, maxFiles)
        return result
    }

    fun open(document: SyncDocument): InputStream =
        requireNotNull(resolver.openInputStream(document.uri)) { "Selected sync file is unavailable" }

    fun apply(
        entry: Message.SyncFolderEntry,
        payload: InputStream?,
        originName: String,
    ): Boolean {
        if (applyIndex == null) publication.recover()
        requireValidSyncPath(entry.relativePath)
        if (payload != null && entry.sizeBytes >= 0 && matchesIndexedFile(entry)) return true
        return applyFresh(entry, payload, originName)
    }

    private fun matchesIndexedFile(entry: Message.SyncFolderEntry): Boolean {
        val index = applyIndex
        val existing =
            if (index != null && !entry.deleted && entry.sha256 != null) {
                index.find(entry.relativePath.split('/'), loadMissing = false)
            } else {
                null
            }
        val digest =
            try {
                existing?.takeUnless { it.directory }?.let(::hash)
            } catch (_: FileNotFoundException) {
                null
            }
        val matches = digest != null && digest == entry.sha256
        if (matches) checkNotNull(index).matched += entry
        return matches
    }

    private fun hash(child: Child): String? = resolver.openInputStream(child.uri)?.use(::sha256Hex)

    private fun applyFresh(
        entry: Message.SyncFolderEntry,
        payload: InputStream?,
        originName: String,
    ): Boolean {
        val components = entry.relativePath.split('/')
        val parent = ensureDirectory(components.dropLast(1))
        val name = components.last()
        val existing = findChild(parent, name)
        val existingSha =
            existing?.takeUnless { it.directory }?.let { child ->
                resolver.openInputStream(child.uri)?.use(::sha256Hex)
            }
        val sameFile = !entry.deleted && existingSha != null && existingSha == entry.sha256
        if (sameFile && payload != null && entry.sizeBytes >= 0) {
            applyIndex?.matched?.add(entry)
            return true
        }
        return try {
            if (entry.deleted) {
                applyDeletion(entry, existing, existingSha)
            } else {
                applyFile(entry, payload, originName, parent, name, existing, existingSha)
            }
        } finally {
            applyIndex?.clear()
        }
    }

    private fun applyDeletion(
        entry: Message.SyncFolderEntry,
        existing: Child?,
        existingSha: String?,
    ): Boolean {
        if (existing != null && existingSha == entry.baseSha256) {
            moveToTrash(existing, entry.relativePath)
            return true
        }
        return existing == null
    }

    private fun applyFile(
        entry: Message.SyncFolderEntry,
        payload: InputStream?,
        originName: String,
        parent: Uri,
        name: String,
        existing: Child?,
        existingSha: String?,
    ): Boolean {
        require(payload != null && entry.sha256 != null && entry.sizeBytes >= 0) { "Missing sync payload" }
        val expectedHash = requireNotNull(entry.sha256)
        if (existing?.directory == true) error("A directory blocks synchronized file ${entry.relativePath}")
        val conflict = existing != null && existingSha != entry.baseSha256
        if (conflict) {
            val current = checkNotNull(existing)
            checkNotNull(existingSha) { "Could not hash conflicting synchronized file" }
            val incomingWins = expectedHash > existingSha
            val losingHash = if (incomingWins) existingSha else expectedHash
            val destination = conflictDestination(parent, name, losingHash, originName, entry.versionId)
            val saved = if (incomingWins) entry.copy(sha256 = existingSha, sizeBytes = current.sizeBytes) else entry
            val source = if (incomingWins) resolver.openInputStream(current.uri) else payload
            requireNotNull(source).use { input ->
                publishFile(saved, input, parent, destination, null, null, reuseExisting = true)
            }
            if (!incomingWins) return false
        }
        publishFile(entry, payload, parent, name, existing, existingSha)
        return true
    }

    private fun publishFile(
        entry: Message.SyncFolderEntry,
        payload: InputStream,
        parent: Uri,
        name: String,
        existing: Child?,
        existingSha: String?,
        reuseExisting: Boolean = false,
    ) {
        val expectedHash = requireNotNull(entry.sha256)
        if (reuseExisting) {
            val saved = findChild(parent, name)
            if (saved != null) {
                check(!saved.directory && hash(saved) == expectedHash) { "Conflict destination changed" }
                return
            }
        }
        val temporaryName = ".skein-${entry.versionId}.part"
        val temporary =
            requireNotNull(
                DocumentsContract.createDocument(
                    resolver,
                    parent,
                    "application/octet-stream",
                    temporaryName,
                ),
            ) { "Could not create synchronized file" }
        try {
            resolver.openOutputStream(temporary, "wt").use { output ->
                requireNotNull(output) { "Could not open synchronized file" }
                payload.copyTo(output)
            }
            val digest = resolver.openInputStream(temporary)?.use(::sha256Hex)
            check(digest == entry.sha256) { "Synchronized file failed SHA-256 verification" }
            publication.publish(temporary, temporaryName, parent, name, existing?.uri, existingSha, expectedHash)
        } catch (
            @Suppress("TooGenericExceptionCaught") error: Exception,
        ) {
            runCatching { findChild(parent, temporaryName)?.let { DocumentsContract.deleteDocument(resolver, it.uri) } }
            throw error
        }
    }

    private fun conflictDestination(
        parent: Uri,
        name: String,
        contentHash: String,
        originName: String,
        versionId: String,
    ): String {
        val occupied = children(parent).associateBy(Child::name)

        fun reusable(candidate: String): Boolean =
            occupied[candidate]?.let { !it.directory && hash(it) == contentHash } ?: true
        val stable = contentConflictName(name, contentHash)
        val fallback = contentConflictName(name, contentHash, hashLength = 64)
        val extension = fallback.substringAfterLast('.', "").takeIf { '.' in fallback }
        val stem = if (extension == null) fallback else fallback.dropLast(extension.length + 1)
        return when {
            reusable(stable) -> stable
            reusable(fallback) -> fallback
            else ->
                (2..999)
                    .asSequence()
                    .map { if (extension == null) "$stem ($it)" else "$stem ($it).$extension" }
                    .firstOrNull(::reusable) ?: uniqueName(parent, conflictName(name, originName, versionId))
        }
    }

    private fun scanDirectory(
        directory: Uri,
        prefix: String,
        depth: Int,
        result: MutableList<SyncDocument>,
        baseline: Map<String, Message.SyncFolderEntry>,
        maxFiles: Int,
    ) {
        check(depth <= MAX_SYNC_DEPTH) { "Synchronized folder is too deeply nested" }
        children(directory).forEach { child ->
            if (prefix.isEmpty() && child.name == SYNC_TRASH_NAME) return@forEach
            val path = if (prefix.isEmpty()) child.name else "$prefix/${child.name}"
            requireValidSyncPath(path)
            if (child.directory) {
                scanDirectory(child.uri, path, depth + 1, result, baseline, maxFiles)
            } else {
                check(result.size < maxFiles) { "Synchronized folder contains too many files" }
                val previous = baseline[path]
                val digest =
                    previous
                        ?.takeIf {
                            !it.deleted &&
                                child.modifiedAt > 0 &&
                                it.sizeBytes == child.sizeBytes &&
                                it.modifiedAt == child.modifiedAt
                        }?.sha256
                        ?: requireNotNull(resolver.openInputStream(child.uri)).use(::sha256Hex)
                result += SyncDocument(path, child.uri, child.sizeBytes, child.modifiedAt, digest)
            }
        }
    }

    private fun ensureDirectory(components: List<String>): Uri {
        var current = root
        components.forEach { name ->
            val existing = findChild(current, name)
            current =
                when {
                    existing == null ->
                        requireNotNull(
                            DocumentsContract.createDocument(
                                resolver,
                                current,
                                DocumentsContract.Document.MIME_TYPE_DIR,
                                name,
                            ),
                        )
                    existing.directory -> existing.uri
                    else -> error("A file blocks synchronized directory $name")
                }
        }
        return current
    }

    private fun moveToTrash(
        child: Child,
        relativePath: String,
    ) {
        val stamp = System.currentTimeMillis().toString()
        val destination = ensureDirectory(listOf(SYNC_TRASH_NAME, stamp) + relativePath.split('/').dropLast(1))
        copyDocument(child.uri, destination, uniqueName(destination, child.name))
        DocumentsContract.deleteDocument(resolver, child.uri)
    }

    private fun copyDocument(
        source: Uri,
        parent: Uri,
        name: String,
    ) {
        val destination =
            requireNotNull(
                DocumentsContract.createDocument(resolver, parent, "application/octet-stream", name),
            )
        try {
            requireNotNull(resolver.openInputStream(source)).use { input ->
                requireNotNull(resolver.openOutputStream(destination, "wt")).use { output -> input.copyTo(output) }
            }
        } catch (
            @Suppress("TooGenericExceptionCaught") error: Exception,
        ) {
            runCatching { DocumentsContract.deleteDocument(resolver, destination) }
            throw error
        }
    }

    private fun uniqueName(
        parent: Uri,
        requested: String,
    ): String {
        val names = children(parent).mapTo(mutableSetOf(), Child::name)
        if (requested !in names) return requested
        val extension = requested.substringAfterLast('.', "").takeIf { '.' in requested }
        val stem = if (extension == null) requested else requested.dropLast(extension.length + 1)
        return (2..999)
            .asSequence()
            .map { index -> if (extension == null) "$stem ($index)" else "$stem ($index).$extension" }
            .firstOrNull { it !in names }
            ?: "$stem-${System.currentTimeMillis()}${extension?.let { ".$it" }.orEmpty()}"
    }

    private fun findChild(
        parent: Uri,
        name: String,
    ): Child? {
        val children = children(parent)
        applyIndex?.remember(parent, children)
        return children.firstOrNull { it.name == name }
    }

    private fun children(parent: Uri): List<Child> {
        val uri = DocumentsContract.buildChildDocumentsUriUsingTree(treeUri, DocumentsContract.getDocumentId(parent))
        return resolver
            .query(
                uri,
                arrayOf(
                    DocumentsContract.Document.COLUMN_DOCUMENT_ID,
                    DocumentsContract.Document.COLUMN_DISPLAY_NAME,
                    DocumentsContract.Document.COLUMN_MIME_TYPE,
                    DocumentsContract.Document.COLUMN_SIZE,
                    DocumentsContract.Document.COLUMN_LAST_MODIFIED,
                ),
                null,
                null,
                null,
            ).let { requireNotNull(it) { "Could not list synchronized directory" } }
            .use { cursor ->
                val id = cursor.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_DOCUMENT_ID)
                val name = cursor.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_DISPLAY_NAME)
                val mime = cursor.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_MIME_TYPE)
                val size = cursor.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_SIZE)
                val modified = cursor.getColumnIndexOrThrow(DocumentsContract.Document.COLUMN_LAST_MODIFIED)
                buildList {
                    while (cursor.moveToNext()) {
                        val displayName = cursor.getString(name) ?: continue
                        add(
                            Child(
                                uri = DocumentsContract.buildDocumentUriUsingTree(treeUri, cursor.getString(id)),
                                name = displayName,
                                directory = cursor.getString(mime) == DocumentsContract.Document.MIME_TYPE_DIR,
                                sizeBytes = if (cursor.isNull(size)) 0 else cursor.getLong(size),
                                modifiedAt = if (cursor.isNull(modified)) 0 else cursor.getLong(modified),
                            ),
                        )
                    }
                }
            }
    }

    private data class Child(
        val uri: Uri,
        val name: String,
        val directory: Boolean,
        val sizeBytes: Long,
        val modifiedAt: Long,
    )

    private inner class ApplyIndex(
        private val trackPaths: Boolean = false,
    ) {
        private val directories = mutableMapOf<Uri, Map<String, Child>>()
        private val expectedChildren = linkedMapOf<Uri, MutableMap<String, Child>>()
        private var childCount = 0
        val matched = mutableListOf<Message.SyncFolderEntry>()

        fun find(
            components: List<String>,
            loadMissing: Boolean = true,
        ): Child? {
            var parent = root
            components.dropLast(1).forEach { name ->
                val child = findChild(parent, name, loadMissing) ?: return null
                check(child.directory) { "A file blocks synchronized directory $name" }
                parent = child.uri
            }
            return findChild(parent, components.last(), loadMissing)
        }

        fun verifyNamespace(checkCurrent: () -> Unit) {
            expectedChildren.entries.toList().asReversed().forEach { (parent, expected) ->
                checkCurrent()
                val current = index(children(parent))
                check(
                    expected.all { (name, child) ->
                        current[name]?.let { it.uri == child.uri && it.directory == child.directory } == true
                    },
                ) { "Synchronized path changed during batch verification" }
            }
        }

        private fun findChild(
            parent: Uri,
            name: String,
            loadMissing: Boolean,
        ): Child? {
            val indexed = directories[parent] ?: if (loadMissing) remember(parent, children(parent)) else emptyMap()
            return indexed[name]?.also { child ->
                if (trackPaths) expectedChildren.getOrPut(parent, ::mutableMapOf)[name] = child
            }
        }

        fun clear() {
            directories.clear()
            childCount = 0
        }

        fun remember(
            parent: Uri,
            children: List<Child>,
        ): Map<String, Child> {
            val indexed = index(children)
            childCount -= directories.remove(parent)?.size ?: 0
            if (indexed.size <= MAX_INDEX_CHILDREN) {
                if (directories.size >= MAX_INDEX_DIRECTORIES || childCount + indexed.size > MAX_INDEX_CHILDREN) clear()
                directories[parent] = indexed
                childCount += indexed.size
            }
            return indexed
        }

        private fun index(children: List<Child>): Map<String, Child> =
            buildMap { children.forEach { putIfAbsent(it.name, it) } }
    }
}

internal fun requireValidSyncPath(path: String) {
    check(path.isNotBlank() && path.length <= MAX_SYNC_PATH_LENGTH && !path.startsWith('/')) { "Invalid sync path" }
    val parts = path.split('/')
    check(
        parts.firstOrNull() != SYNC_TRASH_NAME &&
            parts.size <= MAX_SYNC_DEPTH &&
            parts.none { it.isBlank() || it == "." || it == ".." || '\u0000' in it },
    ) {
        "Invalid sync path"
    }
}

internal fun conflictName(
    name: String,
    device: String,
    versionId: String,
): String {
    val suffix = " (конфликт ${device.replace(Regex("[^A-Za-z0-9А-Яа-я _-]"), "").take(24)} ${versionId.take(8)})"
    val extension = name.substringAfterLast('.', "").takeIf { '.' in name }
    return if (extension == null) "$name$suffix" else "${name.dropLast(extension.length + 1)}$suffix.$extension"
}

internal fun contentConflictName(
    name: String,
    hash: String,
    hashLength: Int = 16,
): String {
    val suffix = " (конфликт ${hash.take(hashLength)})"
    val dot = name.lastIndexOf('.')
    return if (dot <= 0 || dot == name.lastIndex) name + suffix else name.take(dot) + suffix + name.substring(dot)
}
