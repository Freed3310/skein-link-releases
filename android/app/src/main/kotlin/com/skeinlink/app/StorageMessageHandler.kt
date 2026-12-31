package com.skeinlink.app

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import androidx.core.content.ContextCompat
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import com.skeinlink.core.transport.ActiveTransportHolder
import com.skeinlink.core.transport.DeliveryPolicy
import com.skeinlink.core.transport.TransportRouter
import com.skeinlink.core.transport.carriesBulkPayload
import com.skeinlink.features.files.AndroidFileBrowser
import com.skeinlink.features.files.FileTransferManager
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.util.concurrent.atomic.AtomicLong

internal class StorageMessageHandler(
    context: Context,
    private val fileTransferManager: FileTransferManager,
    private val scope: CoroutineScope,
) {
    private val context = context.applicationContext
    private val fileBrowser = AndroidFileBrowser(context.applicationContext)
    private val thumbnails = StorageThumbnailDispatcher(scope, fileBrowser::thumbnail)
    private val thumbnailSession = AtomicLong()

    fun invalidateThumbnails() {
        thumbnailSession.incrementAndGet()
    }

    fun close() {
        invalidateThumbnails()
        thumbnails.close()
        AndroidFileBrowser.clearThumbnailCache()
    }

    suspend fun handle(
        message: Message?,
        router: TransportRouter,
        sendMutex: Mutex,
        device: DeviceInfo,
    ): Boolean =
        when (message) {
            is Message.StorageListRequest -> {
                handleListRequest(message, router, sendMutex)
                true
            }
            is Message.StorageDownloadRequest -> {
                handleDownloadRequest(message, router, sendMutex, device)
                true
            }
            is Message.StorageThumbnailRequest -> {
                handleThumbnailRequest(message, router, sendMutex)
                true
            }
            is Message.StorageMutationRequest -> {
                scope.launch {
                    val response =
                        if (isLanConnected()) {
                            withContext(Dispatchers.IO) { fileBrowser.mutate(message) }
                        } else {
                            Message.StorageMutationResult(message.requestId, false, "lan_required")
                        }
                    send(response, router, sendMutex)
                }
                true
            }
            is Message.StorageUploadRequest -> {
                fileTransferManager.receiveIntoBrowser(message, fileBrowser, device) { result ->
                    send(result, router, sendMutex)
                }
                true
            }
            else -> false
        }

    private suspend fun handleThumbnailRequest(
        request: Message.StorageThumbnailRequest,
        router: TransportRouter,
        sendMutex: Mutex,
    ) {
        val epoch = thumbnailSession.get()
        val transport = ActiveTransportHolder.current.value
        val current = {
            transport != null && ActiveTransportHolder.current.value === transport && thumbnailSession.get() == epoch
        }
        val respond: suspend (Message.StorageThumbnailResult) -> Unit = { response ->
            sendMutex.withLock {
                if (current()) router.send(MessageCodec.encode(response), DeliveryPolicy.LIVE_EVENT)
            }
        }
        if (!isLanConnected()) {
            respond(Message.StorageThumbnailResult(request.requestId, request.entryId, error = "lan_required"))
        } else if (!thumbnails.submit(request, current, respond)) {
            respond(Message.StorageThumbnailResult(request.requestId, request.entryId, error = "preview_unavailable"))
        }
    }

    private fun handleListRequest(
        request: Message.StorageListRequest,
        router: TransportRouter,
        sendMutex: Mutex,
    ) {
        scope.launch {
            val response =
                if (request.mediaSyncSince != null && !hasMediaImportAccess()) {
                    Message.StorageListResponse(
                        requestId = request.requestId,
                        directoryId = request.directoryId,
                        parentDirectoryId = "",
                        directoryName = "",
                        offset = request.offset.coerceAtLeast(0),
                        totalCount = 0,
                        entries = emptyList(),
                        error = "permission_required",
                    )
                } else if (isLanConnected()) {
                    withContext(Dispatchers.IO) { fileBrowser.list(request) }
                } else {
                    Message.StorageListResponse(
                        requestId = request.requestId,
                        directoryId = request.directoryId,
                        parentDirectoryId = "",
                        directoryName = "",
                        offset = request.offset.coerceAtLeast(0),
                        totalCount = 0,
                        entries = emptyList(),
                        error = "lan_required",
                    )
                }
            send(response, router, sendMutex)
        }
    }

    private suspend fun handleDownloadRequest(
        request: Message.StorageDownloadRequest,
        router: TransportRouter,
        sendMutex: Mutex,
        device: DeviceInfo,
    ) {
        val browserFile =
            if (isLanConnected()) {
                fileBrowser.resolveDownload(request.entryId)
            } else {
                Result.failure(IllegalStateException("lan_required"))
            }
        browserFile.fold(
            onSuccess = { file ->
                fileTransferManager.uploadFromBrowser(request, file, device) { result ->
                    send(result, router, sendMutex)
                }
            },
            onFailure = { error ->
                send(
                    Message.StorageDownloadResult(
                        requestId = request.requestId,
                        transferId = request.transferId,
                        success = false,
                        error = (error.message ?: "access_denied").take(160),
                    ),
                    router,
                    sendMutex,
                )
            },
        )
    }

    private suspend fun send(
        message: Message,
        router: TransportRouter,
        sendMutex: Mutex,
    ) {
        sendMutex.withLock {
            router.send(MessageCodec.encode(message), DeliveryPolicy.LIVE_EVENT)
        }
    }

    private fun isLanConnected(): Boolean =
        ActiveTransportHolder.current.value
            ?.kind
            ?.carriesBulkPayload == true

    private fun hasMediaImportAccess(): Boolean =
        when {
            Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU ->
                listOf(Manifest.permission.READ_MEDIA_IMAGES, Manifest.permission.READ_MEDIA_VIDEO).all(::isGranted)
            else -> isGranted(Manifest.permission.READ_EXTERNAL_STORAGE)
        }

    private fun isGranted(permission: String): Boolean =
        ContextCompat.checkSelfPermission(context, permission) == PackageManager.PERMISSION_GRANTED
}
