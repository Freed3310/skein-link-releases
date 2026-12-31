package com.skeinlink.app

import android.app.ActivityManager
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import androidx.core.app.NotificationCompat
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.protocol.Message
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.io.File

private const val REMOTE_SCAN_CHANNEL_ID = "remote_scan_v1"
private const val REMOTE_SCAN_NOTIFICATION_ID = 67

internal class RemoteScanController(
    context: Context,
    private val scope: CoroutineScope,
    private val sendResult: suspend (Message.RemoteScanResult) -> Unit,
    private val sendDocument: suspend (File, DeviceInfo, String, Long) -> Boolean,
    private val cancelDocument: (String) -> Unit,
) {
    private val context = context.applicationContext
    private val notificationManager = context.getSystemService(NotificationManager::class.java)
    private val requestGate = RemoteScanRequestGate()
    private val stateMutex = Mutex()

    @Volatile private var closed = false

    @Volatile private var activeRequest: Message.RemoteScanRequest? = null
    private var timeoutJob: Job? = null
    private var activePeer: DeviceInfo? = null
    private val queuedDocuments = LinkedHashSet<String>()
    private val documentPeers = LinkedHashMap<String, String>()

    val pendingRequestId: String? get() = activeRequest?.requestId

    suspend fun handle(
        request: Message.RemoteScanRequest,
        device: DeviceInfo,
    ) = withState {
        if (request.mode == "cancel_document") {
            if (documentPeers[request.requestId] == device.id) {
                cancelDocument(request.requestId)
                if (activeRequest?.requestId == request.requestId) {
                    completeLocked(request.requestId, null, "cancelled")
                }
                DocumentScanSession.end(request.requestId)
                documentScanFile(context, request.requestId)?.delete()
                documentPeers.remove(request.requestId)
            }
            return@withState
        }
        if (request.mode !in setOf("code", "document") ||
            (request.mode == "document" && documentScanFile(context, request.requestId) == null)
        ) {
            sendResult(Message.RemoteScanResult(request.requestId, error = "unsupported_mode"))
            return@withState
        }
        val ttlMs = if (request.mode == "document") DOCUMENT_SCAN_REQUEST_TTL_MS else MAX_REMOTE_SCAN_REQUEST_TTL_MS
        val now = System.currentTimeMillis()
        when (requestGate.evaluate(request.requestId, request.expiresAt, now, ttlMs)) {
            RemoteScanRequestDecision.DUPLICATE -> Unit
            RemoteScanRequestDecision.EXPIRED ->
                sendResult(
                    Message.RemoteScanResult(request.requestId, error = "expired"),
                )
            RemoteScanRequestDecision.ACCEPT -> openRequest(request, device, now, ttlMs)
        }
    }

    private suspend fun openRequest(
        request: Message.RemoteScanRequest,
        device: DeviceInfo,
        now: Long,
        ttlMs: Long,
    ) {
        activeRequest?.let { previous ->
            if (previous.mode == "document") {
                DocumentScanSession.end(previous.requestId)
                documentScanFile(context, previous.requestId)?.delete()
            }
            sendResult(Message.RemoteScanResult(previous.requestId, error = "replaced"))
        }
        val localRequest = request.copy(expiresAt = now + ttlMs)
        activeRequest = localRequest
        activePeer = device
        if (request.mode == "document") {
            documentPeers[request.requestId] = device.id
            if (documentPeers.size > 128) documentPeers.remove(documentPeers.keys.first())
            DocumentScanSession.start(request.requestId)
        }
        timeoutJob?.cancel()
        showNotification(localRequest)
        val processInfo = ActivityManager.RunningAppProcessInfo()
        ActivityManager.getMyMemoryState(processInfo)
        if (processInfo.importance <= ActivityManager.RunningAppProcessInfo.IMPORTANCE_FOREGROUND) {
            context.startActivity(remoteScannerIntent(context, localRequest))
        }
        timeoutJob =
            scope.launch {
                delay((localRequest.expiresAt - System.currentTimeMillis()).coerceAtLeast(1))
                complete(request.requestId, payload = null, error = "expired")
            }
    }

    suspend fun complete(
        requestId: String,
        payload: RemoteScanPayload?,
        error: String?,
    ) = withState { completeLocked(requestId, payload, error) }

    private suspend fun completeLocked(
        requestId: String,
        payload: RemoteScanPayload?,
        error: String?,
    ) {
        val request = activeRequest ?: return
        if (request.requestId != requestId) return
        activeRequest = null
        activePeer = null
        DocumentScanSession.end(requestId)
        timeoutJob?.cancel()
        timeoutJob = null
        notificationManager.cancel(REMOTE_SCAN_NOTIFICATION_ID)

        val safePayload =
            payload?.takeIf {
                it.value.length in 1..MAX_REMOTE_SCAN_VALUE_CHARS &&
                    (request.mode == "document") == (it.kind == "document")
            }
        if (request.mode == "document" && safePayload == null) documentScanFile(context, requestId)?.delete()
        val result =
            if (safePayload != null && System.currentTimeMillis() <= request.expiresAt) {
                Message.RemoteScanResult(
                    requestId = requestId,
                    kind = safePayload.kind,
                    format = safePayload.format,
                    value = safePayload.value,
                )
            } else {
                Message.RemoteScanResult(requestId = requestId, error = error ?: "invalid_result")
            }
        sendResult(result)
    }

    suspend fun completeDocument(requestId: String) = withState { completeDocumentLocked(requestId) }

    private suspend fun completeDocumentLocked(requestId: String) {
        val file = documentScanFile(context, requestId) ?: return
        if (requestId in queuedDocuments) return
        val request = activeRequest
        val peer = activePeer
        if (request?.requestId != requestId || request.mode != "document" || peer == null) {
            file.delete()
        } else if (System.currentTimeMillis() > request.expiresAt || !file.isFile) {
            file.delete()
            completeLocked(requestId, null, "expired")
        } else if (sendDocument(file, peer, requestId, request.expiresAt)) {
            queuedDocuments.add(requestId)
            if (queuedDocuments.size > 128) queuedDocuments.remove(queuedDocuments.first())
            completeLocked(requestId, RemoteScanPayload("document", "PDF", requestId), null)
        } else {
            file.delete()
            completeLocked(requestId, null, "peer_changed")
        }
    }

    private suspend fun withState(action: suspend () -> Unit) {
        stateMutex.withLock {
            try {
                if (!closed) action()
            } finally {
                if (closed) closeLocked()
            }
        }
    }

    fun close() {
        closed = true
        timeoutJob?.cancel()
        notificationManager.cancel(REMOTE_SCAN_NOTIFICATION_ID)
        if (stateMutex.tryLock()) {
            try {
                closeLocked()
            } finally {
                stateMutex.unlock()
            }
        }
    }

    private fun closeLocked() {
        activeRequest?.let { DocumentScanSession.end(it.requestId) }
        activeRequest?.takeIf { it.mode == "document" && it.requestId !in queuedDocuments }?.let {
            documentScanFile(context, it.requestId)?.delete()
        }
        timeoutJob?.cancel()
        timeoutJob = null
        activeRequest = null
        activePeer = null
    }

    private fun showNotification(request: Message.RemoteScanRequest) {
        notificationManager.createNotificationChannel(
            NotificationChannel(
                REMOTE_SCAN_CHANNEL_ID,
                context.getString(R.string.remote_scan_channel_name),
                NotificationManager.IMPORTANCE_HIGH,
            ).apply { description = context.getString(R.string.remote_scan_channel_description) },
        )
        val contentIntent =
            PendingIntent.getActivity(
                context,
                request.requestId.hashCode(),
                remoteScannerIntent(context, request),
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
            )
        val notification =
            NotificationCompat
                .Builder(context, REMOTE_SCAN_CHANNEL_ID)
                .setSmallIcon(com.skeinlink.design.R.drawable.skeinlink_status_icon)
                .setContentTitle(
                    if (request.mode == "document") {
                        context.getString(R.string.document_scan_title)
                    } else {
                        context.getString(
                            R.string.remote_scan_notification_title,
                            com.skeinlink.core.pairing.ActivePeerPlatformHolder.currentLabel,
                        )
                    },
                ).setContentText(
                    if (request.mode == "document") {
                        context.getString(
                            R.string.document_scan_request,
                            com.skeinlink.core.pairing.ActivePeerPlatformHolder.currentLabel,
                        )
                    } else {
                        context.getString(R.string.remote_scan_notification_body)
                    },
                ).setContentIntent(contentIntent)
                .setAutoCancel(true)
                .setPriority(NotificationCompat.PRIORITY_HIGH)
                .setTimeoutAfter((request.expiresAt - System.currentTimeMillis()).coerceAtLeast(1))
                .build()
        notificationManager.notify(REMOTE_SCAN_NOTIFICATION_ID, notification)
    }
}

private fun remoteScannerIntent(
    context: Context,
    request: Message.RemoteScanRequest,
): Intent =
    Intent(
        context,
        if (request.mode ==
            "document"
        ) {
            DocumentScanActivity::class.java
        } else {
            RemoteScanActivity::class.java
        },
    ).putExtra(RemoteScanActivity.EXTRA_REQUEST_ID, request.requestId)
        .putExtra(RemoteScanActivity.EXTRA_EXPIRES_AT, request.expiresAt)
        .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP)
