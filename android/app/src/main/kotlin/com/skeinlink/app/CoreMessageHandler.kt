package com.skeinlink.app

import android.content.Context
import android.util.Log
import com.skeinlink.core.pairing.ActivePeerPlatformHolder
import com.skeinlink.core.pairing.DeviceInfo
import com.skeinlink.core.pairing.DeviceType
import com.skeinlink.core.pairing.resolveDesktopDeviceType
import com.skeinlink.core.protocol.Message
import com.skeinlink.core.protocol.MessageCodec
import com.skeinlink.core.transport.DeliveryPolicy
import com.skeinlink.core.transport.PeerBatteryHolder
import com.skeinlink.core.transport.TransportRouter
import com.skeinlink.features.clipboard.ClipboardCoordinator
import com.skeinlink.features.clipboard.history.ClipboardHistoryRepository
import com.skeinlink.features.clipboard.history.ClipboardReplayLedger
import com.skeinlink.features.clipboard.history.ClipboardSource
import com.skeinlink.features.control.MacRemoteControlEvents
import com.skeinlink.features.control.RemoteControlDispatchResult
import com.skeinlink.features.control.RemoteControlDispatcher
import com.skeinlink.features.files.FileTransferManager
import com.skeinlink.features.mirror.MacScreenMirrorController
import com.skeinlink.features.mirror.ScreenMirrorController
import com.skeinlink.features.mirror.ScreenMirrorStage
import com.skeinlink.features.notifications.NotificationActionRegistry
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

@Suppress("TooManyFunctions")
internal class CoreMessageHandler(
    context: Context,
    private val fileTransfers: FileTransferManager,
    private val replayLedger: ClipboardReplayLedger,
    private val history: ClipboardHistoryRepository,
    private val clipboard: ClipboardCoordinator,
    private val hotspotSession: HotspotSession,
    private val showMirror: (String, String, String) -> Unit,
    private val applyPeerSettings: suspend (Message.SyncSettings) -> Unit,
    private val handleFindPhone: suspend (Message.FindPhoneCommand) -> Unit,
    private val handleRemoteScan: suspend (Message.RemoteScanRequest, DeviceInfo) -> Unit,
    private val handleLinkHandoff: (Message.LinkHandoff) -> Unit,
    private val onPeerPlatformReceived: suspend (DeviceInfo, DeviceType) -> Unit = { _, _ -> },
) {
    private val context = context.applicationContext

    suspend fun handle(
        message: Message?,
        router: TransportRouter,
        sendMutex: Mutex,
        device: DeviceInfo,
    ) {
        when (message) {
            is Message.Clipboard, is Message.ClipboardImage -> handleClipboard(message)
            is Message.SyncSettings -> applyPeerSettings(message)
            is Message.CalendarSyncSchedule -> {
                CalendarSyncSchedule.setNextSyncAt(message.nextSyncAt)
                Log.i(TAG, "Calendar sync deadline updated to ${message.nextSyncAt}")
            }
            is Message.HotspotRequest, is Message.HotspotStop -> handleHotspot(message, router, sendMutex)
            is Message.PeerStatus -> {
                PeerBatteryHolder.set(message.batteryLevel, message.isCharging)
                message.peerPlatform?.let { platform ->
                    val resolved =
                        resolveDesktopDeviceType(
                            peerPlatform = platform,
                            deviceId = device.id,
                            fallback = device.deviceType,
                        )
                    ActivePeerPlatformHolder.setType(resolved)
                    if (resolved != device.deviceType) {
                        onPeerPlatformReceived(device, resolved)
                    }
                }
            }
            is Message.FileOffer -> receiveFile(message, router, sendMutex, device)
            is Message.FileResult -> {
                if (!message.success && message.error == "cancelled") {
                    fileTransfers.cancel(message.transferId)
                }
            }
            is Message.DataTunnelOpen -> Unit
            else -> handleControlMessage(message, router, sendMutex, device)
        }
    }

    @Suppress("CyclomaticComplexMethod")
    private suspend fun handleControlMessage(
        message: Message?,
        router: TransportRouter,
        sendMutex: Mutex,
        device: DeviceInfo,
    ) {
        when (message) {
            is Message.NotificationAction, is Message.MirrorRequest -> handleRemoteAction(message, device.name)
            is Message.NotificationReply -> handleNotificationReply(message, router, sendMutex)
            is Message.NotificationReplyResult -> Unit
            is Message.NotificationQuickAction -> handleNotificationQuickAction(message, router, sendMutex)
            is Message.NotificationQuickActionResult -> Unit
            is Message.MirrorState -> handleMirrorState(message, device)
            is Message.MirrorFeedback -> ScreenMirrorController.applyQualityFeedback(message)
            is Message.RemoteControl -> handleRemoteControl(message, router, sendMutex)
            is Message.RemoteControlResult -> MacRemoteControlEvents.applyResult(message)
            is Message.FindPhoneCommand -> {
                val source =
                    router
                        .routeConnected(
                            payloadSize = 0,
                            deliveryPolicy = DeliveryPolicy.LIVE_EVENT,
                        )?.kind
                Log.i(TAG, "Find phone ${message.action} received; active route=${source ?: "unknown"}")
                handleFindPhone(message)
            }
            is Message.FindPhoneState -> Unit
            is Message.RemoteScanRequest -> handleRemoteScan(message, device)
            is Message.RemoteScanResult -> Unit
            is Message.LinkHandoff -> handleLinkHandoff(message)
            else -> Unit
        }
    }

    private fun receiveFile(
        message: Message.FileOffer,
        router: TransportRouter,
        sendMutex: Mutex,
        device: DeviceInfo,
    ) {
        fileTransfers.receive(message, device) { result ->
            sendMutex.withLock {
                router.send(MessageCodec.encode(result), DeliveryPolicy.LIVE_EVENT)
            }
        }
    }

    private fun handleRemoteAction(
        message: Message,
        deviceName: String,
    ) {
        when (message) {
            is Message.NotificationAction -> {
                if (!NotificationActionRegistry.open(context, message.notificationId)) {
                    Log.w(TAG, "Could not open Android notification action ${message.notificationId}")
                }
            }
            is Message.MirrorRequest -> showMirror(message.requestId, deviceName, message.direction)
            else -> error("Unsupported remote action ${message.javaClass.simpleName}")
        }
    }

    private suspend fun handleNotificationReply(
        message: Message.NotificationReply,
        router: TransportRouter,
        sendMutex: Mutex,
    ) {
        val result =
            NotificationActionRegistry.reply(
                context = context,
                notificationId = message.notificationId,
                requestId = message.requestId,
                createdAt = message.createdAt,
                text = message.text,
            )
        sendMutex.withLock {
            router.send(
                MessageCodec.encode(
                    Message.NotificationReplyResult(message.requestId, result.accepted, result.error),
                ),
                DeliveryPolicy.LIVE_EVENT,
            )
        }
    }

    private suspend fun handleNotificationQuickAction(
        message: Message.NotificationQuickAction,
        router: TransportRouter,
        sendMutex: Mutex,
    ) {
        val result =
            NotificationActionRegistry.quickAction(
                context,
                message.notificationId,
                message.requestId,
                message.createdAt,
                message.sourcePostTime,
                message.action,
            )
        sendMutex.withLock {
            router.send(
                MessageCodec.encode(
                    Message.NotificationQuickActionResult(message.requestId, result.accepted, result.error),
                ),
                DeliveryPolicy.LIVE_EVENT,
            )
        }
    }

    private fun handleMirrorState(
        message: Message.MirrorState,
        device: DeviceInfo,
    ) {
        if (message.direction != "mac_to_android") return
        when (message.state) {
            "selecting" -> MacScreenMirrorController.markRequested(device.name)
            "streaming" -> {
                MacScreenMirrorController.start(context, device, message.startedAt.takeIf { it > 0 })
                showMirror(
                    "mac-stream-${message.startedAt}",
                    message.deviceName.ifBlank { device.name },
                    message.direction,
                )
            }
            "idle" -> MacScreenMirrorController.remoteStopped(context)
            "failed" -> MacScreenMirrorController.remoteStopped(context, message.error)
        }
    }

    private suspend fun handleRemoteControl(
        message: Message.RemoteControl,
        router: TransportRouter,
        sendMutex: Mutex,
    ) {
        if (message.action == "uc_move" && remoteControlAllowed(message.action, mirrorStreaming = false)) {
            RemoteControlDispatcher.dispatchLatestUniversalMove(message)
            return
        }
        val result =
            if (
                remoteControlAllowed(
                    action = message.action,
                    mirrorStreaming = ScreenMirrorController.state.value.stage == ScreenMirrorStage.STREAMING,
                )
            ) {
                RemoteControlDispatcher.dispatch(message)
            } else {
                RemoteControlDispatchResult(false, "mirror_inactive")
            }
        if (message.requestId.isEmpty()) return
        val response = Message.RemoteControlResult(message.requestId, result.accepted, result.error)
        sendMutex.withLock {
            router.send(MessageCodec.encode(response), DeliveryPolicy.LIVE_EVENT)
        }
    }

    private fun handleHotspot(
        message: Message,
        router: TransportRouter,
        sendMutex: Mutex,
    ) {
        when (message) {
            is Message.HotspotStop -> HotspotStateHolder.set(HotspotStatus.Idle)
            is Message.HotspotRequest -> {
                hotspotSession.openSettings(message.requestId) { frame ->
                    sendMutex.withLock { router.send(frame, DeliveryPolicy.LIVE_EVENT) }
                }
                HotspotManager(context).showSettingsNotification()
            }
            else -> Unit
        }
    }

    private suspend fun handleClipboard(message: Message) {
        when (message) {
            is Message.Clipboard -> applyText(message)
            is Message.ClipboardImage -> applyImage(message)
            else -> error("handleClipboard accepts clipboard messages only")
        }
    }

    private suspend fun applyText(message: Message.Clipboard) {
        if (!replayLedger.markIfNew(message.originDeviceId, message.eventId)) return
        history.addEntry(
            text = message.text,
            source = ClipboardSource.REMOTE,
            originDeviceId = message.originDeviceId,
            eventId = message.eventId,
        )
        clipboard.applyRemoteText(message.text)
    }

    private suspend fun applyImage(message: Message.ClipboardImage) {
        if (!replayLedger.markIfNew(message.originDeviceId, message.eventId)) return
        history.addImageEntry(
            data = message.data,
            mimeType = message.mimeType,
            source = ClipboardSource.REMOTE,
            originDeviceId = message.originDeviceId,
            eventId = message.eventId,
        )
        clipboard.applyRemoteImage(message.data, message.mimeType)
    }

    private companion object {
        const val TAG = "CoreMessages"
    }
}

internal fun remoteControlAllowed(
    action: String,
    mirrorStreaming: Boolean,
): Boolean = action.startsWith("uc_") || mirrorStreaming
