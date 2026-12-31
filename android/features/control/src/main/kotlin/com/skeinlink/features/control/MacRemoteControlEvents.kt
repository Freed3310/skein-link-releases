package com.skeinlink.features.control

import android.util.Log
import com.skeinlink.core.protocol.Message
import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import java.util.UUID

private const val TAG = "MacRemoteControl"

object MacRemoteControlEvents {
    private val mutableOutgoing =
        MutableSharedFlow<Message.RemoteControl>(
            extraBufferCapacity = 128,
            onBufferOverflow = BufferOverflow.DROP_OLDEST,
        )
    val outgoing = mutableOutgoing.asSharedFlow()

    private val mutableAccessError = MutableStateFlow<String?>(null)
    val accessError = mutableAccessError.asStateFlow()
    private val mutableAccessGranted = MutableStateFlow<Boolean?>(null)
    val accessGranted = mutableAccessGranted.asStateFlow()
    private var pendingProbeId: String? = null

    fun probe() {
        val requestId = UUID.randomUUID().toString()
        pendingProbeId = requestId
        mutableAccessGranted.value = null
        mutableAccessError.value = null
        send(action = "mac_probe", requestId = requestId)
    }

    private val continuousActions = setOf("mac_pointer_move", "mac_scroll")

    fun send(
        action: String,
        modifierMask: Int = 0,
        deltaX: Int = 0,
        deltaY: Int = 0,
        text: String = "",
        requestId: String = "",
    ) {
        val id =
            when {
                requestId.isNotEmpty() -> requestId
                action in continuousActions -> ""
                else -> UUID.randomUUID().toString()
            }
        if (action !in continuousActions) {
            Log.i(TAG, "send $action mask=$modifierMask dx=$deltaX dy=$deltaY id=${id.take(8)}")
        }
        mutableOutgoing.tryEmit(
            Message.RemoteControl(
                requestId = id,
                action = action,
                startX = modifierMask,
                endX = deltaX,
                endY = deltaY,
                text = text,
            ),
        )
    }

    fun applyResult(result: Message.RemoteControlResult) {
        Log.i(TAG, "result id=${result.requestId.take(8)} accepted=${result.accepted} error=${result.error}")
        if (result.requestId == pendingProbeId) {
            pendingProbeId = null
            mutableAccessGranted.value = result.accepted
            mutableAccessError.value = if (result.accepted) null else result.error ?: "rejected"
            return
        }
        if (result.accepted) {
            mutableAccessError.value = null
            return
        }
        if (!result.accepted) {
            mutableAccessError.value = result.error ?: "rejected"
            if (shouldRevokeRemoteAccess(result.error)) {
                mutableAccessGranted.value = false
            }
        }
    }
}

internal fun shouldRevokeRemoteAccess(error: String?): Boolean =
    error == "accessibility_required" || error == "remote_control_disabled"
