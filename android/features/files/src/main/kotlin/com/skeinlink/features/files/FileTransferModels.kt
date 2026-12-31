package com.skeinlink.features.files

enum class FileTransferDirection {
    SENT,
    RECEIVED,
}

enum class FileTransferState {
    PREPARING,
    WAITING,
    QUEUED,
    IN_PROGRESS,
    PAUSED,
    COMPLETED,
    FAILED,
    CANCELLED,
}

val FileTransferState.isUnfinished: Boolean
    get() = this !in setOf(FileTransferState.COMPLETED, FileTransferState.FAILED, FileTransferState.CANCELLED)

internal fun retainedTransferHistory(items: List<FileTransferItem>): List<FileTransferItem> {
    var terminalCount = 0
    return items.filter { it.state.isUnfinished || it.sourcePath != null || terminalCount++ < 20 }
}

internal fun restoreTransferState(
    state: FileTransferState,
    hasSource: Boolean,
): FileTransferState =
    when {
        state == FileTransferState.PREPARING -> FileTransferState.FAILED
        state == FileTransferState.PAUSED -> state
        state.isUnfinished && hasSource -> FileTransferState.WAITING
        state.isUnfinished -> FileTransferState.PAUSED
        else -> state
    }

data class FileTransferItem(
    val id: String,
    val fileName: String,
    val mimeType: String,
    val sizeBytes: Long,
    val direction: FileTransferDirection,
    val peerName: String,
    val progress: Float,
    val state: FileTransferState,
    val timestamp: Long,
    val error: String? = null,
    val localUri: String? = null,
    val folderUri: String? = null,
    val previewPath: String? = null,
    val sourcePath: String? = null,
    val peerId: String? = null,
)

val FileTransferItem.hasMediaPreview: Boolean
    get() = mimeType.startsWith("image/") || mimeType.startsWith("video/")

internal data class FileMetadata(
    val displayName: String,
    val mimeType: String,
    val sizeBytes: Long,
)
