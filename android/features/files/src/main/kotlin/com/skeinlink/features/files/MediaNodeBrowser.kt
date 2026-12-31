package com.skeinlink.features.files

import com.skeinlink.core.protocol.Message
import java.io.File

internal const val MEDIA_ID_PREFIX = "media:"
private const val ALBUMS_NODE_ID = "media:albums"
private const val ALBUM_ID_PREFIX = "media:album:"

internal class MediaNodeBrowser(
    private val mediaProvider: (AndroidMediaLibrary.Kind, String?, Int, Int) -> MediaPage,
    private val mediaImportProvider: (Long, Int, Int) -> MediaPage,
    private val albumProvider: () -> List<MediaAlbum>,
    private val canonicalRoots: () -> List<StorageRoot>,
    private val register: (String, NodeRecord) -> Unit,
) {
    fun nodes(): List<Message.StorageEntry> =
        listOf(
            Message.StorageEntry(
                entryId = AndroidMediaLibrary.Kind.ALL.nodeId,
                name = "Photos & Videos",
                mimeType = DIRECTORY_MIME_TYPE,
                sizeBytes = 0,
                modifiedAt = 0,
                isDirectory = true,
            ),
        )

    fun list(request: Message.StorageListRequest): Message.StorageListResponse =
        when {
            request.directoryId == ALBUMS_NODE_ID -> listAlbums(request)
            request.directoryId.startsWith(ALBUM_ID_PREFIX) ->
                listItems(
                    request,
                    kind = AndroidMediaLibrary.Kind.ALL,
                    bucketId = request.directoryId.removePrefix(ALBUM_ID_PREFIX),
                    parentId = ALBUMS_NODE_ID,
                    title = "Album",
                )
            else ->
                AndroidMediaLibrary.Kind.fromNodeId(request.directoryId)?.let { kind ->
                    listItems(request, kind, bucketId = null, parentId = "", title = kind.title)
                } ?: errorResponse(request, "entry_not_found")
        }

    private fun albumsNode(): Message.StorageEntry =
        Message.StorageEntry(
            entryId = ALBUMS_NODE_ID,
            name = "Albums",
            mimeType = DIRECTORY_MIME_TYPE,
            sizeBytes = 0,
            modifiedAt = 0,
            isDirectory = true,
        )

    private fun listAlbums(request: Message.StorageListRequest): Message.StorageListResponse {
        val entries =
            albumProvider().map { album ->
                Message.StorageEntry(
                    entryId = ALBUM_ID_PREFIX + album.bucketId,
                    name = safeName(album.name),
                    mimeType = DIRECTORY_MIME_TYPE,
                    sizeBytes = album.itemCount.toLong(),
                    modifiedAt = album.modifiedAt,
                    isDirectory = true,
                )
            }
        return pageResponse(request, request.directoryId, AndroidMediaLibrary.Kind.ALL.nodeId, "Albums", entries)
    }

    private fun listItems(
        request: Message.StorageListRequest,
        kind: AndroidMediaLibrary.Kind,
        bucketId: String?,
        parentId: String,
        title: String,
    ): Message.StorageListResponse {
        val roots = canonicalRoots()
        val includesAlbums = bucketId == null && request.mediaSyncSince == null
        val mediaOffset = (request.offset - if (includesAlbums) 1 else 0).coerceAtLeast(0)
        val mediaLimit = (request.limit - if (includesAlbums && request.offset == 0) 1 else 0).coerceAtLeast(0)
        val page =
            request.mediaSyncSince?.let { mediaImportProvider(it, mediaOffset, mediaLimit) }
                ?: mediaProvider(kind, bucketId, mediaOffset, mediaLimit)
        val media =
            page.items
                .mapNotNull { item -> entryFor(item, roots, request.directoryId) }
        val entries = if (includesAlbums && request.offset == 0) listOf(albumsNode()) + media else media
        val totalCount =
            if (page.hasMore) {
                request.offset + request.limit + 1
            } else {
                request.offset + entries.size
            }
        return Message.StorageListResponse(
            requestId = request.requestId,
            directoryId = request.directoryId,
            parentDirectoryId = parentId,
            directoryName = title,
            offset = request.offset,
            totalCount = totalCount,
            entries = entries,
        )
    }

    private fun entryFor(
        item: MediaItem,
        roots: List<StorageRoot>,
        parentId: String,
    ): Message.StorageEntry? {
        val canonical =
            runCatching { item.file.canonicalFile }
                .getOrNull()
                ?.takeIf { it.isFile && it.canRead() }
        val root =
            canonical?.let { file ->
                roots.firstOrNull { root ->
                    isWithinRoot(root.directory, file) && !isBlockedAndroidDirectory(root.directory, file)
                }
            }
        return if (canonical != null && root != null) {
            val relativePath = canonical.relativeTo(root.directory).invariantSeparatorsPath
            val entryId = opaqueId(root.id, relativePath)
            register(entryId, NodeRecord(root, canonical, parentId, fromMedia = true))
            Message.StorageEntry(
                entryId = entryId,
                name = safeName(item.name),
                mimeType = item.mimeType,
                sizeBytes = item.sizeBytes,
                modifiedAt = item.modifiedAt,
                isDirectory = false,
                takenAt = item.sortKey,
                addedAt = item.addedAt,
            )
        } else {
            null
        }
    }
}

internal fun canonicalRoots(rootsProvider: () -> List<StorageRoot>): List<StorageRoot> =
    rootsProvider()
        .mapNotNull { root ->
            val canonical: File? = runCatching { root.directory.canonicalFile }.getOrNull()
            canonical?.takeIf { it.isDirectory && it.canRead() }?.let { root.copy(directory = it) }
        }.distinctBy { it.directory.path }
