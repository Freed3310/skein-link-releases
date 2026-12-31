package com.skeinlink.features.files

import android.content.Context
import android.os.Environment
import com.skeinlink.core.protocol.Message
import java.io.File
import java.net.URLConnection
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.security.MessageDigest
import java.util.Base64
import java.util.LinkedHashMap

private const val MAX_PAGE_SIZE = 500
private const val MAX_REQUEST_ID_LENGTH = 128
private const val MAX_ENTRY_NAME_LENGTH = 240
private const val MAX_REMEMBERED_NODES = 10_000
private const val MAX_DIRECTORY_SNAPSHOTS = 4
internal const val DIRECTORY_MIME_TYPE = "application/x-directory"
private const val BINARY_MIME_TYPE = "application/octet-stream"

data class BrowserFile(
    val file: File,
    val name: String,
    val mimeType: String,
    val sizeBytes: Long,
    val isDirectory: Boolean = false,
)

class AndroidFileBrowser internal constructor(
    private val rootsProvider: () -> List<StorageRoot>,
    private val hasAllFilesAccess: () -> Boolean,
    mediaProvider: (AndroidMediaLibrary.Kind, String?, Int, Int) -> MediaPage = { _, _, _, _ ->
        MediaPage(emptyList(), hasMore = false)
    },
    mediaImportProvider: (Long, Int, Int) -> MediaPage = { _, offset, limit ->
        mediaProvider(AndroidMediaLibrary.Kind.ALL, null, offset, limit)
    },
    albumProvider: () -> List<MediaAlbum> = ::emptyList,
) {
    private var appContext: Context? = null
    private val nodes =
        object : LinkedHashMap<String, NodeRecord>(128, 0.75f, true) {
            override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, NodeRecord>?): Boolean =
                size > MAX_REMEMBERED_NODES
        }
    private val operations =
        AndroidFileOperations(
            hasAllFilesAccess,
            { resolveFile(it) },
            ::mutableNode,
            destinationChild = { id, name, source ->
                val node = synchronized(nodes) { nodes[id] } ?: error("entry_not_found")
                val parent = canonicalWithinRoot(node) ?: error("access_denied")
                val child = File(parent, name)
                check(parent.isDirectory && isSafeDirectChild(node.root.directory, child)) { "access_denied" }
                check(source == null || isWithinRoot(node.root.directory, source)) { "invalid_destination" }
                child
            },
        )
    private val directorySnapshots = DirectorySnapshotCache()
    private val mediaNodes =
        MediaNodeBrowser(
            mediaProvider,
            mediaImportProvider,
            albumProvider,
            { canonicalRoots(rootsProvider) },
            ::remember,
        )
    private val uploadDestinations =
        BrowserUploadDestinationFactory(
            contextProvider = { appContext },
            hasAllFilesAccess = hasAllFilesAccess,
            resolveDirectory = { directoryId ->
                synchronized(nodes) { nodes[directoryId] }?.let(::canonicalWithinRoot)
            },
        )

    constructor(context: Context) : this(AndroidMediaLibrary(context.applicationContext), context)

    private constructor(media: AndroidMediaLibrary, context: Context) : this(
        rootsProvider = { discoverStorageRoots(context.applicationContext) },
        hasAllFilesAccess = Environment::isExternalStorageManager,
        mediaProvider = media::page,
        mediaImportProvider = media::importPage,
        albumProvider = media::albums,
    ) {
        appContext = context.applicationContext
    }

    fun list(request: Message.StorageListRequest): Message.StorageListResponse =
        when (val validationError = validateRequest(request)) {
            null ->
                runCatching {
                    when {
                        request.directoryId.startsWith(MEDIA_ID_PREFIX) -> mediaNodes.list(request)
                        !hasAllFilesAccess() -> errorResponse(request, "permission_required")
                        request.directoryId.isEmpty() -> listRoots(request)
                        else -> listDirectory(request)
                    }
                }.getOrElse { errorResponse(request, "access_denied") }
            else -> errorResponse(request, validationError)
        }

    val resolveFile: (String) -> Result<BrowserFile> = { entryId ->
        resolveEntry(entryId, allowDirectory = false)
    }

    val resolveDownload: (String) -> Result<BrowserFile> = { entryId ->
        resolveEntry(entryId, allowDirectory = true)
    }

    private fun resolveEntry(
        entryId: String,
        allowDirectory: Boolean,
    ): Result<BrowserFile> =
        runCatching {
            val node = synchronized(nodes) { nodes[entryId] } ?: error("entry_not_found")
            check(hasAllFilesAccess() || node.fromMedia) { "permission_required" }
            val canonical = canonicalWithinRoot(node) ?: error("access_denied")
            val isReadableEntry = canonical.canRead() && (canonical.isFile || allowDirectory && canonical.isDirectory)
            check(isReadableEntry) { "not_a_readable_file" }
            BrowserFile(
                file = canonical,
                name = safeName(canonical.name),
                mimeType = if (canonical.isDirectory) DIRECTORY_MIME_TYPE else mimeType(canonical),
                sizeBytes = if (canonical.isDirectory) 0 else canonical.length(),
                isDirectory = canonical.isDirectory,
            )
        }

    companion object {
        fun clearThumbnailCache() = sharedFileThumbnailCache.clear()
    }

    fun thumbnail(request: Message.StorageThumbnailRequest): Message.StorageThumbnailResult =
        operations.thumbnail(request)

    fun mutate(request: Message.StorageMutationRequest): Message.StorageMutationResult = operations.mutate(request)

    internal val createUploadDestination: (String, String, String, String, Long, Boolean) -> TransferDestination =
        uploadDestinations::create

    private fun listRoots(request: Message.StorageListRequest): Message.StorageListResponse {
        val roots = canonicalRoots(rootsProvider)
        val entries =
            roots.map { root ->
                val entryId = "volume-${root.id}"
                remember(entryId, NodeRecord(root, root.directory, parentId = ""))
                Message.StorageEntry(
                    entryId = entryId,
                    name = root.name,
                    mimeType = DIRECTORY_MIME_TYPE,
                    sizeBytes = 0,
                    modifiedAt = root.directory.lastModified(),
                    isDirectory = true,
                )
            }
        return pageResponse(request, "", "", "Storage", entries + mediaNodes.nodes())
    }

    private fun listDirectory(request: Message.StorageListRequest): Message.StorageListResponse {
        val node = synchronized(nodes) { nodes[request.directoryId] }
        val directory = node?.let(::canonicalWithinRoot)
        return when {
            node == null -> errorResponse(request, "entry_not_found")
            directory == null -> errorResponse(request, "access_denied")
            !directory.isDirectory -> errorResponse(request, "not_a_directory")
            else -> {
                val children =
                    directorySnapshots.entries(
                        directoryId = request.directoryId,
                        refresh = request.offset == 0,
                    ) {
                        val listed = directory.listFiles() ?: error("access_denied")
                        sortedDirectoryEntries(
                            listed.asSequence().filter { child -> isSafeDirectChild(node.root.directory, child) },
                        )
                    }
                if (children == null) {
                    errorResponse(request, "access_denied")
                } else {
                    val offset = request.offset.coerceAtMost(children.size)
                    val end = (offset + request.limit).coerceAtMost(children.size)
                    val entries =
                        children
                            .subList(offset, end)
                            .mapNotNull { child -> entryFor(node, child, request.directoryId) }
                    Message.StorageListResponse(
                        requestId = request.requestId,
                        directoryId = request.directoryId,
                        parentDirectoryId = node.parentId,
                        directoryName =
                            if (directory == node.root.directory) {
                                node.root.name
                            } else {
                                safeName(directory.name)
                            },
                        offset = offset,
                        totalCount = children.size,
                        entries = entries,
                    )
                }
            }
        }
    }

    private fun entryFor(
        parent: NodeRecord,
        child: File,
        parentId: String,
    ): Message.StorageEntry? {
        val canonical = runCatching { child.canonicalFile }.getOrNull()
        val isAccessible =
            canonical != null &&
                isWithinRoot(parent.root.directory, canonical) &&
                !isBlockedAndroidDirectory(parent.root.directory, canonical)
        return if (canonical != null && isAccessible) {
            val relativePath = canonical.relativeTo(parent.root.directory).invariantSeparatorsPath
            val entryId = opaqueId(parent.root.id, relativePath)
            remember(entryId, NodeRecord(parent.root, canonical, parentId))
            Message.StorageEntry(
                entryId = entryId,
                name = safeName(canonical.name),
                mimeType = if (canonical.isDirectory) DIRECTORY_MIME_TYPE else mimeType(canonical),
                sizeBytes = if (canonical.isFile) canonical.length() else 0,
                modifiedAt = canonical.lastModified(),
                isDirectory = canonical.isDirectory,
            )
        } else {
            null
        }
    }

    private fun canonicalWithinRoot(node: NodeRecord): File? {
        val canonical = runCatching { node.file.canonicalFile }.getOrNull() ?: return null
        return canonical.takeIf {
            isWithinRoot(node.root.directory, it) && !isBlockedAndroidDirectory(node.root.directory, it)
        }
    }

    private fun remember(
        entryId: String,
        node: NodeRecord,
    ) {
        synchronized(nodes) { nodes[entryId] = node }
    }

    private fun mutableNode(entryId: String): File {
        val node = synchronized(nodes) { nodes[entryId] } ?: error("entry_not_found")
        val canonical = canonicalWithinRoot(node) ?: error("access_denied")
        check(canonical != node.root.directory) { "protected_entry" }
        return canonical
    }
}

internal data class StorageRoot(
    val id: String,
    val name: String,
    val directory: File,
)

internal data class NodeRecord(
    val root: StorageRoot,
    val file: File,
    val parentId: String,
    val fromMedia: Boolean = false,
)

private class DirectorySnapshotCache {
    private val snapshots =
        object : LinkedHashMap<String, List<File>>(8, 0.75f, true) {
            override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, List<File>>?): Boolean =
                size > MAX_DIRECTORY_SNAPSHOTS
        }

    fun entries(
        directoryId: String,
        refresh: Boolean,
        loader: () -> List<File>,
    ): List<File>? =
        synchronized(snapshots) {
            if (!refresh) snapshots[directoryId]?.let { return@synchronized it }
            runCatching(loader).getOrNull()?.also { snapshots[directoryId] = it }
        }
}

private fun isSafeDirectChild(
    root: File,
    child: File,
): Boolean =
    runCatching {
        !Files.isSymbolicLink(child.toPath()) &&
            isWithinRoot(root, child.absoluteFile) &&
            !isBlockedAndroidDirectory(root, child.absoluteFile)
    }.getOrDefault(false)

private fun validateRequest(request: Message.StorageListRequest): String? =
    when {
        request.requestId.isBlank() || request.requestId.length > MAX_REQUEST_ID_LENGTH -> "invalid_request"
        request.directoryId.length > MAX_REQUEST_ID_LENGTH -> "invalid_request"
        request.offset < 0 -> "invalid_request"
        request.limit !in 1..MAX_PAGE_SIZE -> "invalid_request"
        request.mediaSyncSince?.let { it < 0 || request.directoryId != AndroidMediaLibrary.Kind.ALL.nodeId } == true ->
            "invalid_request"
        else -> null
    }

internal fun pageResponse(
    request: Message.StorageListRequest,
    directoryId: String,
    parentDirectoryId: String,
    directoryName: String,
    allEntries: List<Message.StorageEntry>,
): Message.StorageListResponse {
    val offset = request.offset.coerceAtMost(allEntries.size)
    val end = (offset + request.limit).coerceAtMost(allEntries.size)
    return Message.StorageListResponse(
        requestId = request.requestId,
        directoryId = directoryId,
        parentDirectoryId = parentDirectoryId,
        directoryName = directoryName,
        offset = offset,
        totalCount = allEntries.size,
        entries = allEntries.subList(offset, end),
    )
}

internal fun errorResponse(
    request: Message.StorageListRequest,
    error: String,
): Message.StorageListResponse =
    Message.StorageListResponse(
        requestId = request.requestId.take(MAX_REQUEST_ID_LENGTH),
        directoryId = request.directoryId.take(MAX_REQUEST_ID_LENGTH),
        parentDirectoryId = "",
        directoryName = "",
        offset = request.offset.coerceAtLeast(0),
        totalCount = 0,
        entries = emptyList(),
        error = error,
    )

private fun discoverStorageRoots(context: Context): List<StorageRoot> {
    val primary = Environment.getExternalStorageDirectory()
    val candidates =
        buildList {
            add("Internal storage" to primary)
            context.getExternalFilesDirs(null).forEach { appDirectory ->
                val androidDirectory =
                    generateSequence(appDirectory) { it.parentFile }
                        .firstOrNull { it.name == "Android" }
                val root = androidDirectory?.parentFile
                if (root != null && root.path != primary.path) add(root.name.ifBlank { "Storage" } to root)
            }
        }
    return candidates.distinctBy { it.second.path }.mapIndexed { index, (name, directory) ->
        StorageRoot(id = index.toString(), name = name, directory = directory)
    }
}

internal fun isWithinRoot(
    root: File,
    candidate: File,
): Boolean {
    val rootPath = root.toPath().normalize()
    return candidate.toPath().normalize().startsWith(rootPath)
}

internal fun isBlockedAndroidDirectory(
    root: File,
    candidate: File,
): Boolean {
    val relative = runCatching { candidate.relativeTo(root).invariantSeparatorsPath }.getOrNull() ?: return true
    return relative == "Android/data" ||
        relative.startsWith("Android/data/") ||
        relative == "Android/obb" ||
        relative.startsWith("Android/obb/")
}

internal fun opaqueId(
    rootId: String,
    relativePath: String,
): String {
    val digest =
        MessageDigest
            .getInstance("SHA-256")
            .digest("$rootId\u0000$relativePath".toByteArray(StandardCharsets.UTF_8))
    return Base64.getUrlEncoder().withoutPadding().encodeToString(digest)
}

internal fun safeName(value: String): String =
    value
        .filterNot(Char::isISOControl)
        .trim()
        .take(MAX_ENTRY_NAME_LENGTH)
        .ifBlank { "File" }

private fun mimeType(file: File): String = URLConnection.guessContentTypeFromName(file.name) ?: BINARY_MIME_TYPE
