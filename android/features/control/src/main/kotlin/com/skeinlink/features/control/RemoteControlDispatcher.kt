package com.skeinlink.features.control

import android.accessibilityservice.AccessibilityService
import android.accessibilityservice.GestureDescription
import android.content.Intent
import android.graphics.Path
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.util.Log
import android.view.accessibility.AccessibilityNodeInfo
import com.skeinlink.core.protocol.Message
import kotlinx.coroutines.suspendCancellableCoroutine
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicReference
import kotlin.coroutines.resume

private const val REMOTE_LOG_TAG = "SkeinLinkRemote"

data class RemoteControlDispatchResult(
    val accepted: Boolean,
    val error: String? = null,
)

object RemoteControlDispatcher {
    private val mainHandler = Handler(Looper.getMainLooper())
    private val pendingUniversalMove = AtomicReference<Message.RemoteControl?>(null)
    private val universalMovePosted = AtomicBoolean(false)

    private val universalMoveRunnable =
        object : Runnable {
            override fun run() {
                pendingUniversalMove.getAndSet(null)?.let { command ->
                    service?.dispatchRemoteControl(command)
                }
                universalMovePosted.set(false)
                if (
                    pendingUniversalMove.get() != null &&
                    universalMovePosted.compareAndSet(false, true)
                ) {
                    mainHandler.post(this)
                }
            }
        }

    @Volatile
    private var service: SkeinLinkAccessibilityService? = null

    internal fun attach(service: SkeinLinkAccessibilityService) {
        this.service = service
    }

    internal fun detach(service: SkeinLinkAccessibilityService) {
        if (this.service === service) {
            pendingUniversalMove.set(null)
            this.service = null
        }
    }

    fun endUniversalControl() {
        pendingUniversalMove.set(null)
        mainHandler.post { service?.endUniversalControl() }
    }

    fun launchProjectionActivity(
        intent: Intent,
        onLaunched: (Boolean) -> Unit,
    ) {
        mainHandler.post {
            val current = service
            val launched =
                current != null &&
                    runCatching {
                        current.startActivity(intent)
                    }.onFailure {
                        Log.w(REMOTE_LOG_TAG, "Projection activity launch failed", it)
                    }.isSuccess
            onLaunched(launched)
        }
    }

    fun dispatchLatestUniversalMove(command: Message.RemoteControl) {
        pendingUniversalMove.set(command)
        if (universalMovePosted.compareAndSet(false, true)) {
            mainHandler.post(universalMoveRunnable)
        }
    }

    suspend fun dispatch(command: Message.RemoteControl): RemoteControlDispatchResult =
        suspendCancellableCoroutine { continuation ->
            if (command.action == "uc_exit") pendingUniversalMove.set(null)
            mainHandler.post {
                if (!continuation.isActive) return@post
                val current = service
                val result =
                    if (current == null) {
                        RemoteControlDispatchResult(false, "accessibility_disabled")
                    } else {
                        current.dispatchRemoteControl(command)
                    }
                continuation.resume(result)
            }
        }
}

internal fun SkeinLinkAccessibilityService.dispatchRemoteControl(
    command: Message.RemoteControl,
): RemoteControlDispatchResult =
    if (command.action.startsWith("uc_")) {
        dispatchUniversalControl(command)
    } else {
        dispatchRemoteUnlockCommand(command) ?: dispatchRemoteCommonControl(command)
    }

private fun SkeinLinkAccessibilityService.dispatchRemoteCommonControl(
    command: Message.RemoteControl,
): RemoteControlDispatchResult =
    when (command.action) {
        "probe" -> RemoteControlDispatchResult(true)
        "tap", "swipe" -> dispatchPointerGesture(command)
        "text", "delete_backward", "delete_forward" -> dispatchRemoteText(command)
        "select_all" -> dispatchRemoteSelectAll()
        "copy" -> dispatchRemoteFocusedNodeAction(AccessibilityNodeInfo.ACTION_COPY)
        "cut" -> dispatchRemoteFocusedNodeAction(AccessibilityNodeInfo.ACTION_CUT)
        "paste" -> dispatchRemoteFocusedNodeAction(AccessibilityNodeInfo.ACTION_PASTE)
        "enter" -> dispatchRemoteImeEnter()
        "global_back" -> dispatchRemoteGlobalAction(AccessibilityService.GLOBAL_ACTION_BACK)
        "global_home" -> dispatchRemoteGlobalAction(AccessibilityService.GLOBAL_ACTION_HOME)
        "global_recents" -> dispatchRemoteGlobalAction(AccessibilityService.GLOBAL_ACTION_RECENTS)
        else -> RemoteControlDispatchResult(false, "unsupported_action")
    }

internal fun SkeinLinkAccessibilityService.dispatchPointerGesture(
    command: Message.RemoteControl,
): RemoteControlDispatchResult {
    val metrics = resources.displayMetrics
    val startX = normalizedRemoteCoordinate(command.startX, metrics.widthPixels)
    val startY = normalizedRemoteCoordinate(command.startY, metrics.heightPixels)
    val endX = normalizedRemoteCoordinate(command.endX, metrics.widthPixels)
    val endY = normalizedRemoteCoordinate(command.endY, metrics.heightPixels)
    val path =
        Path().apply {
            moveTo(startX, startY)
            if (command.action == "swipe") lineTo(endX, endY)
        }
    val duration = remoteGestureDurationMs(command.action, command.durationMs)
    val gesture =
        GestureDescription
            .Builder()
            .addStroke(GestureDescription.StrokeDescription(path, 0, duration))
            .build()
    return remoteActionResult(dispatchGesture(gesture, null, null), "gesture_rejected")
}

internal fun SkeinLinkAccessibilityService.dispatchRemoteText(
    command: Message.RemoteControl,
): RemoteControlDispatchResult {
    val node = rootInActiveWindow?.findFocus(AccessibilityNodeInfo.FOCUS_INPUT)
    val updated =
        node
            ?.takeUnless { it.isPassword }
            ?.let {
                val raw = it.text?.toString()
                val hint = it.hintText?.toString()
                val showsHint = isFieldShowingHint(it.isShowingHintText, raw, hint)
                Log.d(
                    REMOTE_LOG_TAG,
                    "text edit: flag=${it.isShowingHintText} textEqualsHint=${raw != null && raw == hint} " +
                        "resolvedShowsHint=$showsHint textLen=${raw?.length ?: -1} hintLen=${hint?.length ?: -1} " +
                        "sel=${it.textSelectionStart}..${it.textSelectionEnd}",
                )
                updatedRemoteText(
                    currentText = if (showsHint) "" else raw.orEmpty(),
                    selectionStart = if (showsHint) 0 else it.textSelectionStart,
                    selectionEnd = if (showsHint) 0 else it.textSelectionEnd,
                    action = command.action,
                    insertedText = command.text,
                )
            }
    return when {
        node == null -> RemoteControlDispatchResult(false, "no_input_focus")
        node.isPassword -> RemoteControlDispatchResult(false, "secure_input_unsupported")
        updated == null -> RemoteControlDispatchResult(false, "text_input_unsupported")
        else ->
            remoteActionResult(
                node.performAction(
                    AccessibilityNodeInfo.ACTION_SET_TEXT,
                    Bundle().apply {
                        putCharSequence(
                            AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE,
                            updated,
                        )
                    },
                ),
                "text_input_unsupported",
            )
    }
}

internal fun SkeinLinkAccessibilityService.dispatchRemoteImeEnter(): RemoteControlDispatchResult {
    val node =
        rootInActiveWindow?.findFocus(AccessibilityNodeInfo.FOCUS_INPUT)
            ?: return RemoteControlDispatchResult(false, "no_input_focus")
    return remoteActionResult(
        node.performAction(AccessibilityNodeInfo.AccessibilityAction.ACTION_IME_ENTER.id),
        "text_input_unsupported",
    )
}

internal fun SkeinLinkAccessibilityService.dispatchRemoteSelectAll(): RemoteControlDispatchResult {
    val node =
        rootInActiveWindow?.findFocus(AccessibilityNodeInfo.FOCUS_INPUT)
            ?: return RemoteControlDispatchResult(false, "no_input_focus")
    val length = node.text?.length ?: 0
    return remoteActionResult(
        node.performAction(
            AccessibilityNodeInfo.ACTION_SET_SELECTION,
            Bundle().apply {
                putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_START_INT, 0)
                putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_END_INT, length)
            },
        ),
        "text_input_unsupported",
    )
}

internal fun SkeinLinkAccessibilityService.dispatchRemoteFocusedNodeAction(action: Int): RemoteControlDispatchResult {
    val node =
        rootInActiveWindow?.findFocus(AccessibilityNodeInfo.FOCUS_INPUT)
            ?: return RemoteControlDispatchResult(false, "no_input_focus")
    return remoteActionResult(node.performAction(action), "text_input_unsupported")
}

internal fun SkeinLinkAccessibilityService.dispatchRemoteGlobalAction(action: Int): RemoteControlDispatchResult =
    remoteActionResult(performGlobalAction(action), "global_action_rejected")

private fun remoteActionResult(
    accepted: Boolean,
    error: String,
): RemoteControlDispatchResult =
    if (accepted) RemoteControlDispatchResult(true) else RemoteControlDispatchResult(false, error)
