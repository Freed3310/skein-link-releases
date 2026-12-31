package com.skeinlink.features.files

import android.content.Context
import android.net.Uri
import com.skeinlink.core.pairing.DeviceInfo
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.io.File
import java.io.FileInputStream
import java.net.SocketException
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap

@Suppress("TooManyFunctions")
internal class OutgoingFileQueue(
    private val context: Context,
    private val history: FileTransferHistoryStore,
    private val scope: CoroutineScope,
    private val transferQueue: Mutex,
    private val upload: suspend (DeviceInfo, String, PreparedUpload, FileTransferControl, (Float) -> Unit) -> Unit =
        { device, id, prepared, control, progress ->
            FileTransferClient(device).upload(prepared.metadata, id, prepared.openInput, control, onProgress = progress)
        },
) {
    private val route = MutableStateFlow<DeviceInfo?>(null)
    private val routeRevision = MutableStateFlow(0L)
    private val controls = ConcurrentHashMap<String, FileTransferControl>()
    private val jobs = ConcurrentHashMap<String, Job>()
    private val retrying = ConcurrentHashMap.newKeySet<String>()
    private val storage = FileTransferStorage(context)
    private val notifier = FileTransferNotifier(context)

    fun setRoute(device: DeviceInfo?) {
        route.value = device
        routeRevision.update { it + 1 }
        controls.values.forEach(FileTransferControl::interruptConnection)
        if (device == null) {
            history.items.value
                .filter { controls.containsKey(it.id) && it.state == FileTransferState.IN_PROGRESS }
                .forEach { history.waiting(it.id) }
        }
    }

    fun enqueue(
        uris: List<Uri>,
        device: DeviceInfo,
    ) {
        uris.distinct().forEach { uri ->
            val id = UUID.randomUUID().toString()
            enqueueOne(uri, queuedUploadItem(id, uri, device))
        }
    }

    fun enqueueDocument(
        file: File,
        device: DeviceInfo,
        id: String,
    ) {
        val uri = Uri.fromFile(file)
        enqueueOne(uri, queuedUploadItem(id, uri, device), disposableSource = file)
    }

    private fun enqueueOne(
        uri: Uri,
        item: FileTransferItem,
        retryOf: String? = null,
        disposableSource: File? = null,
    ) {
        val id = item.id
        history.start(item.copy(state = FileTransferState.PREPARING))
        launch(id) { control ->
            try {
                val prepared =
                    prepareUploadTimed(context, uri, id, true) {
                        if (control.cancelled) throw CancellationException("Transfer cancelled")
                    }
                try {
                    if (control.cancelled) throw CancellationException("Transfer cancelled")
                    val preview = storage.createPreview(prepared.historyUri, id, prepared.metadata.mimeType)
                    beginUpload(history, storage, id, prepared, item, preview)
                    disposableSource?.delete()
                    retryOf?.let {
                        if (!cancel(it)) history.cancel(it)
                        retrying.remove(it)
                    }
                    send(id, requireNotNull(item.peerId), prepared, control)
                } finally {
                    if (control.cancelled ||
                        history.items.value
                            .firstOrNull { it.id == id }
                            ?.sourcePath == null
                    ) {
                        prepared.retainedFile?.parentFile?.deleteRecursively()
                    }
                }
            } finally {
                disposableSource?.delete()
                retryOf?.let { retrying.remove(it) }
            }
        }
        disposableSource?.let { source -> jobs[id]?.invokeOnCompletion { source.delete() } }
    }

    fun restore(device: DeviceInfo) {
        history.items.value.filter { it.peerId != null && it.direction == FileTransferDirection.SENT }.forEach { item ->
            when {
                item.state == FileTransferState.COMPLETED ||
                    item.state == FileTransferState.CANCELLED -> history.releaseSource(item.id)
                item.peerId != device.id -> Unit
                item.sourcePath != null && item.state.isUnfinished -> restoreItem(item)
            }
        }
    }

    private fun restoreItem(item: FileTransferItem) {
        launch(item.id, item.state == FileTransferState.PAUSED) { control ->
            val source = File(requireNotNull(item.sourcePath))
            check(
                source.isFile && source.length() == item.sizeBytes,
            ) { "Retained upload source is missing or changed" }
            val prepared =
                PreparedUpload(
                    metadata = FileMetadata(item.fileName, item.mimeType, item.sizeBytes),
                    temporaryFile = null,
                    retainedFile = source,
                    historyUri = item.localUri?.let(Uri::parse) ?: Uri.fromFile(source),
                    openInput = { FileInputStream(source) },
                )
            send(item.id, requireNotNull(item.peerId), prepared, control)
        }
    }

    fun pause(id: String): Boolean =
        controls[id]?.let {
            it.pause()
            history.pause(id)
            true
        } ?: false

    fun resume(id: String): Boolean {
        val control = controls[id]
        if (control != null) {
            history.markRunning(id)
            history.waiting(id)
            control.resume()
            return true
        }
        return history.items.value
            .firstOrNull {
                it.id == id &&
                    it.direction == FileTransferDirection.SENT &&
                    it.state == FileTransferState.FAILED &&
                    it.sourcePath != null
            }?.let { item -> manualRetryPeerId(item, route.value)?.let { item.copy(peerId = it) } }
            ?.let { item ->
                if (retrying.add(id)) {
                    enqueueOne(
                        Uri.fromFile(File(requireNotNull(item.sourcePath))),
                        item.copy(id = UUID.randomUUID().toString(), sourcePath = null, progress = 0f, error = null),
                        retryOf = id,
                    )
                }
                true
            } ?: false
    }

    fun cancel(id: String): Boolean {
        val item =
            history.items.value.firstOrNull {
                it.id == id && it.peerId != null && (it.state.isUnfinished || it.sourcePath != null)
            }
                ?: return false
        history.cancel(id)
        controls[id]?.cancel()
        jobs[id]?.cancel()
        if (jobs[id] == null) history.releaseSource(id)
        notifier.cancelled(item)
        return true
    }

    fun clear(peerId: String? = null) {
        if (peerId == null) setRoute(null)
        history.items.value
            .filter { it.direction == FileTransferDirection.SENT && (peerId == null || it.peerId == peerId) }
            .forEach { cancel(it.id) }
    }

    private fun launch(
        id: String,
        paused: Boolean = false,
        action: suspend (FileTransferControl) -> Unit,
    ) {
        val control = FileTransferControl().also { if (paused) it.pause() }
        if (controls.putIfAbsent(id, control) != null) return
        val job =
            scope.launch(start = CoroutineStart.LAZY) {
                try {
                    action(control)
                    history.complete(id)
                    notifyTransferCompleted(history, notifier, id)
                } catch (error: CancellationException) {
                    if (control.cancelled) history.cancel(id) else throw error
                } catch (
                    @Suppress("TooGenericExceptionCaught") error: Exception,
                ) {
                    history.fail(id, logFailure(id, "queued file", "send", error).name)
                    history.items.value
                        .firstOrNull { it.id == id }
                        ?.let(notifier::failed)
                } finally {
                    val state =
                        history.items.value
                            .firstOrNull { it.id == id }
                            ?.state
                    if (state == FileTransferState.COMPLETED || state == FileTransferState.CANCELLED) {
                        history.releaseSource(id)
                    }
                    controls.remove(id)
                    jobs.remove(id)
                }
            }
        jobs[id] = job
        job.invokeOnCompletion {
            if (control.cancelled) history.releaseSource(id)
            controls.remove(id, control)
            jobs.remove(id, job)
        }
        job.start()
    }

    @Suppress("ThrowsCount")
    private suspend fun send(
        id: String,
        peerId: String,
        prepared: PreparedUpload,
        control: FileTransferControl,
    ) {
        var retryDelay = 500L
        var failures = 0
        var revision = routeRevision.value
        while (true) {
            control.awaitReady()
            history.waiting(id)
            val device = route.first { it?.id == peerId } ?: continue
            if (revision != routeRevision.value) {
                revision = routeRevision.value
                failures = 0
                retryDelay = 500L
            }
            control.awaitReady()
            try {
                transferQueue.withLock {
                    control.awaitReady()
                    if (route.value != device) throw SocketException("File route changed")
                    history.markRunning(id)
                    val attemptRevision = revision
                    control.routeCurrent = { routeRevision.value == attemptRevision && route.value == device }
                    try {
                        upload(device, id, prepared, control) { progress ->
                            history.progress(id, progress)
                            history.items.value
                                .firstOrNull { it.id == id }
                                ?.let(notifier::progress)
                        }
                    } finally {
                        control.routeCurrent = { true }
                    }
                }
                return
            } catch (error: CancellationException) {
                throw error
            } catch (
                @Suppress("TooGenericExceptionCaught") error: Exception,
            ) {
                if (!isRetryableTransferFailure(error) && route.value == device) throw error
                history.waiting(id)
                history.items.value
                    .firstOrNull { it.id == id }
                    ?.let(notifier::progress)
                failures++
                if (failures >= 3) {
                    val resumeRevision = control.resumeRevision.value
                    history.pause(id)
                    combine(routeRevision, control.resumeRevision) { route, resumed ->
                        route != revision || resumed != resumeRevision
                    }.first { it }
                    failures = 0
                    retryDelay = 500L
                } else {
                    delay(retryDelay)
                    retryDelay *= 2
                }
            }
        }
    }
}
