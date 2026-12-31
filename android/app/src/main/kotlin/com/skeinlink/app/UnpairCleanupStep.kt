package com.skeinlink.app

import android.content.Context
import android.util.Log
import com.skeinlink.core.pairing.PairedDeviceStore
import com.skeinlink.core.transport.ConnectionState
import com.skeinlink.features.clipboard.ClipboardOutbox
import com.skeinlink.features.clipboard.history.ClipboardHistoryRepository
import com.skeinlink.features.clipboard.history.ClipboardReplayLedger
import com.skeinlink.features.files.FileTransferManager
import com.skeinlink.features.notifications.NotificationOutbox
import com.skeinlink.identity.BlePeerIdentity
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.util.UUID

private const val TAG = "UnpairCleanup"

internal data class UnpairCleanupStep(
    val name: String,
    val run: suspend () -> Unit,
)

internal suspend fun unpairAndCleanup(
    store: PairedDeviceStore,
    onDeviceCleared: () -> Unit,
    cleanupSteps: List<UnpairCleanupStep>,
    onCleanupFailure: (stepName: String, error: Exception) -> Unit,
) {
    store.clear()
    onDeviceCleared()
    cleanupSteps.forEach { step ->
        try {
            step.run()
        } catch (e: CancellationException) {
            throw e
        } catch (
            @Suppress("TooGenericExceptionCaught") e: Exception,
        ) {
            onCleanupFailure(step.name, e)
        }
    }
}

internal class PeerUnpairRegistration internal constructor(
    internal val id: String,
)

internal object PeerUnpairChannel {
    private data class Sender(
        val registration: PeerUnpairRegistration,
        val send: suspend () -> Boolean,
    )

    private val mutex = Mutex()
    private var sender: Sender? = null

    suspend fun attach(send: suspend () -> Boolean): PeerUnpairRegistration =
        mutex.withLock {
            val registration = PeerUnpairRegistration(UUID.randomUUID().toString())
            sender = Sender(registration, send)
            registration
        }

    suspend fun detach(registration: PeerUnpairRegistration) {
        mutex.withLock {
            if (sender?.registration?.id == registration.id) sender = null
        }
    }

    suspend fun notifyPeer(): Boolean {
        val current = mutex.withLock { sender } ?: return false
        return current.send()
    }
}

internal object PairingResetEvents {
    private val mutableEvents = MutableSharedFlow<Unit>(extraBufferCapacity = 1)
    val events = mutableEvents.asSharedFlow()

    fun emit() {
        mutableEvents.tryEmit(Unit)
    }
}

internal suspend fun clearPairingState(
    context: Context,
    store: PairedDeviceStore,
    notifyPeer: Boolean,
    stopConnectionService: Boolean = true,
    onDeviceCleared: () -> Unit = {},
) {
    if (notifyPeer) {
        try {
            if (!PeerUnpairChannel.notifyPeer()) {
                Log.w(TAG, "Peer unpair could not be sent because no live transport was available")
            }
        } catch (e: CancellationException) {
            throw e
        } catch (
            @Suppress("TooGenericExceptionCaught") e: Exception,
        ) {
            Log.w(TAG, "Peer unpair delivery failed; continuing with durable local cleanup", e)
        }
    }

    val cleanupSteps =
        buildList {
            add(
                UnpairCleanupStep(
                    "outgoing file queue",
                ) { FileTransferManager.getInstance(context).discardOutgoingTransfers() },
            )
            if (stopConnectionService) {
                add(UnpairCleanupStep("connection service") { ConnectionService.stop(context) })
            }
            add(
                UnpairCleanupStep("notification outbox") {
                    NotificationOutbox.getInstance(context).onConnectionState(ConnectionState.DISCONNECTED)
                },
            )
            add(UnpairCleanupStep("clipboard outbox") { ClipboardOutbox.getInstance(context).clear() })
            add(
                UnpairCleanupStep("clipboard history") {
                    ClipboardHistoryRepository.getInstance(context).clearAll()
                },
            )
            add(
                UnpairCleanupStep("clipboard replay ledger") {
                    ClipboardReplayLedger.getInstance(context).clear()
                },
            )
            add(UnpairCleanupStep("BLE peer identity") { BlePeerIdentity.clear(context) })
            add(UnpairCleanupStep("accessibility prompt") { AccessibilityPromptStore.reset(context) })
        }

    unpairAndCleanup(
        store = store,
        onDeviceCleared = {
            onDeviceCleared()
            PairingResetEvents.emit()
        },
        cleanupSteps = cleanupSteps,
        onCleanupFailure = { stepName, error ->
            Log.w(TAG, "Unpair completed, but cleanup step '$stepName' failed", error)
        },
    )
}
