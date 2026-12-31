package com.skeinlink.features.files

import android.os.SystemClock
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.protocol.Message
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.security.MessageDigest

internal suspend fun downloadToStaging(
    ledger: IncomingTransferLedger,
    offer: Message.FileOffer,
    device: DeviceInfo,
    destination: TransferDestination,
    control: FileTransferControl?,
    onProgress: (Float) -> Unit,
): String {
    val record = requireNotNull(ledger.record(offer.transferId)) { "Missing transfer ledger entry" }
    if (record.confirmedOffset == 0L) {
        destination.openOutputAt(0L).use { }
    }
    val actualSize = destination.currentSize()
    check(actualSize >= record.confirmedOffset) { "Partial file is shorter than its checkpoint" }
    if (actualSize > record.confirmedOffset) destination.truncateTo(record.confirmedOffset)
    val offset = destination.currentSize()
    check(offset == record.confirmedOffset && offset in 0..offer.sizeBytes) { "Partial file has an invalid size" }
    val prefixDigest = destination.openInput().use(::sha256Hex)
    check(prefixDigest == record.prefixSha256) { "Partial file failed checkpoint verification" }
    return destination.openOutputAt(offset).use { output ->
        FileTransferClient(device).download(
            token = offer.downloadToken,
            serverPort = offer.serverPort,
            expectedSize = offer.sizeBytes,
            output = output,
            resumeOffset = offset,
            resumePrefixSha256 = prefixDigest,
            openExisting = destination.openInput,
            control = control,
            onExpectedDigest = { ledger.setExpectedDigest(offer.transferId, it) },
            onCheckpoint = { confirmedOffset, confirmedDigest ->
                destination.sync()
                ledger.checkpoint(offer.transferId, confirmedOffset, confirmedDigest)
            },
            onProgress = onProgress,
        )
    }
}

internal inline fun readTransferChunk(
    input: InputStream,
    buffer: ByteArray,
    hasPendingBytes: Boolean,
    digest: MessageDigest?,
    interrupted: (MessageDigest) -> Unit,
): Int =
    try {
        input.read(buffer)
    } catch (error: IOException) {
        if (digest != null && hasPendingBytes && isRetryableTransferFailure(error)) interrupted(digest)
        throw error
    }

internal fun shouldWriteCheckpoint(
    digest: MessageDigest?,
    copied: Long,
    total: Long,
    lastCheckpoint: Long,
): Boolean = digest != null && (copied == total || copied - lastCheckpoint >= CHECKPOINT_INTERVAL_BYTES)

internal fun flushInterruptedCheckpoint(
    output: OutputStream,
    digest: MessageDigest?,
    copied: Long,
    lastCheckpoint: Long,
    onCheckpoint: (Long, String) -> Unit,
) {
    if (digest == null || copied <= lastCheckpoint) return
    runCatching {
        output.flush()
        onCheckpoint(copied, digestHex(digest))
    }
}

internal fun reportTransferProgress(
    copied: Long,
    total: Long,
    lastProgressAt: Long,
    onProgress: (Float) -> Unit,
): Pair<Long, Float>? {
    if (total <= 0L) return null
    val progress = (copied.toDouble() / total).toFloat().coerceAtMost(1f)
    val now = SystemClock.elapsedRealtime()
    return if (progress >= 1f || now - lastProgressAt >= PROGRESS_UPDATE_INTERVAL_MS) {
        onProgress(progress)
        now to progress
    } else {
        null
    }
}
