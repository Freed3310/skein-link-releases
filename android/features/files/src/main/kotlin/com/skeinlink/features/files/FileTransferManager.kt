package com.skeinlink.features.files

import android.content.Context
import android.net.Uri
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.protocol.Message
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.joinAll
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.io.File
import java.io.FileInputStream
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicLong
import kotlin.coroutines.coroutineContext

internal const val DEFAULT_MIME_TYPE = "application/octet-stream"
internal const val MAX_FILE_NAME_LENGTH = 240

@Suppress("TooManyFunctions")
class FileTransferManager private constructor(
    private val context: Context,
) {
    private val history = FileTransferHistoryStore.getInstance(context)
    private val transferStorage = FileTransferStorage(context)
    private val incomingLedger = IncomingTransferLedger(context.filesDir.resolve("incoming-transfer-ledger.bin"))
    private val notifier = FileTransferNotifier(context)
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    private val transferQueue = Mutex()
    private val outgoing = OutgoingFileQueue(context, history, scope, transferQueue)
    private val activeIds = mutableSetOf<String>()
    private val controls = ConcurrentHashMap<String, FileTransferControl>()
    private val jobs = ConcurrentHashMap<String, Job>()
    private val browserUploadIds = ConcurrentHashMap.newKeySet<String>()
    private val browserRouteRevision = AtomicLong()

    @Volatile private var browserPeerId: String? = null

    val items: StateFlow<List<FileTransferItem>> = history.items

    init {
        scope.launch {
            cleanupAndroidTransfers(context, incomingLedger, activeIdsSnapshot(), startupPass = true)
        }
    }

    fun pause(id: String) {
        if (outgoing.pause(id)) return
        controls[id]?.pause()
        history.pause(id)
        history.items.value
            .firstOrNull { it.id == id }
            ?.let(notifier::progress)
    }

    fun resume(id: String) {
        if (outgoing.resume(id)) return
        controls[id]?.resume()
        history.markRunning(id)
        history.items.value
            .firstOrNull { it.id == id }
            ?.let(notifier::progress)
    }

    fun cancel(id: String) {
        if (outgoing.cancel(id)) return
        controls[id]?.cancel()
        jobs[id]?.cancel()
        history.cancel(id)
        incomingLedger.terminate(id, IncomingTransferState.CANCELLED, "cancelled")
        incomingLedger.record(id)?.let { record ->
            if (record.destination.kind == TransferDestinationKind.FILESYSTEM) {
                safeDeleteOwnedStaging(record.destination.stagingLocator)
            }
        }
        history.items.value
            .firstOrNull { it.id == id }
            ?.let(notifier::cancelled)
    }

    fun upload(
        uris: List<Uri>,
        device: DeviceInfo,
    ) = outgoing.enqueue(uris, device)

    fun uploadDocument(
        file: File,
        device: DeviceInfo,
        transferId: String,
    ) = outgoing.enqueueDocument(file, device, transferId)

    fun resumeOutgoingTransfers(device: DeviceInfo) = outgoing.restore(device)

    fun setOutgoingRoute(device: DeviceInfo?) {
        browserPeerId = device?.id
        outgoing.setRoute(device)
        browserRouteRevision.incrementAndGet()
        browserUploadIds.forEach { id ->
            controls[id]?.interruptConnection()
            jobs[id]?.cancel()
            history.waiting(id)
        }
        scope.launch {
            cleanupAndroidTransfers(context, incomingLedger, activeIdsSnapshot())
        }
    }

    fun discardOutgoingTransfers() {
        outgoing.clear()
        val active = activeIdsSnapshot()
        val removed =
            incomingLedger.removeMatching { record ->
                record.transferId !in active && record.state != IncomingTransferState.PUBLISHING
            }
        scope.launch {
            cleanupRemovedTransferRecords(removed, activeIdsSnapshot())
            cleanupAndroidTransfers(context, incomingLedger, activeIdsSnapshot())
        }
    }

    fun discardOutgoingTransfers(peerId: String) {
        outgoing.clear(peerId)
        val active = activeIdsSnapshot()
        val removed =
            incomingLedger.removeMatching { record ->
                record.transferId !in active &&
                    record.peerId == peerId &&
                    record.state != IncomingTransferState.PUBLISHING
            }
        scope.launch {
            cleanupRemovedTransferRecords(removed, activeIdsSnapshot())
            cleanupAndroidTransfers(context, incomingLedger, activeIdsSnapshot())
        }
    }

    private fun activeIdsSnapshot(): Set<String> = synchronized(activeIds) { activeIds.toSet() }

    suspend fun interruptIncomingTransfers() {
        val previous = jobs.toMap()
        previous.forEach { (id, job) ->
            job.cancel()
            controls[id]?.closeRoute()
            history.waiting(id)
        }
        previous.values.toList().joinAll()
    }

    fun clearFinishedHistory() {
        scope.launch {
            history.clearFinished()
            AndroidFileBrowser.clearThumbnailCache()
        }
    }

    @Suppress("ReturnCount")
    fun receive(
        offer: Message.FileOffer,
        device: DeviceInfo,
        sendResult: suspend (Message.FileResult) -> Unit,
    ) {
        val syncMime = offer.mimeType == SYNC_FOLDER_PACKAGE_MIME
        val syncExtension = offer.fileName.endsWith(SYNC_FOLDER_PACKAGE_EXTENSION)
        if (syncMime || syncExtension) {
            if (syncMime && syncExtension) {
                receiveSyncPackage(offer, device, sendResult)
            } else {
                scope.launch {
                    sendResult(Message.FileResult(offer.transferId, false, "invalid_sync_package"))
                }
            }
            return
        }
        val validationError = validateOffer(offer)
        if (validationError != null) {
            scope.launch { sendResult(Message.FileResult(offer.transferId, false, validationError)) }
            return
        }
        synchronized(activeIds) {
            if (!activeIds.add(offer.transferId)) return
        }
        val control = FileTransferControl().also { controls[offer.transferId] = it }
        launchIncomingTransfer(
            transferId = offer.transferId,
            fileName = offer.fileName,
            control = control,
            execute = {
                transferQueue.withLock {
                    receiveFileOffer(history, notifier, transferStorage, incomingLedger, offer, device, control)
                }
            },
            send = { result ->
                sendResult(Message.FileResult(offer.transferId, result.terminalSuccess == true, result.terminalError))
            },
        )
    }

    private fun receiveSyncPackage(
        offer: Message.FileOffer,
        device: DeviceInfo,
        sendResult: suspend (Message.FileResult) -> Unit,
    ) {
        val invalid = validateOffer(offer)
        if (invalid != null) {
            scope.launch { sendResult(Message.FileResult(offer.transferId, false, invalid)) }
            return
        }
        synchronized(activeIds) { if (!activeIds.add(offer.transferId)) return }
        val control = FileTransferControl().also { controls[offer.transferId] = it }
        scope.launch {
            try {
                val publishedUri =
                    transferQueue.withLock {
                        val resolution = resolveSyncPackageOffer(incomingLedger, transferStorage, offer, device)
                        if (resolution.terminalSuccess == true) {
                            resolution.publishedUri
                        } else {
                            val destination = requireNotNull(resolution.destination)
                            val digest =
                                retryInterruptedTransfer("Receive sync ${offer.transferId}") {
                                    downloadToStaging(incomingLedger, offer, device, destination, control) {}
                                }
                            destination.sync()
                            check(destination.openInput().use(::sha256Hex) == digest)
                            incomingLedger.markPublishing(offer.transferId)
                            destination.publish()
                            incomingLedger.complete(offer.transferId, destination.fileUri.toString())
                            destination.fileUri.toString()
                        }
                    }
                val file = File(requireNotNull(Uri.parse(publishedUri).path))
                val applied = SyncFolderManager.getInstance(context).applyPackage(file, device.name, device.id)
                sendResult(Message.FileResult(offer.transferId, applied, if (applied) null else "sync_folder_disabled"))
            } catch (error: CancellationException) {
                throw error
            } catch (
                @Suppress("TooGenericExceptionCaught") error: Exception,
            ) {
                sendResult(Message.FileResult(offer.transferId, false, error.message?.take(160) ?: "sync_failed"))
            } finally {
                controls.remove(offer.transferId)
                synchronized(activeIds) { activeIds.remove(offer.transferId) }
            }
        }
    }

    fun receiveIntoBrowser(
        request: Message.StorageUploadRequest,
        browser: AndroidFileBrowser,
        device: DeviceInfo,
        sendResult: suspend (Message.StorageUploadResult) -> Unit,
    ) {
        val offer = browserUploadOffer(request)
        val invalid = validateOffer(offer)
        if (invalid != null || request.requestId.isBlank() || request.destinationDirectoryId.isBlank()) {
            scope.launch { sendResult(rejectedUpload(request, invalid)) }
            return
        }
        synchronized(activeIds) {
            if (!activeIds.add(request.transferId)) return
        }
        val control = FileTransferControl().also { controls[request.transferId] = it }
        val record = recordBrowserTransfer(request.requestId)
        launchIncomingTransfer(
            recordHistory = record,
            transferId = request.transferId,
            fileName = request.fileName,
            control = control,
            execute = {
                transferQueue.withLock {
                    receiveBrowserUpload(
                        history.takeIf { record },
                        notifier,
                        transferStorage,
                        incomingLedger,
                        offer,
                        request,
                        browser,
                        device,
                        control,
                    )
                }
            },
            send = { result ->
                sendResult(
                    Message.StorageUploadResult(
                        request.requestId,
                        request.transferId,
                        result.terminalSuccess == true,
                        result.terminalError,
                    ),
                )
            },
        )
    }

    fun uploadFromBrowser(
        request: Message.StorageDownloadRequest,
        browserFile: BrowserFile,
        device: DeviceInfo,
        sendResult: suspend (Message.StorageDownloadResult) -> Unit,
    ) {
        if (isMalformedBrowserRequest(request.requestId, request.transferId)) {
            scope.launch { sendResult(rejectedDownload(request)) }
            return
        }
        synchronized(activeIds) {
            if (!activeIds.add(request.transferId)) return
        }
        val control = FileTransferControl().also { controls[request.transferId] = it }
        val revision = browserRouteRevision.get()
        browserUploadIds.add(request.transferId)
        val job =
            scope.launch(start = CoroutineStart.LAZY) {
                try {
                    val rejected = rejectedBrowserMedia(request, browserFile)
                    if (rejected != null) {
                        sendResult(rejected)
                        return@launch
                    }
                    transferQueue.withLock {
                        val changedRoute = browserRouteRevision.get() != revision || browserPeerId != device.id
                        if (changedRoute) throw CancellationException("File route changed")
                        control.awaitReady()
                        val client = FileTransferClient(device)
                        client.uploadBrowserFile(context, history, notifier, request, browserFile, device.name, control)
                    }
                    sendResult(Message.StorageDownloadResult(request.requestId, request.transferId, true))
                } catch (e: CancellationException) {
                    if (control.cancelled) {
                        if (request.recordsHistory()) history.cancel(request.transferId)
                        sendResult(
                            Message.StorageDownloadResult(request.requestId, request.transferId, false, "cancelled"),
                        )
                    } else {
                        throw e
                    }
                } catch (
                    @Suppress("TooGenericExceptionCaught") e: Exception,
                ) {
                    coroutineContext.ensureActive()
                    val failure = logFailure(request.transferId, request.entryId, "send", e)
                    if (request.recordsHistory() && history.items.value.any { it.id == request.transferId }) {
                        reportFailure(history, notifier, request.transferId, failure.name)
                    }
                    sendResult(
                        Message.StorageDownloadResult(
                            requestId = request.requestId,
                            transferId = request.transferId,
                            success = false,
                            error = failure.wireDetail(e),
                        ),
                    )
                }
            }
        registerJob(request.transferId, job)
    }

    private fun launchIncomingTransfer(
        transferId: String,
        fileName: String,
        control: FileTransferControl,
        recordHistory: Boolean = true,
        execute: suspend () -> IncomingTransferResolution,
        send: suspend (IncomingTransferResolution) -> Unit,
    ) {
        val job =
            scope.launch(start = CoroutineStart.LAZY) {
                try {
                    send(execute())
                } catch (e: CancellationException) {
                    if (control.cancelled) {
                        if (recordHistory) history.cancel(transferId)
                        incomingLedger.terminate(transferId, IncomingTransferState.CANCELLED, "cancelled")
                        send(IncomingTransferResolution(terminalSuccess = false, terminalError = "cancelled"))
                    } else {
                        throw e
                    }
                } catch (
                    @Suppress("TooGenericExceptionCaught") e: Exception,
                ) {
                    coroutineContext.ensureActive()
                    val failure = logFailure(transferId, fileName, "receive", e)
                    if (recordHistory || !isRetryableTransferFailure(e)) {
                        incomingLedger.terminate(transferId, IncomingTransferState.FAILED, failure.wireDetail(e))
                    }
                    if (recordHistory) reportFailure(history, notifier, transferId, failure.name)
                    send(IncomingTransferResolution(terminalSuccess = false, terminalError = failure.wireDetail(e)))
                }
            }
        registerJob(transferId, job)
    }

    private fun registerJob(
        id: String,
        job: Job,
    ) {
        jobs[id] = job
        job.invokeOnCompletion {
            browserUploadIds.remove(id)
            controls.remove(id)
            jobs.remove(id, job)
            synchronized(activeIds) { activeIds.remove(id) }
        }
        job.start()
    }

    companion object {
        @Volatile private var instance: FileTransferManager? = null

        fun getInstance(context: Context): FileTransferManager =
            instance
                ?: synchronized(this) {
                    instance ?: FileTransferManager(context.applicationContext).also { instance = it }
                }
    }
}

private suspend fun receiveFileOffer(
    history: FileTransferHistoryStore,
    notifier: FileTransferNotifier,
    transferStorage: FileTransferStorage,
    incomingLedger: IncomingTransferLedger,
    offer: Message.FileOffer,
    device: DeviceInfo,
    control: FileTransferControl,
): IncomingTransferResolution {
    val resolution = resolveFileOffer(incomingLedger, transferStorage, offer, device)
    if (resolution.terminalSuccess != null) {
        if (resolution.terminalSuccess) {
            history.complete(
                offer.transferId,
                localUri = resolution.publishedUri,
                folderUri = resolution.folderUri,
            )
        }
        return resolution
    }
    history.start(
        queuedItem(
            id = offer.transferId,
            fileName = offer.fileName,
            mimeType = resolveMimeType(offer.fileName, offer.mimeType),
            sizeBytes = offer.sizeBytes,
            direction = FileTransferDirection.RECEIVED,
            peerName = device.name,
        ),
    )
    control.awaitReady()
    history.markRunning(offer.transferId)
    downloadOne(
        history,
        notifier,
        transferStorage,
        incomingLedger,
        offer,
        device,
        requireNotNull(resolution.destination),
        control,
    )
    return IncomingTransferResolution(terminalSuccess = true)
}

private suspend fun receiveBrowserUpload(
    history: FileTransferHistoryStore?,
    notifier: FileTransferNotifier,
    transferStorage: FileTransferStorage,
    incomingLedger: IncomingTransferLedger,
    offer: Message.FileOffer,
    request: Message.StorageUploadRequest,
    browser: AndroidFileBrowser,
    device: DeviceInfo,
    control: FileTransferControl,
): IncomingTransferResolution {
    val resolution = resolveBrowserUpload(incomingLedger, transferStorage, offer, request, browser, device)
    if (resolution.terminalSuccess != null) {
        if (resolution.terminalSuccess) {
            history?.complete(
                request.transferId,
                localUri = resolution.publishedUri,
                folderUri = resolution.folderUri,
            )
        }
        return resolution
    }
    history?.start(browserUploadRow(request, device))
    control.awaitReady()
    history?.markRunning(request.transferId)
    downloadOne(
        history,
        notifier,
        transferStorage,
        incomingLedger,
        offer,
        device,
        requireNotNull(resolution.destination),
        control,
    )
    return IncomingTransferResolution(terminalSuccess = true)
}

internal suspend fun FileTransferClient.uploadBrowserFile(
    context: Context,
    history: FileTransferHistoryStore,
    notifier: FileTransferNotifier,
    request: Message.StorageDownloadRequest,
    browserFile: BrowserFile,
    peerName: String,
    control: FileTransferControl? = null,
) {
    val prepared = prepareBrowserUpload(context, browserFile, if (request.previewOnly) 1920 else 0)
    val metadata = prepared.metadata
    val transferHistory = history.takeIf { request.recordsHistory() }
    transferHistory?.start(
        FileTransferItem(
            id = request.transferId,
            fileName = metadata.displayName,
            mimeType = metadata.mimeType,
            sizeBytes = metadata.sizeBytes,
            direction = FileTransferDirection.SENT,
            peerName = peerName,
            progress = 0f,
            state = FileTransferState.IN_PROGRESS,
            timestamp = System.currentTimeMillis(),
            localUri = Uri.fromFile(browserFile.file).toString(),
            folderUri =
                browserFile.file.parentFile
                    ?.toURI()
                    ?.toString(),
            sourcePath = browserFile.file.absolutePath,
        ),
    )
    try {
        upload(
            metadata = metadata,
            transferId = request.transferId,
            openInput = { FileInputStream(prepared.uploadFile) },
            browserRequestId = request.requestId,
            browserFolderArchive = browserFile.isDirectory,
            control = control,
        ) { progress ->
            transferHistory?.progress(request.transferId, progress)
            if (shouldNotifyBrowserUpload(request)) {
                history.items.value
                    .firstOrNull { it.id == request.transferId }
                    ?.let(notifier::progress)
            }
        }
        transferHistory?.complete(request.transferId)
        if (shouldNotifyBrowserUpload(request)) {
            history.items.value
                .firstOrNull { it.id == request.transferId }
                ?.let(notifier::completed)
        }
    } finally {
        prepared.temporaryFile?.delete()
    }
}

internal fun shouldNotifyBrowserUpload(request: Message.StorageDownloadRequest): Boolean =
    request.recordsHistory() && !request.silent

internal fun sanitizeFileName(value: String): String =
    value
        .substringAfterLast('/')
        .substringAfterLast('\\')
        .filterNot(Char::isISOControl)
        .trim()
        .take(MAX_FILE_NAME_LENGTH)
        .ifBlank { "File" }
