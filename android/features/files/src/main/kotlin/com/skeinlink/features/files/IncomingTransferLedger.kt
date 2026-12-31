package com.skeinlink.features.files

import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.File
import java.io.FileOutputStream
import java.nio.file.AtomicMoveNotSupportedException
import java.nio.file.Files
import java.nio.file.StandardCopyOption

private const val LEDGER_MAGIC = 0x534B4C46
private const val LEDGER_VERSION = 1
internal const val MAX_LEDGER_ENTRIES = 256
internal const val EXPLORER_LEDGER_RETENTION_MILLIS = 7L * 24 * 60 * 60 * 1_000
internal const val DEFAULT_LEDGER_RETENTION_MILLIS = 30L * 24 * 60 * 60 * 1_000

internal enum class IncomingTransferKind {
    FILE_OFFER,
    STORAGE_UPLOAD,
    SYNC_PACKAGE,
}

internal enum class IncomingTransferState {
    PARTIAL,
    PUBLISHING,
    COMPLETED,
    FAILED,
    CANCELLED,
}

internal enum class TransferDestinationKind {
    MEDIA_STORE,
    DOCUMENT,
    FILESYSTEM,
}

internal data class TransferDestinationDescriptor(
    val kind: TransferDestinationKind,
    val stagingLocator: String,
    val folderLocator: String,
    val finalName: String? = null,
    val targetLocator: String? = null,
)

internal data class IncomingTransferRecord(
    val transferId: String,
    val kind: IncomingTransferKind,
    val requestId: String?,
    val destinationDirectoryId: String?,
    val fileName: String,
    val mimeType: String,
    val sizeBytes: Long,
    val peerId: String,
    val destination: TransferDestinationDescriptor,
    val ownerGeneration: String,
    val expectedSha256: String?,
    val confirmedOffset: Long,
    val prefixSha256: String,
    val state: IncomingTransferState,
    val terminalSuccess: Boolean?,
    val terminalError: String?,
    val publishedUri: String?,
    val createdAt: Long,
    val updatedAt: Long,
)

internal class IncomingTransferLedger(
    private val file: File,
    private val nowProvider: () -> Long = System::currentTimeMillis,
) {
    private var records = load(file)

    @Synchronized
    fun allRecords(): List<IncomingTransferRecord> = records.values.toList()

    @Synchronized
    fun record(transferId: String): IncomingTransferRecord? = records[transferId]

    @Synchronized
    fun begin(record: IncomingTransferRecord) {
        check(records[record.transferId] == null) { "Transfer identifier already exists" }
        mutate { it[record.transferId] = record }
    }

    @Synchronized
    fun setExpectedDigest(
        transferId: String,
        digest: String,
    ) {
        check(digest.matches(Regex("[0-9a-f]{64}"))) { "Invalid transfer digest" }
        val current = requireNotNull(records[transferId]) { "Unknown transfer identifier" }
        check(current.state == IncomingTransferState.PARTIAL) { "Transfer is terminal" }
        check(current.expectedSha256 == null || current.expectedSha256 == digest) { "Transfer digest changed" }
        mutate { it[transferId] = current.copy(expectedSha256 = digest, updatedAt = nowProvider()) }
    }

    @Synchronized
    fun checkpoint(
        transferId: String,
        offset: Long,
        prefixSha256: String,
    ) {
        check(prefixSha256.matches(Regex("[0-9a-f]{64}"))) { "Invalid checkpoint digest" }
        val current = requireNotNull(records[transferId]) { "Unknown transfer identifier" }
        check(current.state == IncomingTransferState.PARTIAL) { "Transfer is terminal" }
        check(offset in current.confirmedOffset..current.sizeBytes) { "Invalid checkpoint offset" }
        mutate {
            it[transferId] =
                current.copy(
                    confirmedOffset = offset,
                    prefixSha256 = prefixSha256,
                    updatedAt = nowProvider(),
                )
        }
    }

    @Synchronized
    fun markPublishing(transferId: String) {
        val current = requireNotNull(records[transferId]) { "Unknown transfer identifier" }
        check(current.state == IncomingTransferState.PARTIAL)
        check(current.confirmedOffset == current.sizeBytes)
        check(current.expectedSha256 != null && current.prefixSha256 == current.expectedSha256)
        mutate {
            it[transferId] =
                current.copy(
                    state = IncomingTransferState.PUBLISHING,
                    updatedAt = nowProvider(),
                )
        }
    }

    @Synchronized
    fun complete(
        transferId: String,
        publishedUri: String,
    ) {
        val current = requireNotNull(records[transferId]) { "Unknown transfer identifier" }
        check(current.state == IncomingTransferState.PUBLISHING)
        mutate {
            it[transferId] =
                current.copy(
                    state = IncomingTransferState.COMPLETED,
                    terminalSuccess = true,
                    terminalError = null,
                    publishedUri = publishedUri,
                    updatedAt = nowProvider(),
                )
        }
    }

    @Synchronized
    fun terminate(
        transferId: String,
        state: IncomingTransferState,
        error: String,
        allowPublishing: Boolean = false,
    ) {
        check(state == IncomingTransferState.FAILED || state == IncomingTransferState.CANCELLED)
        val current = records[transferId] ?: return
        if (current.state != IncomingTransferState.PARTIAL &&
            !(allowPublishing && current.state == IncomingTransferState.PUBLISHING)
        ) {
            return
        }
        mutate {
            it[transferId] =
                current.copy(
                    state = state,
                    terminalSuccess = false,
                    terminalError = error.take(160),
                    updatedAt = nowProvider(),
                )
        }
    }

    @Synchronized
    fun removeMatching(predicate: (IncomingTransferRecord) -> Boolean): List<IncomingTransferRecord> {
        val removed = records.values.filter(predicate)
        if (removed.isNotEmpty()) {
            val removedIds = removed.mapTo(mutableSetOf(), IncomingTransferRecord::transferId)
            mutate { map -> removedIds.forEach(map::remove) }
        }
        return removed
    }

    private fun mutate(change: (MutableMap<String, IncomingTransferRecord>) -> Unit) {
        val next = records.toMutableMap()
        change(next)
        persist(file, next.values)
        records = next
    }
}

private fun persist(
    file: File,
    records: Collection<IncomingTransferRecord>,
) {
    file.parentFile?.mkdirs()
    val temporary = File(file.parentFile, ".${file.name}.tmp")
    FileOutputStream(temporary).use { stream ->
        DataOutputStream(BufferedOutputStream(stream)).use { output ->
            output.writeInt(LEDGER_MAGIC)
            output.writeInt(LEDGER_VERSION)
            val retained = records.sortedByDescending(IncomingTransferRecord::updatedAt).take(MAX_LEDGER_ENTRIES)
            output.writeInt(retained.size)
            retained.forEach { output.writeRecord(it) }
            output.flush()
            stream.fd.sync()
        }
    }
    try {
        Files.move(
            temporary.toPath(),
            file.toPath(),
            StandardCopyOption.ATOMIC_MOVE,
            StandardCopyOption.REPLACE_EXISTING,
        )
    } catch (_: AtomicMoveNotSupportedException) {
        Files.move(temporary.toPath(), file.toPath(), StandardCopyOption.REPLACE_EXISTING)
    }
}

private fun load(file: File): MutableMap<String, IncomingTransferRecord> =
    runCatching {
        DataInputStream(BufferedInputStream(file.inputStream())).use { input ->
            check(input.readInt() == LEDGER_MAGIC)
            check(input.readInt() == LEDGER_VERSION)
            val count = input.readInt()
            check(count in 0..MAX_LEDGER_ENTRIES)
            buildList(count) { repeat(count) { add(input.readRecord()) } }
                .associateByTo(mutableMapOf(), IncomingTransferRecord::transferId)
        }
    }.getOrDefault(mutableMapOf())

private fun DataOutputStream.writeRecord(record: IncomingTransferRecord) {
    writeUTF(record.transferId)
    writeUTF(record.kind.name)
    writeNullableUTF(record.requestId)
    writeNullableUTF(record.destinationDirectoryId)
    writeUTF(record.fileName)
    writeUTF(record.mimeType)
    writeLong(record.sizeBytes)
    writeUTF(record.peerId)
    writeUTF(record.destination.kind.name)
    writeUTF(record.destination.stagingLocator)
    writeUTF(record.destination.folderLocator)
    writeNullableUTF(record.destination.finalName)
    writeNullableUTF(record.destination.targetLocator)
    writeUTF(record.ownerGeneration)
    writeNullableUTF(record.expectedSha256)
    writeLong(record.confirmedOffset)
    writeUTF(record.prefixSha256)
    writeUTF(record.state.name)
    writeNullableBoolean(record.terminalSuccess)
    writeNullableUTF(record.terminalError)
    writeNullableUTF(record.publishedUri)
    writeLong(record.createdAt)
    writeLong(record.updatedAt)
}

private fun DataInputStream.readRecord(): IncomingTransferRecord =
    IncomingTransferRecord(
        transferId = readUTF(),
        kind = IncomingTransferKind.valueOf(readUTF()),
        requestId = readNullableUTF(),
        destinationDirectoryId = readNullableUTF(),
        fileName = readUTF(),
        mimeType = readUTF(),
        sizeBytes = readLong(),
        peerId = readUTF(),
        destination =
            TransferDestinationDescriptor(
                kind = TransferDestinationKind.valueOf(readUTF()),
                stagingLocator = readUTF(),
                folderLocator = readUTF(),
                finalName = readNullableUTF(),
                targetLocator = readNullableUTF(),
            ),
        ownerGeneration = readUTF(),
        expectedSha256 = readNullableUTF(),
        confirmedOffset = readLong(),
        prefixSha256 = readUTF(),
        state = IncomingTransferState.valueOf(readUTF()),
        terminalSuccess = readNullableBoolean(),
        terminalError = readNullableUTF(),
        publishedUri = readNullableUTF(),
        createdAt = readLong(),
        updatedAt = readLong(),
    )

private fun DataOutputStream.writeNullableUTF(value: String?) {
    writeBoolean(value != null)
    if (value != null) writeUTF(value)
}

private fun DataInputStream.readNullableUTF(): String? = if (readBoolean()) readUTF() else null

private fun DataOutputStream.writeNullableBoolean(value: Boolean?) {
    writeByte(
        when (value) {
            null -> -1
            false -> 0
            true -> 1
        },
    )
}

private fun DataInputStream.readNullableBoolean(): Boolean? =
    when (val value = readByte().toInt()) {
        -1 -> null
        0 -> false
        1 -> true
        else -> error("Invalid nullable boolean: $value")
    }
