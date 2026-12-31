package com.skeinlink.features.files

import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.protocol.Message
import java.util.UUID

internal data class IncomingTransferResolution(
    val destination: TransferDestination? = null,
    val terminalSuccess: Boolean? = null,
    val terminalError: String? = null,
    val publishedUri: String? = null,
    val folderUri: String? = null,
)

internal fun resolveFileOffer(
    ledger: IncomingTransferLedger,
    storage: FileTransferStorage,
    offer: Message.FileOffer,
    device: DeviceInfo,
): IncomingTransferResolution =
    resolveIncomingTransfer(
        ledger = ledger,
        storage = storage,
        offer = offer,
        device = device,
        kind = IncomingTransferKind.FILE_OFFER,
        createDestination = {
            storage.createDestination(offer.fileName, resolveMimeType(offer.fileName, offer.mimeType))
        },
    )

internal fun resolveSyncPackageOffer(
    ledger: IncomingTransferLedger,
    storage: FileTransferStorage,
    offer: Message.FileOffer,
    device: DeviceInfo,
): IncomingTransferResolution =
    resolveIncomingTransfer(
        ledger = ledger,
        storage = storage,
        offer = offer,
        device = device,
        kind = IncomingTransferKind.SYNC_PACKAGE,
        createDestination = { storage.createSyncPackageDestination(offer.transferId) },
    )

internal fun resolveBrowserUpload(
    ledger: IncomingTransferLedger,
    storage: FileTransferStorage,
    offer: Message.FileOffer,
    request: Message.StorageUploadRequest,
    browser: AndroidFileBrowser,
    device: DeviceInfo,
): IncomingTransferResolution =
    resolveIncomingTransfer(
        ledger = ledger,
        storage = storage,
        offer = offer,
        device = device,
        kind = IncomingTransferKind.STORAGE_UPLOAD,
        requestId = request.requestId,
        destinationDirectoryId = request.destinationDirectoryId,
        createDestination = {
            browser.createUploadDestination(
                request.destinationDirectoryId,
                request.fileName,
                request.mimeType,
                request.transferId,
                request.sizeBytes,
                recordBrowserTransfer(request.requestId),
            )
        },
    )

internal fun resolveIncomingTransfer(
    ledger: IncomingTransferLedger,
    storage: FileTransferStorage,
    offer: Message.FileOffer,
    device: DeviceInfo,
    kind: IncomingTransferKind,
    requestId: String? = null,
    destinationDirectoryId: String? = null,
    createDestination: () -> TransferDestination,
): IncomingTransferResolution {
    val mimeType = resolveMimeType(offer.fileName, offer.mimeType)
    val existing = ledger.record(offer.transferId)
    val resolution =
        when {
            existing == null ->
                beginIncomingTransfer(
                    ledger,
                    offer,
                    device,
                    kind,
                    requestId,
                    destinationDirectoryId,
                    mimeType,
                    createDestination,
                )
            !existing.matches(offer, device, kind, destinationDirectoryId) ->
                IncomingTransferResolution(terminalSuccess = false, terminalError = "transfer_conflict")
            else ->
                when (existing.state) {
                    IncomingTransferState.COMPLETED ->
                        IncomingTransferResolution(
                            terminalSuccess = true,
                            publishedUri = existing.publishedUri,
                            folderUri = existing.destination.folderLocator,
                        )
                    IncomingTransferState.FAILED,
                    IncomingTransferState.CANCELLED,
                    -> IncomingTransferResolution(terminalSuccess = false, terminalError = existing.terminalError)
                    IncomingTransferState.PUBLISHING -> recoverPublishing(ledger, storage, existing)
                    IncomingTransferState.PARTIAL -> restorePartial(ledger, storage, existing, createDestination)
                }
        }
    return resolution
}

private fun beginIncomingTransfer(
    ledger: IncomingTransferLedger,
    offer: Message.FileOffer,
    device: DeviceInfo,
    kind: IncomingTransferKind,
    requestId: String?,
    destinationDirectoryId: String?,
    mimeType: String,
    createDestination: () -> TransferDestination,
): IncomingTransferResolution {
    val destination = createDestination()
    val now = System.currentTimeMillis()
    ledger.begin(
        IncomingTransferRecord(
            transferId = offer.transferId,
            kind = kind,
            requestId = requestId,
            destinationDirectoryId = destinationDirectoryId,
            fileName = offer.fileName,
            mimeType = mimeType,
            sizeBytes = offer.sizeBytes,
            peerId = device.id,
            destination = destination.descriptor,
            ownerGeneration = UUID.randomUUID().toString(),
            expectedSha256 = null,
            confirmedOffset = 0,
            prefixSha256 = EMPTY_SHA256,
            state = IncomingTransferState.PARTIAL,
            terminalSuccess = null,
            terminalError = null,
            publishedUri = null,
            createdAt = now,
            updatedAt = now,
        ),
    )
    return IncomingTransferResolution(destination = destination)
}

private fun IncomingTransferRecord.matches(
    offer: Message.FileOffer,
    device: DeviceInfo,
    requestedKind: IncomingTransferKind,
    requestedDestinationDirectoryId: String?,
): Boolean =
    kind == requestedKind &&
        destinationDirectoryId == requestedDestinationDirectoryId &&
        fileName == offer.fileName &&
        mimeType == resolveMimeType(offer.fileName, offer.mimeType) &&
        sizeBytes == offer.sizeBytes &&
        peerId == device.id

private fun recoverPublishing(
    ledger: IncomingTransferLedger,
    storage: FileTransferStorage,
    record: IncomingTransferRecord,
): IncomingTransferResolution {
    val published = recoverPublishingTransfer(storage, record)
    return if (published != null) {
        ledger.complete(record.transferId, published.toString())
        IncomingTransferResolution(
            terminalSuccess = true,
            publishedUri = published.toString(),
            folderUri = record.destination.folderLocator,
        )
    } else {
        ledger.terminate(
            record.transferId,
            IncomingTransferState.FAILED,
            "publication_recovery_failed",
            allowPublishing = true,
        )
        IncomingTransferResolution(terminalSuccess = false, terminalError = "publication_recovery_failed")
    }
}

private fun restorePartial(
    ledger: IncomingTransferLedger,
    storage: FileTransferStorage,
    record: IncomingTransferRecord,
    createDestination: () -> TransferDestination,
): IncomingTransferResolution {
    val isExplorer = record.requestId?.let { !recordBrowserTransfer(it) } == true
    val precheckError = precheckFilesystemPartial(ledger, record, isExplorer)
    val restored =
        if (precheckError == null) {
            runCatching { restoreTransferDestination(storage, record.destination) }.getOrNull()
        } else {
            null
        }
    return when {
        precheckError != null -> precheckError
        restored != null && restored.matchesCheckpoint(record) ->
            IncomingTransferResolution(destination = restored)
        isExplorer && record.confirmedOffset > 0L -> {
            restored?.delete?.invoke()
            safeDeleteOwnedStaging(record.destination.stagingLocator)
            ledger.terminate(record.transferId, IncomingTransferState.FAILED, "corrupted_checkpoint")
            IncomingTransferResolution(terminalSuccess = false, terminalError = "corrupted_checkpoint")
        }
        else -> recreatePartialDestination(ledger, record, restored, createDestination)
    }
}

private fun recreatePartialDestination(
    ledger: IncomingTransferLedger,
    record: IncomingTransferRecord,
    restored: TransferDestination?,
    createDestination: () -> TransferDestination,
): IncomingTransferResolution {
    restored?.delete?.invoke()
    ledger.removeMatching { it.transferId == record.transferId }
    val replacement = createDestination()
    val now = System.currentTimeMillis()
    ledger.begin(
        record.copy(
            destination = replacement.descriptor,
            ownerGeneration = UUID.randomUUID().toString(),
            expectedSha256 = null,
            confirmedOffset = 0,
            prefixSha256 = EMPTY_SHA256,
            state = IncomingTransferState.PARTIAL,
            terminalSuccess = null,
            terminalError = null,
            publishedUri = null,
            createdAt = now,
            updatedAt = now,
        ),
    )
    return IncomingTransferResolution(destination = replacement)
}

private fun TransferDestination.matchesCheckpoint(record: IncomingTransferRecord): Boolean =
    runCatching {
        val actualSize = currentSize()
        check(actualSize >= record.confirmedOffset)
        if (actualSize > record.confirmedOffset) {
            truncateTo(record.confirmedOffset)
            sync()
        }
        currentSize() == record.confirmedOffset &&
            openInput().use(::sha256Hex) == record.prefixSha256
    }.getOrDefault(false)
