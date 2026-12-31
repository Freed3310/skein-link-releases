package com.skeinlink.features.files

import android.content.Context
import android.util.Log
import java.io.File
import java.nio.file.Files

private const val CLEANUP_TAG = "TransferCleanup"
internal const val STALE_REPLACE_TEMP_MILLIS = 60L * 60 * 1_000
internal const val CACHE_FILE_RETENTION_MILLIS = 60L * 60 * 1_000
private val REPLACE_TEMP_REGEX = Regex("skein-[a-f0-9]{32}[.]tmp")

internal data class AndroidCleanupSummary(
    val deletedStagingFiles: Int = 0,
    val deletedCacheFiles: Int = 0,
    val prunedLedgerRecords: Int = 0,
    val retainedLockedOrUnsafe: Int = 0,
)

internal fun cleanupAndroidTransfers(
    context: Context,
    ledger: IncomingTransferLedger,
    activeIds: Set<String>,
    nowMillis: Long = System.currentTimeMillis(),
    startupPass: Boolean = false,
): AndroidCleanupSummary {
    var deletedStaging = 0
    var retained = 0

    val expired = pruneExpiredLedgerRecords(ledger = ledger, activeIds = activeIds, nowMillis = nowMillis)
    expired.forEach { record ->
        val outcome = cleanupOwnedFilesForRecord(record, removeReplaceTemp = true)
        deletedStaging += outcome.first
        retained += outcome.second
    }

    ledger.allRecords().forEach { record ->
        if (record.transferId in activeIds) return@forEach
        when (record.state) {
            IncomingTransferState.FAILED,
            IncomingTransferState.CANCELLED,
            -> {
                val outcome = cleanupOwnedFilesForRecord(record, removeReplaceTemp = true)
                deletedStaging += outcome.first
                retained += outcome.second
            }
            IncomingTransferState.COMPLETED -> {
                if (nowMillis - record.updatedAt >= STALE_REPLACE_TEMP_MILLIS) {
                    val outcome = cleanupOwnedReplaceTemp(record)
                    deletedStaging += outcome.first
                    retained += outcome.second
                }
            }
            IncomingTransferState.PARTIAL,
            IncomingTransferState.PUBLISHING,
            -> Unit
        }
    }

    val cacheResult = cleanupTransferCacheDir(context.cacheDir, activeIds.isEmpty() && startupPass, nowMillis)
    return AndroidCleanupSummary(
        deletedStagingFiles = deletedStaging,
        deletedCacheFiles = cacheResult.first,
        prunedLedgerRecords = expired.size,
        retainedLockedOrUnsafe = retained + cacheResult.second,
    )
}

internal fun cleanupRemovedTransferRecords(
    records: List<IncomingTransferRecord>,
    activeIds: Set<String>,
): Int {
    var deleted = 0
    records.forEach { record ->
        if (record.transferId in activeIds) return@forEach
        deleted += cleanupOwnedFilesForRecord(record, removeReplaceTemp = true).first
    }
    return deleted
}

internal fun safeDeleteOwnedStaging(path: String?): Boolean {
    if (path.isNullOrBlank()) return false
    val file = File(path)
    val name = file.name
    val ownedName =
        name.endsWith(".skeinpart") ||
            REPLACE_TEMP_REGEX.matches(name) ||
            (name.startsWith(".") && name.endsWith(".part"))
    return ownedName && safeDeleteRegularFile(file)
}

private fun cleanupOwnedFilesForRecord(
    record: IncomingTransferRecord,
    removeReplaceTemp: Boolean,
): Pair<Int, Int> {
    if (record.destination.kind != TransferDestinationKind.FILESYSTEM) return 0 to 0
    var deleted = 0
    var retained = 0
    val staging = File(record.destination.stagingLocator)
    if (staging.exists()) {
        if (safeDeleteOwnedStaging(staging.absolutePath)) {
            deleted++
        } else {
            retained++
            Log.w(CLEANUP_TAG, "Retained staging file ${staging.name} for ${record.transferId}")
        }
    }
    if (removeReplaceTemp) {
        val tempOutcome = cleanupOwnedReplaceTemp(record)
        deleted += tempOutcome.first
        retained += tempOutcome.second
    }
    return deleted to retained
}

private fun cleanupOwnedReplaceTemp(record: IncomingTransferRecord): Pair<Int, Int> {
    val target =
        record.destination.targetLocator
            ?.takeIf { record.destination.kind == TransferDestinationKind.FILESYSTEM }
            ?.let(::File)
            ?.takeIf { REPLACE_TEMP_REGEX.matches(it.name) && it.exists() }
    return when {
        target == null -> 0 to 0
        safeDeleteRegularFile(target) -> 1 to 0
        else -> {
            Log.w(CLEANUP_TAG, "Retained stale replace temp ${target.name} for ${record.transferId}")
            0 to 1
        }
    }
}

private fun cleanupTransferCacheDir(
    cacheDir: File,
    allowImmediate: Boolean,
    nowMillis: Long,
): Pair<Int, Int> {
    if (!cacheDir.isDirectory || Files.isSymbolicLink(cacheDir.toPath())) return 0 to 0
    val folderCounts = cleanupBrowserFoldersCache(File(cacheDir, "browser-folders"), allowImmediate, nowMillis)
    val rootCounts = cleanupOwnedCacheFiles(cacheDir, allowImmediate, nowMillis)
    return (folderCounts.first + rootCounts.first) to (folderCounts.second + rootCounts.second)
}

private fun cleanupBrowserFoldersCache(
    browserFolders: File,
    allowImmediate: Boolean,
    nowMillis: Long,
): Pair<Int, Int> {
    if (!browserFolders.isDirectory || Files.isSymbolicLink(browserFolders.toPath())) return 0 to 0
    var deleted = 0
    var retained = 0
    browserFolders.listFiles().orEmpty().forEach { child ->
        val stale =
            child.name.endsWith(".zip") &&
                (allowImmediate || nowMillis - child.lastModified() >= CACHE_FILE_RETENTION_MILLIS)
        if (stale) {
            if (safeDeleteRegularFile(child)) deleted++ else retained++
        }
    }
    browserFolders.delete()
    return deleted to retained
}

private fun cleanupOwnedCacheFiles(
    cacheDir: File,
    allowImmediate: Boolean,
    nowMillis: Long,
): Pair<Int, Int> {
    var deleted = 0
    var retained = 0
    cacheDir.listFiles().orEmpty().forEach { child ->
        val owned =
            (child.name.startsWith("skeinlink-preview-") && child.name.endsWith(".jpg")) ||
                (child.name.startsWith("skeinlink-upload-") && child.name.endsWith(".tmp"))
        if (owned && (allowImmediate || nowMillis - child.lastModified() >= CACHE_FILE_RETENTION_MILLIS)) {
            if (safeDeleteRegularFile(child)) deleted++ else retained++
        }
    }
    return deleted to retained
}

private fun safeDeleteRegularFile(file: File): Boolean =
    runCatching {
        val path = file.toPath()
        if (Files.isSymbolicLink(path) || !Files.isRegularFile(path)) return false
        Files.deleteIfExists(path)
    }.getOrDefault(false)

internal fun pruneExpiredLedgerRecords(
    ledger: IncomingTransferLedger,
    activeIds: Set<String> = emptySet(),
    nowMillis: Long = System.currentTimeMillis(),
): List<IncomingTransferRecord> {
    val all = ledger.allRecords()
    val keepIds =
        buildSet {
            val activeOrPublishing =
                all.filter { it.transferId in activeIds || it.state == IncomingTransferState.PUBLISHING }
            activeOrPublishing.forEach { add(it.transferId) }
            all
                .filter { record ->
                    val retention =
                        if (record.requestId != null && !recordBrowserTransfer(record.requestId)) {
                            EXPLORER_LEDGER_RETENTION_MILLIS
                        } else {
                            DEFAULT_LEDGER_RETENTION_MILLIS
                        }
                    record.transferId !in activeIds &&
                        record.state != IncomingTransferState.PUBLISHING &&
                        nowMillis - record.updatedAt <= retention
                }.sortedByDescending(IncomingTransferRecord::updatedAt)
                .take((MAX_LEDGER_ENTRIES - activeOrPublishing.size).coerceAtLeast(0))
                .forEach { add(it.transferId) }
        }
    return ledger.removeMatching { it.transferId !in keepIds }
}
