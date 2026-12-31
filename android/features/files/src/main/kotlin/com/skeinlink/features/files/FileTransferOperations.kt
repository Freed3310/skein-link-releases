package com.skeinlink.features.files
import android.content.Context
import android.net.Uri
import android.util.Log
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.protocol.Message
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay

private const val FILE_OPERATIONS_TAG = "FileTransfer"

internal fun validateOffer(offer: Message.FileOffer): String? =
    when {
        offer.transferId.isBlank() || offer.transferId.length > MAX_TOKEN_LENGTH -> "Invalid transfer identifier"
        offer.downloadToken.isBlank() || offer.downloadToken.length > MAX_TOKEN_LENGTH -> "Invalid download token"
        offer.fileName.isBlank() || offer.fileName != sanitizeFileName(offer.fileName) -> "Invalid file name"
        offer.mimeType.isBlank() || offer.mimeType.length > MAX_FILE_NAME_LENGTH -> "Invalid file type"
        offer.sizeBytes < 0L -> "Invalid file size"
        offer.serverPort !in 1..65_535 -> "Invalid file server port"
        else -> null
    }

internal fun queuedItem(
    id: String,
    fileName: String,
    mimeType: String,
    sizeBytes: Long,
    direction: FileTransferDirection,
    peerName: String,
) = FileTransferItem(
    id = id,
    fileName = fileName,
    mimeType = mimeType,
    sizeBytes = sizeBytes,
    direction = direction,
    peerName = peerName,
    progress = 0f,
    state = FileTransferState.QUEUED,
    timestamp = System.currentTimeMillis(),
)

internal fun queuedUploadItem(
    id: String,
    uri: Uri,
    device: DeviceInfo,
): FileTransferItem =
    FileTransferItem(
        id = id,
        fileName = sanitizeFileName(uri.lastPathSegment?.substringAfterLast('/') ?: "File"),
        mimeType = DEFAULT_MIME_TYPE,
        sizeBytes = 0L,
        direction = FileTransferDirection.SENT,
        peerName = device.name,
        progress = 0f,
        state = FileTransferState.QUEUED,
        timestamp = System.currentTimeMillis(),
        localUri = uri.toString(),
        folderUri = null,
        peerId = device.id,
    )

internal fun prepareUpload(
    context: Context,
    uri: Uri,
    transferId: String,
    retainSource: Boolean,
): PreparedUpload =
    when {
        retainSource -> retainUploadSource(context, uri, transferId, readFileMetadata(context, uri))
        else -> prepareDirectUpload(context, uri, readFileMetadata(context, uri))
    }

internal fun beginUpload(
    history: FileTransferHistoryStore,
    transferStorage: FileTransferStorage,
    transferId: String,
    prepared: PreparedUpload,
    peer: FileTransferItem,
    previewPath: String?,
) {
    val metadata = prepared.metadata
    history.replace(
        FileTransferItem(
            id = transferId,
            fileName = metadata.displayName,
            mimeType = metadata.mimeType,
            sizeBytes = metadata.sizeBytes,
            direction = FileTransferDirection.SENT,
            peerName = peer.peerName,
            progress = 0f,
            state = FileTransferState.WAITING,
            timestamp = System.currentTimeMillis(),
            localUri = prepared.historyUri.toString(),
            folderUri = transferStorage.sourceFolderUri(prepared.historyUri),
            previewPath = previewPath,
            sourcePath = prepared.retainedFile?.absolutePath,
            peerId = peer.peerId,
        ),
    )
}

internal suspend fun downloadOne(
    history: FileTransferHistoryStore?,
    notifier: FileTransferNotifier,
    transferStorage: FileTransferStorage,
    ledger: IncomingTransferLedger,
    offer: Message.FileOffer,
    device: DeviceInfo,
    destinationOverride: TransferDestination? = null,
    control: FileTransferControl? = null,
) {
    val mimeType = resolveMimeType(offer.fileName, offer.mimeType)
    val destination = destinationOverride ?: transferStorage.createDestination(offer.fileName, mimeType)
    var publishing = false
    try {
        val receive: suspend () -> String =
            {
                downloadToStaging(ledger, offer, device, destination, control) { progress ->
                    if (history == null) return@downloadToStaging
                    history.progress(offer.transferId, progress)
                    history.items.value
                        .firstOrNull { it.id == offer.transferId }
                        ?.let(notifier::progress)
                }
            }
        val expectedDigest =
            if (history == null) receive() else retryInterruptedTransfer("Receive ${offer.transferId}", receive)
        destination.sync()
        val actualDigest = destination.openInput().use(::sha256Hex)
        check(actualDigest == expectedDigest) { "Downloaded file failed integrity verification" }
        ledger.markPublishing(offer.transferId)
        publishing = true
        destination.publish()
        ledger.complete(offer.transferId, destination.fileUri.toString())
        if (history == null) return
        val previewPath = transferStorage.createPreview(destination.fileUri, offer.transferId, mimeType)
        history.complete(
            offer.transferId,
            localUri = destination.fileUri.toString(),
            folderUri = destination.folderUri.toString(),
            previewPath = previewPath,
        )
        history.items.value
            .firstOrNull { it.id == offer.transferId }
            ?.let(notifier::completed)
    } catch (e: CancellationException) {
        if (!publishing && (history != null || control?.cancelled == true)) {
            destination.delete()
            ledger.terminate(offer.transferId, IncomingTransferState.CANCELLED, "cancelled")
        }
        throw e
    } catch (
        @Suppress("TooGenericExceptionCaught") e: Exception,
    ) {
        if (!publishing && (history != null || !isRetryableTransferFailure(e))) {
            destination.delete()
            ledger.terminate(offer.transferId, IncomingTransferState.FAILED, e.message ?: "transfer_failed")
        }
        throw e
    }
}

internal fun isRetryableTransferFailure(error: Throwable): Boolean =
    classifyFileTransferFailure(error) in setOf(FileTransferFailure.UNREACHABLE, FileTransferFailure.INTERRUPTED)

internal suspend fun <T> retryInterruptedTransfer(
    description: String,
    action: suspend () -> T,
): T {
    var retryDelayMillis = 500L
    while (true) {
        try {
            return action()
        } catch (e: CancellationException) {
            throw e
        } catch (
            @Suppress("TooGenericExceptionCaught") e: Exception,
        ) {
            if (!isRetryableTransferFailure(e)) throw e
            Log.i(FILE_OPERATIONS_TAG, "$description interrupted; retrying from peer acknowledgement", e)
            delay(retryDelayMillis)
            retryDelayMillis = (retryDelayMillis * 2).coerceAtMost(15_000L)
        }
    }
}

internal fun notifyTransferCompleted(
    history: FileTransferHistoryStore,
    notifier: FileTransferNotifier,
    transferId: String,
) {
    history.items.value
        .firstOrNull { it.id == transferId }
        ?.let(notifier::completed)
}

internal suspend fun uploadWithRetry(
    history: FileTransferHistoryStore,
    notifier: FileTransferNotifier,
    device: DeviceInfo,
    transferId: String,
    prepared: PreparedUpload,
    control: FileTransferControl,
) {
    retryInterruptedTransfer("Send $transferId") {
        control.awaitReady()
        history.markRunning(transferId)
        history.items.value
            .firstOrNull { it.id == transferId }
            ?.let(notifier::progress)
        FileTransferClient(device).upload(
            prepared.metadata,
            transferId,
            openInput = prepared.openInput,
            control = control,
        ) { progress ->
            history.progress(transferId, progress)
            history.items.value
                .firstOrNull { it.id == transferId }
                ?.let(notifier::progress)
        }
    }
}
