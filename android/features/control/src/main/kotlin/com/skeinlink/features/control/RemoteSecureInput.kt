package com.skeinlink.features.control

import android.app.KeyguardManager
import android.content.Context
import android.os.Bundle
import android.util.Log
import android.view.accessibility.AccessibilityNodeInfo
import com.skeinlink.core.protocol.Message

private const val SYSTEM_UI = "com.android.systemui"
private const val MAX_SYSTEM_UI_NODES = 512

internal fun <T> collectTreeMatches(
    root: T,
    childrenOf: (T) -> Sequence<T>,
    maxNodes: Int = MAX_SYSTEM_UI_NODES,
    predicate: (T) -> Boolean,
): List<T> {
    val matches = mutableListOf<T>()
    val queue = ArrayDeque<T>()
    queue.add(root)
    var visited = 0
    while (queue.isNotEmpty() && visited < maxNodes) {
        val node = queue.removeFirst()
        visited++
        if (predicate(node)) matches.add(node)
        for (child in childrenOf(node)) {
            queue.add(child)
        }
    }
    return matches
}

private fun findSystemUiNodesByViewId(
    root: AccessibilityNodeInfo,
    viewId: String,
): List<AccessibilityNodeInfo> {
    val direct = root.findAccessibilityNodeInfosByViewId(viewId)
    if (direct.isNotEmpty()) return direct
    return collectTreeMatches(root, { (0 until it.childCount).asSequence().mapNotNull(it::getChild) }) { node ->
        node.packageName?.toString() == SYSTEM_UI && node.viewIdResourceName == viewId
    }
}

internal fun SkeinLinkAccessibilityService.dispatchRemoteUnlockCommand(
    command: Message.RemoteControl,
): RemoteControlDispatchResult? =
    when (command.action) {
        "show_unlock" -> dispatchRemoteShowUnlock(command)
        "secure_text" -> dispatchRemoteSecureText(command.text)
        else -> null
    }.also { result ->
        if (result != null) {
            Log.i("SkeinLinkRemote", "Unlock input: accepted=${result.accepted}, error=${result.error}")
        }
    }

internal fun SkeinLinkAccessibilityService.dispatchRemoteSecureText(secret: String): RemoteControlDispatchResult {
    val keyguard = getSystemService(Context.KEYGUARD_SERVICE) as KeyguardManager
    val match =
        windows.mapNotNull { it.root }.firstNotNullOfOrNull { candidate ->
            if (candidate.packageName?.toString() != SYSTEM_UI) return@firstNotNullOfOrNull null
            val focused =
                candidate.findFocus(AccessibilityNodeInfo.FOCUS_INPUT)?.takeIf { it.isPassword }
                    ?: collectTreeMatches(
                        candidate,
                        { (0 until it.childCount).asSequence().mapNotNull(it::getChild) },
                    ) { node ->
                        node.packageName?.toString() == SYSTEM_UI &&
                            node.isPassword &&
                            node.isFocused &&
                            node.isVisibleToUser
                    }.firstOrNull()
            focused?.let { candidate to it }
        }
    val root = match?.first
    val focusedPassword = match?.second
    val pin = root?.let { findSystemUiNodesByViewId(it, "$SYSTEM_UI:id/pinEntry").firstOrNull() }
    return when {
        !keyguard.isKeyguardLocked -> RemoteControlDispatchResult(false, "phone_already_unlocked")
        root == null || focusedPassword == null -> RemoteControlDispatchResult(false, "unlock_input_unavailable")
        !isSupportedRemoteSecret(secret, pin != null) -> RemoteControlDispatchResult(false, "unlock_input_invalid")
        pin != null -> dispatchRemotePin(root, secret, keyguard)
        else -> dispatchRemotePassword(focusedPassword, secret)
    }
}

private fun dispatchRemotePassword(
    field: AccessibilityNodeInfo,
    secret: String,
): RemoteControlDispatchResult {
    val enter = AccessibilityNodeInfo.AccessibilityAction.ACTION_IME_ENTER.id
    val required = setOf(AccessibilityNodeInfo.ACTION_SET_TEXT, enter)
    if (!field.isEditable || !required.all { action -> field.actionList.any { it.id == action } }) {
        return RemoteControlDispatchResult(false, "unlock_input_unavailable")
    }
    val accepted =
        field.performAction(
            AccessibilityNodeInfo.ACTION_SET_TEXT,
            Bundle().apply { putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, secret) },
        ) &&
            field.performAction(enter)
    return RemoteControlDispatchResult(accepted, if (accepted) null else "unlock_input_unavailable")
}

private fun pinGridKeys(root: AccessibilityNodeInfo): Map<Char, AccessibilityNodeInfo> {
    val grid = findSystemUiNodesByViewId(root, "$SYSTEM_UI:id/pin_pad_grid").singleOrNull() ?: return emptyMap()
    val buttons =
        (0 until grid.childCount).mapNotNull { index ->
            val child = grid.getChild(index) ?: return@mapNotNull null
            if (child.packageName?.toString() != SYSTEM_UI) return@mapNotNull null
            if (child.className?.toString() != "android.widget.Button") return@mapNotNull null
            if (!child.isClickable || !child.isVisibleToUser || !child.isEnabled) return@mapNotNull null
            child.text?.toString()?.let { it to child }
        }
    return completePinGrid(buttons)
}

internal fun <T> completePinGrid(buttons: List<Pair<String, T>>): Map<Char, T> {
    val digits = buttons.filter { (label, _) -> label.length == 1 && label[0] in '0'..'9' }
    if (digits.size != 10) return emptyMap()
    return digits.associate { (label, button) -> label.single() to button }.takeIf { it.size == 10 }.orEmpty()
}

private fun dispatchRemotePin(
    root: AccessibilityNodeInfo,
    secret: String,
    keyguard: KeyguardManager,
): RemoteControlDispatchResult {
    val grid by lazy { pinGridKeys(root) }
    val keys =
        secret.map { digit ->
            root.findAccessibilityNodeInfosByViewId("$SYSTEM_UI:id/key$digit").firstOrNull() ?: grid[digit]
        }
    val delete = findSystemUiNodesByViewId(root, "$SYSTEM_UI:id/delete_button").firstOrNull()
    val keysReady = keys.all { it != null && it.isVisibleToUser && it.isEnabled }
    if (!keysReady || delete?.performAction(AccessibilityNodeInfo.ACTION_LONG_CLICK) != true) {
        return RemoteControlDispatchResult(false, "unlock_input_unavailable")
    }
    val entered =
        keys.all { key ->
            keyguard.isKeyguardLocked && key?.performAction(AccessibilityNodeInfo.ACTION_CLICK) == true
        }
    val enter =
        findSystemUiNodesByViewId(root, "$SYSTEM_UI:id/key_enter")
            .firstOrNull { it.isVisibleToUser && it.isEnabled }
    val accepted = entered && (enter == null || enter.performAction(AccessibilityNodeInfo.ACTION_CLICK))
    return RemoteControlDispatchResult(accepted, if (accepted) null else "unlock_input_unavailable")
}

internal fun SkeinLinkAccessibilityService.dispatchRemoteShowUnlock(
    command: Message.RemoteControl,
): RemoteControlDispatchResult {
    val keyguard = getSystemService(Context.KEYGUARD_SERVICE) as KeyguardManager
    if (!keyguard.isKeyguardLocked) return RemoteControlDispatchResult(false, "phone_already_unlocked")
    return dispatchPointerGesture(
        command.copy(
            action = "swipe",
            startX = 5_000,
            startY = 8_500,
            endX = 5_000,
            endY = 2_500,
            durationMs = 350,
            text = "",
        ),
    )
}

internal fun isSupportedRemoteSecret(
    secret: String,
    pin: Boolean,
): Boolean =
    if (pin) {
        secret.length in 4..16 && secret.all { it in '0'..'9' }
    } else {
        secret.length in 1..128 && secret.none { it.isISOControl() }
    }
