package com.skeinlink.features.files
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.protocol.Message

internal fun reportFailure(
    history: FileTransferHistoryStore,
    notifier: FileTransferNotifier,
    transferId: String,
    failureName: String,
) {
    history.fail(transferId, failureName)
    history.items.value
        .firstOrNull { it.id == transferId }
        ?.let(notifier::failed)
}

internal fun browserUploadOffer(request: Message.StorageUploadRequest): Message.FileOffer =
    Message.FileOffer(
        transferId = request.transferId,
        fileName = request.fileName,
        mimeType = request.mimeType,
        sizeBytes = request.sizeBytes,
        downloadToken = request.downloadToken,
        serverPort = request.serverPort,
    )

internal fun browserUploadRow(
    request: Message.StorageUploadRequest,
    device: DeviceInfo,
): FileTransferItem =
    queuedItem(
        id = request.transferId,
        fileName = request.fileName,
        mimeType = resolveMimeType(request.fileName, request.mimeType),
        sizeBytes = request.sizeBytes,
        direction = FileTransferDirection.RECEIVED,
        peerName = device.name,
    )

internal fun rejectedUpload(
    request: Message.StorageUploadRequest,
    invalid: String?,
): Message.StorageUploadResult =
    Message.StorageUploadResult(
        requestId = request.requestId,
        transferId = request.transferId,
        success = false,
        error = invalid ?: "invalid_request",
    )

internal fun isMalformedBrowserRequest(
    requestId: String,
    transferId: String,
): Boolean =
    requestId.isBlank() ||
        requestId.length > MAX_TOKEN_LENGTH ||
        transferId.isBlank() ||
        transferId.length > MAX_TOKEN_LENGTH

internal fun rejectedDownload(request: Message.StorageDownloadRequest): Message.StorageDownloadResult =
    Message.StorageDownloadResult(
        requestId = request.requestId.take(MAX_TOKEN_LENGTH),
        transferId = request.transferId.take(MAX_TOKEN_LENGTH),
        success = false,
        error = "invalid_request",
    )

internal fun recordBrowserTransfer(requestId: String): Boolean = !requestId.startsWith("explorer-")

internal fun Message.StorageDownloadRequest.recordsHistory(): Boolean = !previewOnly && recordBrowserTransfer(requestId)
